using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace api_kiralama.Services.Fatura;

public sealed record NesBelge(Guid Uuid, string? DocumentNumber);
public sealed record NesBilgi(Guid Id, string? DocumentNumber, decimal PayableAmount, string? DocumentCurrencyCode,
    string? OutgoingStatus, string? RecordStatus, string? DocumentAnswer, string? ArchiveDocumentStatus,
    string? ReportDivisionStatus, bool IsCanceled);
public sealed record NesCevap(string? DocumentAnswer);
public sealed record NesGelen(Guid Id, string? ProfileId, string? DocumentAnswer, NesCevap? OutgoingAnswer);

public interface IEBelgeProvider
{
    Task<Mukellef> Sorgula(string kimlik, CancellationToken ct);
    Task<byte[]> Onizle(FaturaKaydi f, CancellationToken ct);
    Task<NesBelge> Gonder(FaturaKaydi f, FaturaAnlik v);
    Task<NesBilgi> DurumAl(FaturaKaydi f, CancellationToken ct);
    Task<byte[]> Dosya(string belge, Guid id, string tur, CancellationToken ct);
    Task Iptal(Guid id);
    Task Eposta(FaturaKaydi f, string adres);
    Task<JsonElement> Gelen(int sayfa, int boyut, CancellationToken ct);
    Task<JsonElement> GelenDetay(Guid id, CancellationToken ct);
    Task Yanit(Guid id, GelenYanitIstek veri);
}

public sealed class NesClient(HttpClient http, NesAyar ayar) : IEBelgeProvider
{
    public const string Arsiv = "e-Arsiv", Fatura = "e-Fatura", GelenTip = "Gelen";
    const string EI = "einvoice/v1/", EA = "earchive/v1/", Incoming = EI+"incoming/invoices";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    sealed record Etiket(string? Alias,string? Type);
    sealed record Firma(string? Identifier,string? Title, Etiket[]? Aliases);
    sealed record GelenSayfa(NesGelen[]? Data);
    sealed record Preview(byte[]? Content,string? ErrorMessage);
    static string Yol(string belge) => belge switch
    {
        Fatura => EI+"outgoing/invoices", Arsiv => EA+"invoices", GelenTip => Incoming,
        _ => throw FaturaHatasi.Veri("Belge türü geçersiz.")
    };
    static string Yukle(FaturaKaydi f) => (f.Belge == Fatura ? EI : EA)+"uploads/document";
    static FaturaHatasi Bicim() => new(502,"NesYanit","NES yanıtı beklenen biçimde değil. Belgeyi sorgulayın.");

    static FaturaHatasi Hata(int kod, byte[] data)
    {
        var mesaj = kod switch
        {
            401 or 403 => "API anahtarını ve bu modülün yetkisini kontrol edin.",
            404 => "NES kaydı bulunamadı.",
            409 => "NES çakışma bildirdi. ETTN üzerinden sorgulayın.",
            400 or 422 => "NES doğrulaması başarısız.",
            429 => "NES istek sınırına ulaşıldı.",
            _ => "NES işlem sonucunu doğrulamadı."
        };
        // Only expose field names, never the full provider response or auth details.
        if (kod is 400 or 422)
        {
            try
            {
                using var d = JsonDocument.Parse(data);
                if (d.RootElement.ValueKind == JsonValueKind.Object &&
                    d.RootElement.TryGetProperty("invalidFields",out var fields) && fields.ValueKind==JsonValueKind.Array)
                {
                    var list = fields.EnumerateArray().Take(8)
                        .Where(x=>x.ValueKind==JsonValueKind.Object && x.TryGetProperty("field",out _))
                        .Select(x=>x.GetProperty("field").ToString())
                        .Where(x=>Regex.IsMatch(x,@"\A[A-Za-z_.]{1,64}\z"));
                    mesaj += " " + string.Join(", ",list);
                }
            }
            catch(JsonException) { }
        }
        return new(kod is 400 or 422 ? 422 : 502, $"Nes{kod}", mesaj.Trim());
    }

