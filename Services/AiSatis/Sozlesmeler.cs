using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed class SatisAyarlari
{
    [Required, RegularExpression("^(Kapali|Oneri|Otomatik)$")]
    public string WhatsApp { get; set; } = "Kapali";

    [Required, RegularExpression("^(Kapali|Oneri|Otomatik)$")]
    public string Instagram { get; set; } = "Kapali";

    [Range(1, 20)] public int BeklemeSaniye { get; set; } = 5;
    [Range(1, 6)] public int OneriSayisi { get; set; } = 4;
    public bool RezervasyonAc { get; set; }
    public bool LinkPaylas { get; set; } = true;
    public bool SssKullan { get; set; } = true;
    [Required, MaxLength(400)]
    public string Karsilama { get; set; } =
        "Merhaba! Ben sanal satış asistanıyım. Giriş ve çıkış tarihlerini, kişi sayısını ve tercihlerinizi yazar mısınız? Örneğin 13–18 Temmuz, 4 kişi, Kalkan, deniz manzaralı.";
    public string Mod(bool wa) => wa ? WhatsApp : Instagram;
}

public sealed class SatisAyarServisi(AppDbContext db, IConfiguration config)
{
    public bool Acik => config.GetValue<bool>("AiSatis:Enabled");
    public bool Canli => config.GetValue<bool>("AiSatis:LiveSend");
    public string? Site => config["AiSatis:CustomerSiteUrl"]?.TrimEnd('/');
    public bool LinkHazir => Uri.TryCreate(Site, UriKind.Absolute, out var url)
        && url.Scheme == "https" && url.UserInfo == "" && url.Query == "" && url.Fragment == "";
    public bool ModelHazir => !string.IsNullOrWhiteSpace(config["VillaOtomasyon:OpenAI:ApiKey"])
        && !string.IsNullOrWhiteSpace(Model);
    public string? Model => config["AiSatis:Model"] ?? config["VillaOtomasyon:OpenAI:Model"];

    public bool Izinli(string key)
    {
        var ids = config["AiSatis:AllowedChats"];
        return ids == "*" || (ids ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(key);
    }

    public async Task<(SatisAyarlari Ayar, DateTime Degisim)> Oku(CancellationToken ct)
    {
        var row = await db.Set<AiSatisAyar>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        return row == null
            ? (new SatisAyarlari(), DateTime.MaxValue)
            : (JsonSerializer.Deserialize<SatisAyarlari>(row.Ayarlar)!, row.DegisimUtc);
    }
}

public sealed class Hafiza
{
    public string Asama { get; set; } = "Bilgi";
    public string? VillaAdi { get; set; }
    public DateOnly? Giris { get; set; }
    public DateOnly? Cikis { get; set; }
    public int? Kisi { get; set; }
    public int? BolgeId { get; set; }
    public List<int> OzellikIds { get; set; } = [];
    public decimal? Butce { get; set; }
    public List<Secenek> Secenekler { get; set; } = [];
    public Secenek? Secim { get; set; }
    public string? AdSoyad { get; set; }
    public string? Telefon { get; set; }
    public DateTime? SonOnayUtc { get; set; }
    public int? KayitId { get; set; }

    public bool Talep { get; set; }
    public int? SonTeklifId { get; set; }
    public string? SonTeklifImza { get; set; }
    public List<Satir> TestGecmisi { get; set; } = [];

    public string Imza() => JsonSerializer.Serialize(new
    {
        Giris, Cikis, Kisi, Secenekler
    });

    public static Hafiza Yukle(AiSohbet row, DateTime degisim)
    {
        if (row.GuncellemeUtc <= DateTime.UtcNow.AddHours(-24)) return new();
        Hafiza h;
        try { h = JsonSerializer.Deserialize<Hafiza>(row.Bellek) ?? new(); }
        catch (JsonException) { return new(); }
        if (row.GuncellemeUtc < degisim) h.OnayiKapat();
        if (h.Asama == "TalepBilgi") h.Talep = true;
        return h;
    }

    public void OnayiKapat()
    {
        Temizle();
        Talep = false;
        if (Asama is "Onay" or "Iletisim" or "TalepBilgi")
            Asama = Secenekler.Count == 0 ? "Bilgi" : "Teklif";
    }

    public static string DevirBellek(AiSohbet row)
    {
        var h = Yukle(row, DateTime.MinValue);
        if (h.KayitId != null) return "{}";
        h.OnayiKapat();
        return JsonSerializer.Serialize(h);
    }

    public void Temizle()
    {
        AdSoyad = Telefon = null;
        SonOnayUtc = null;
    }
}

public record Secenek(int Id, string Ad, decimal Konaklama, decimal Temizlik, decimal Depozito)
{
    public decimal Toplam => Konaklama + Temizlik;
}

public record Yanit(string Metin, bool Link = false, bool Kaydet = false, string? Devir = null, bool Tekrar = false);
public record Deneme([Required, MaxLength(1800)] string Mesaj, string? Oturum = null, string Kanal = "wa");
public record DevirIstegi([Required] bool? Manuel);

