using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace api_kiralama.Services.Fatura;

public record NesKatalog(Taraf Satici,string[] Gondericiler,string[] FaturaSerileri,string[] ArsivSerileri);

public sealed class NesBaglanti(HttpClient http)
{
    public async Task<NesKatalog> Sorgula(string ortam,string key,string? kimlik,CancellationToken ct)
    {
        NesPanel.Kontrol(ortam);
        if(string.IsNullOrEmpty(key)||key.Length>8192||key.Any(c=>c<'!'||c>'~'))
            throw FaturaHatasi.Veri("Geçerli API anahtarını Bearer olmadan girin.");
        var host=ortam=="Test"?"https://apitest.nes.com.tr/":"https://api.nes.com.tr/";
        async Task<JsonElement> Al(string path)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,host+path);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
            using var response=await http.SendAsync(request,ct);
            if(!response.IsSuccessStatusCode)
                throw new FaturaHatasi(502,"NesBaglanti",$"NES {path.Split('?')[0].Split('/').Last()} sorgusu başarısız (HTTP {(int)response.StatusCode}). Anahtarı ve servis izinlerini kontrol edin.");
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return json.RootElement.Clone();
        }
        static string? S(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()?.Trim():null;
        static bool B(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.True;
        static JsonElement[] Liste(JsonElement e)=>e.ValueKind==JsonValueKind.Array?e.EnumerateArray().ToArray():throw FaturaHatasi.Ayar("NES liste biçimi beklenenden farklı.");
        async Task<string[]> Seri(string module)=>Liste(await Al(module+"/v1/definitions/series?status=Active&source=Portal"))
            .Where(x=>B(x,"isPortal")&&S(x,"activeStatus")=="Active")
            .OrderByDescending(x=>B(x,"isDefault")).Select(x=>S(x,"serie")).OfType<string>()
            .Where(x=>Regex.IsMatch(x,"^[A-Z0-9]{3}$")&&x!="GIB").Distinct().ToArray();

        try
        {
            var aliases=Liste(await Al("general/v1/einvoice/aliases/Gb")).OrderByDescending(x=>B(x,"isDefault"))
                .Select(x=>S(x,"alias")).OfType<string>().Where(x=>x.StartsWith("urn:mail:",StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
            var ids=Liste(await Al("general/v1/management/identifications"))
                .Where(x=>S(x,"schemeId")?.ToUpperInvariant() is "VKN" or "TCKN" or "VKN_TCKN")
                .Select(x=>S(x,"value")).OfType<string>().Where(x=>Regex.IsMatch(x,"^[0-9]{10,11}$")).Distinct().ToArray();
            if(ids.Length==1)kimlik=ids[0];
            if(string.IsNullOrEmpty(kimlik))throw FaturaHatasi.Veri("NES vergi numarasını bildirmedi. Satıcı VKN/TCKN girip tekrar deneyin.");
            Dogrula.Kimlik(kimlik);
            var info=await Al("einvoice/v1/users/"+kimlik+"/Gb");
            if(S(info,"identifier")!=kimlik||!info.TryGetProperty("aliases",out var a))
                throw FaturaHatasi.Veri("Satıcı doğrulanamadı.");
            var match=aliases.Intersect(Liste(a).Select(x=>S(x,"alias")).OfType<string>(),StringComparer.OrdinalIgnoreCase).ToArray();
            if(match.Length==0) throw FaturaHatasi.Veri("Bu satıcı ile hesabın gönderici etiketleri eşleşmedi.");
            var address=Liste(await Al("general/v1/management/addresses")).FirstOrDefault(x=>B(x,"isDefault"));
            var seller=new Taraf{Kimlik=kimlik,Unvan=S(info,"title"),Adres=S(address,"streetName")??"",
                Il=S(address,"cityName")??"",Ilce=S(address,"citySubDivisionName")??"",
                VergiDairesi=S(address,"partyTaxSchemeName"),Eposta=S(address,"electronicMail")};
            return new(seller,match,await Seri("einvoice"),await Seri("earchive"));
        }
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or JsonException)
        {throw new FaturaHatasi(502,"NesBaglanti","NES bağlantısı veya yanıtı doğrulanamadı. Ayarlar değiştirilmedi.");}
    }
}