    async Task<byte[]> Call(string path, HttpContent? body, CancellationToken ct)
    {
        ayar.Hazir();
        using var req = new HttpRequestMessage(body==null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(ayar.Adres,path)) { Content=body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer",ayar.ApiKey);
        try
        {
            using var resp = await http.SendAsync(req,ct);
            var data = await resp.Content.ReadAsByteArrayAsync(ct);
            if (!resp.IsSuccessStatusCode) throw Hata((int)resp.StatusCode,data);
            return data;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new FaturaHatasi(502,"NesBaglanti","NES yanıtı alınamadı. Gönderimi tekrarlamadan durumu kontrol edin.");
        }
    }

    static T Oku<T>(byte[] bytes)
    {
        try { return JsonSerializer.Deserialize<T>(bytes,Json) ?? throw Bicim(); }
        catch (JsonException) { throw Bicim(); }
    }

    public async Task<Mukellef> Sorgula(string kimlik,CancellationToken ct)
    {
        Dogrula.Kimlik(kimlik);
        Firma info;
        try { info=Oku<Firma>(await Call(EI+$"users/{kimlik}/Pk",null,ct)); }
        catch(FaturaHatasi ex) when (ex.Kod=="Nes404") { return new(false,null,[]); }
        if (info.Identifier!=kimlik || info.Aliases==null) throw Bicim();
        var kutular = info.Aliases.Where(x=>x!=null && (x.Type==null ||
            string.Equals(x.Type,"Pk",StringComparison.OrdinalIgnoreCase)))
            .Select(x=>x.Alias).OfType<string>().Where(x=>x.StartsWith("urn:mail:",StringComparison.OrdinalIgnoreCase))
            .Distinct().ToArray();
        if (kutular.Length==0) throw new FaturaHatasi(422,"PostaKutusu","Kayıt bulundu ancak geçerli posta kutusu yok.");
        return new(true,info.Title,kutular);
    }

    static MultipartFormDataContent Form(FaturaKaydi f,FaturaAnlik? v=null)
    {
        var m=new MultipartFormDataContent();
        m.Add(new StringContent(f.Ubl,Encoding.UTF8,"application/xml"),"File",$"{f.ETTN:D}.xml");
        if(v==null) return m;
        void Add(string key,string value)=>m.Add(new StringContent(value),key);
        if(f.Belge==Fatura)
        {
            Add("SenderAlias",v.Gonderici!);
            Add("ReceiverAlias",v.Kutu!);
        }
        Add("IsDirectSend","true");
        Add("PreviewType","None");
        Add("SourceApp","Nastaria");
        Add("SourceAppRecordId",f.ETTN.ToString("D"));
        Add("AutoSaveCompany","false");
        return m;
    }

    public async Task<byte[]> Onizle(FaturaKaydi f, CancellationToken ct)
    {
        var r=Oku<Preview>(await Call(Yukle(f)+"/preview",Form(f),ct));
        if(r.Content is not {Length:>0} || !string.IsNullOrWhiteSpace(r.ErrorMessage)) throw Bicim();
        return r.Content;
    }

    public async Task<NesBelge> Gonder(FaturaKaydi f,FaturaAnlik v)
    {
        var r=Oku<NesBelge>(await Call(Yukle(f),Form(f,v),CancellationToken.None));
        if(r.Uuid!=f.ETTN || r.DocumentNumber?.Length>40) throw Bicim();
        return r;
    }

    public async Task<NesBilgi> DurumAl(FaturaKaydi f,CancellationToken ct)
    {
        var r=Oku<NesBilgi>(await Call($"{Yol(f.Belge)}/{f.ETTN:D}",null,ct));
        if(r.Id!=f.ETTN || r.DocumentCurrencyCode!="TRY" || r.PayableAmount!=f.Toplam ||
           r.DocumentNumber?.Length>40 || (f.Numara!=null && f.Numara!=r.DocumentNumber)) throw Bicim();
        return r;
    }

    public async Task<byte[]> Dosya(string belge,Guid id,string tur,CancellationToken ct)
    {
        if(tur is not ("pdf" or "xml")) throw FaturaHatasi.Veri("pdf veya xml seçin.");
        var b=await Call($"{Yol(belge)}/{id:D}/{tur}",null,ct);
        if(b.Length==0 || (tur=="pdf" && !b.AsSpan().StartsWith("%PDF-"u8))) throw Bicim();
        return b;
    }
    public Task Iptal(Guid id) => Call(EA+"invoices/cancel",JsonContent.Create(new { uuids=new[]{id} }),CancellationToken.None);
    public Task Eposta(FaturaKaydi f,string adres) => Call(Yol(f.Belge)+"/email/send",
        JsonContent.Create(new { uuids=new[]{f.ETTN}, emailAdresses=new[]{adres} }),CancellationToken.None);
    public async Task<JsonElement> Gelen(int sayfa,int boyut,CancellationToken ct) =>
        Oku<JsonElement>(await Call($"{Incoming}?sort=CreatedAt%20desc&page={sayfa}&pageSize={boyut}",null,ct));
    public async Task<JsonElement> GelenDetay(Guid id,CancellationToken ct) =>
        Oku<JsonElement>(await Call($"{Incoming}/{id:D}",null,ct));
    public async Task Yanit(Guid id,GelenYanitIstek veri)
    {
        if(veri.Karar is not ("KABUL" or "RED")) throw FaturaHatasi.Veri("KABUL veya RED seçin.");
        Dogrula.Metin(veri.Not,500,"Cevap açıklaması",veri.Karar=="RED");
        var liste=Oku<GelenSayfa>(await Call($"{Incoming}?uuid={id:D}&sort=CreatedAt%20desc&page=1&pageSize=10",
            null,CancellationToken.None));
        var d=liste.Data?.FirstOrDefault(x=>x.Id==id);
        if(d==null || !string.Equals(d.ProfileId,"TICARIFATURA",StringComparison.OrdinalIgnoreCase) ||
            (d.DocumentAnswer??d.OutgoingAnswer?.DocumentAnswer)!="Waiting") throw FaturaHatasi.Cakisma("Yalnız cevap bekleyen ticari faturalar yanıtlanabilir.");
        await Call($"{Incoming}/{id:D}/documentAnswer",JsonContent.Create(new {
            incomingInvoiceAnswerParameter=veri.Karar,answerNote=veri.Not }),CancellationToken.None);
    }
}
