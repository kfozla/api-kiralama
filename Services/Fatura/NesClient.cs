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

    // NES v1 uses invalidFields for 400 and errors for 422.
    // Do not forward raw payloads or XML. Detailed text is limited to test previews and test uploads.
    static string Alan(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var p in obj.EnumerateObject())
            if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) &&
                p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                return p.Value.ToString();
        return "";
    }

    string TestAciklama(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 24000) return "";
        var s = input.Replace(ayar.ApiKey, "[gizli]", StringComparison.Ordinal);
        if (s.Contains("Bearer ",StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Authorization",StringComparison.OrdinalIgnoreCase) ||
            s.Contains("<?xml",StringComparison.OrdinalIgnoreCase) ||
            s.Contains("<Invoice",StringComparison.OrdinalIgnoreCase) ||
            s.Contains("</",StringComparison.Ordinal)) return "[içerik gizlendi]";
        s = Regex.Replace(s, @"[^\s<>@]+@[^\s<>@]+", "[e-posta]", RegexOptions.NonBacktracking);
        s = Regex.Replace(s, @"\d{10,}", "[numara]");
        s = Regex.Replace(s, @"[a-zA-Z0-9_+/=.-]{65,}", "[gizli]");
        s = Regex.Replace(s, @"[\s\p{C}]+", " ").Trim().Replace('<','[').Replace('>',']');
        return s.Length > 650 ? s[..650] + "…" : s;
    }

    string Aciklama(byte[] data, bool belgeIslemi)
    {
        if (data.Length == 0 || data.Length > 262144) return "";
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "";
            var detayGoster = !ayar.Canli && belgeIslemi;
            var liste = new List<string>();
            foreach (var p in root.EnumerateObject())
            {
                if (!p.Name.Equals("errors",StringComparison.OrdinalIgnoreCase) &&
                    !p.Name.Equals("invalidFields",StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in p.Value.EnumerateArray().Take(5))
                {
                    var kod = Alan(item,"code");
                    var alan = Alan(item,"field");
                    var ad = Alan(item,"description");
                    var parcalar = new List<string>();
                    if (Regex.IsMatch(kod,@"\A[0-9-]{1,16}\z")) parcalar.Add(kod);
                    if (Regex.IsMatch(alan,@"\A[A-Za-z_.]{1,64}\z")) parcalar.Add(alan);
                    if (Regex.IsMatch(ad,@"\A[A-Z_0-9]{2,90}\z")) parcalar.Add(ad);
                    else if (detayGoster && ad.Length>0) parcalar.Add(TestAciklama(ad));
                    if (detayGoster) parcalar.Add(TestAciklama(Alan(item,"detail")));
                    var satir = string.Join(" ", parcalar.Where(x => x.Length>0));
                    if (satir.Length>0) liste.Add(satir);
                }
            }
            if (detayGoster)
            {
                foreach (var key in new[] {"detail","errorMessage","message"})
                {
                    var value = TestAciklama(Alan(root,key));
                    if (value.Length>0 && (key!="message" || liste.Count==0)) liste.Add(value);
                }
            }
            var sonuc = string.Join(" | ",liste.Distinct());
            return sonuc.Length>1600 ? sonuc[..1600]+"…" : sonuc;
        }
        catch (JsonException) { return ""; }
    }

    static bool KayitVar(byte[] data)
    {
        if(data.Length>262144)return false;
        try{
            using var doc=JsonDocument.Parse(data);
            bool Match(JsonElement item)=>Alan(item,"code")=="422-15" ||
                Alan(item,"description")=="RECORD_EXISTS" || Alan(item,"message").Contains("RECORD_EXISTS",StringComparison.Ordinal);
            var root=doc.RootElement;
            return Match(root) || (root.ValueKind==JsonValueKind.Object && root.EnumerateObject().Any(p=>
              p.Value.ValueKind==JsonValueKind.Array && p.Value.EnumerateArray().Any(Match)));
        }catch(JsonException){return false;}
    }

    FaturaHatasi Hata(int kod, byte[] data, bool belgeIslemi)
    {
        if(kod==422 && belgeIslemi && KayitVar(data))
            return new(422,"NesKayitVar","NES kaydı mevcut. Yeniden göndermeyin. Yerel ETTN ile durum kontrolü gerekli.");
        var mesaj = kod switch
        {
            401 or 403 => "API anahtarını ve bu modülün yetkisini kontrol edin.",
            404 => "NES kaydı bulunamadı.",
            409 => "NES çakışma bildirdi. ETTN üzerinden sorgulayın.",
            400 or 422 => "NES doğrulaması başarısız.",
            429 => "NES istek sınırına ulaşıldı.",
            _ => "NES işlem sonucunu doğrulamadı."
        };
        if (kod is 400 or 422)
        {
            var detay = Aciklama(data,belgeIslemi);
            if (detay.Length>0) mesaj += " " + detay;
        }
        return new(kod is 400 or 422 ? 422 : 502, $"Nes{kod}", mesaj.Trim());
    }

    async Task<byte[]> Call(string path, HttpContent? body, CancellationToken ct)
    {
        if(!ayar.GelenAktif && path.StartsWith(Incoming,StringComparison.Ordinal))
            throw new FaturaHatasi(403,"GelenKapali","Gelen faturalar kapalı.");
        ayar.Hazir();
        using var req = new HttpRequestMessage(body==null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(ayar.Adres,path)) { Content=body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer",ayar.ApiKey);
        try
        {
            using var resp = await http.SendAsync(req,ct);
            var data = await resp.Content.ReadAsByteArrayAsync(ct);
            if (!resp.IsSuccessStatusCode) throw Hata((int)resp.StatusCode,data,
                path.EndsWith("/uploads/document/preview",StringComparison.Ordinal) ||
                path.EndsWith("/uploads/document",StringComparison.Ordinal));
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
        if(f.HataKodu=="NesKayitVar"||f.Asama==Durum.Belirsiz)
        {
            if(string.IsNullOrWhiteSpace(r.DocumentNumber))throw Bicim();
            var xml=await Dosya(f.Belge,f.ETTN,"xml",ct);
            if(!NesEslesme.Ayni(f,r.DocumentNumber,xml))
                throw FaturaHatasi.Cakisma("NES belgesi taslakla eşleşmedi. Gönderim kilitli.");
        }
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
