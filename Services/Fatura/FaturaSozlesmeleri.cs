using System.Net.Mail;
using System.Text.RegularExpressions;
using System.Xml;
using System.Text.Json.Serialization;
using api_kiralama.Models;

namespace api_kiralama.Services.Fatura;

public sealed class FaturaHatasi(int status, string kod, string mesaj) : Exception(mesaj)
{
    public int Status { get; } = status;
    public string Kod { get; } = kod;
    public static FaturaHatasi Veri(string mesaj) => new(400, "GecersizVeri", mesaj);
    public static FaturaHatasi Cakisma(string mesaj) => new(409, "Cakisma", mesaj);
    public static FaturaHatasi Ayar(string mesaj) => new(503, "EksikAyar", mesaj);
}

public sealed record Taraf
{
    public string Kimlik { get; init; } = "";
    public string? Ad { get; init; }
    public string? Soyad { get; init; }
    public string? Unvan { get; init; }
    public string? VergiDairesi { get; init; }
    public string Adres { get; init; } = "";
    public string Ilce { get; init; } = "";
    public string Il { get; init; } = "";
    public string? Eposta { get; init; }
    [JsonIgnore] public string Isim => Kimlik.Length == 10 ? Unvan! : $"{Ad} {Soyad}";
}

public sealed record InternetBilgisi(string Site, string OdemeSekli, DateOnly OdemeTarihi, string? Araci = null);
public sealed record TaslakIstek
{
    public Guid IstekId { get; init; }
    public int? RezervasyonId { get; init; }
    public Taraf Alici { get; init; } = new();
    public DateOnly HizmetTarihi { get; init; }
    public string? PostaKutusu { get; init; }
    public bool Ticari { get; init; }
    public string? Not { get; init; }
    public InternetBilgisi? Internet { get; init; }
    // Only for a standalone service. Reservation amounts always come from the DB.
    public decimal? ManuelBrut { get; init; }
    public string? ManuelHizmet { get; init; }
}
public sealed record TaslakDuzenle(int Surum, TaslakIstek Taslak);
public sealed record SurumIstek(int Surum);
public sealed record GonderIstek(int Surum, Guid Ettn, decimal Toplam, string Onay);
public sealed record KimlikIstek(string Kimlik);
public sealed record GelenYanitIstek(string Karar, string? Not, string Onay);
public sealed record Mukellef(bool Kayitli, string? Unvan, string[] Kutular);
public sealed record FaturaAnlik(TaslakIstek Istek, Taraf Satici, string Seri, string? Gonderici,
    string? Kutu, string Profil, string Hizmet, string? RezervasyonSurumu);
public sealed record Hesap(decimal Brut, decimal Matrah, decimal Kdv);

public sealed class NesAyar
{
    public string Ortam { get; }
    public bool Canli => Ortam == "Canli";
    public bool Aktif { get; }
    public bool YazmaAcik { get; }
    public string ApiKey { get; }
    public string? Gonderici { get; }
    public string? ArsivSerisi { get; }
    public string? FaturaSerisi { get; }
    public int Kdv { get; }
    public Taraf Satici { get; }
    public Uri Adres => new(Canli ? "https://api.nes.com.tr/" : "https://apitest.nes.com.tr/");

    public bool AnahtarAcmaHatasi {get;init;}
    public bool GelenAktif {get;}=true;
    public bool DurumTakibi {get;}=true;
    internal NesAyar(NesPanelKaydi k,NesProfil p,string key,bool maliOnay)
    {
        Ortam=k.Ortam; Aktif=k.Aktif; ApiKey=key; DurumTakibi=k.DurumTakibi;
        Gonderici=p.Gonderici; ArsivSerisi=p.ArsivSerisi; FaturaSerisi=p.FaturaSerisi;
        Kdv=p.Kdv; Satici=p.Satici; GelenAktif=p.GelenAktif;
        YazmaAcik=Aktif&&key.Length>0&&p.GonderimAcik&&(!Canli||maliOnay);
    }

    public NesAyar(IConfiguration cfg)
    {
        var n = cfg.GetSection("Nes");
        Ortam = n["Ortam"] ?? "Test";
        if (Ortam is not ("Test" or "Canli"))
            throw FaturaHatasi.Ayar("Nes__Ortam yalnızca Test veya Canli olabilir.");
        Aktif = n.GetValue<bool>("Aktif");
        var v = n.GetSection(Ortam);
        ApiKey = v["ApiKey"]?.Trim() ?? "";
        Gonderici = v["Gonderici"];
        FaturaSerisi = v["FaturaSerisi"];
        ArsivSerisi = v["ArsivSerisi"];
        Satici = v.GetSection("Satici").Get<Taraf>() ?? new Taraf();
        Kdv = v.GetValue("Kdv",20);
        YazmaAcik = Aktif && (!Canli || (v.GetValue<bool>("GonderimAcik") &&
            v.GetValue<bool>("MaliOnay") && v["Kdv"] != null));
    }

    public void Hazir()
    {
        if (!Aktif || string.IsNullOrWhiteSpace(ApiKey))
            throw FaturaHatasi.Ayar("NES etkin değil veya bu ortamın API anahtarı eksik.");
        if (Kdv is not (20 or 10)) throw FaturaHatasi.Ayar("Desteklenen KDV oranları 10 ve 20.");
        Dogrula.TarafKontrol(Satici, true);
    }

    public void Onayla(string? onay, string eylem)
    {
        Hazir();
        if (!YazmaAcik || onay != $"{Ortam}-{eylem}")
            throw FaturaHatasi.Cakisma("İşlem kapalı veya ortama ait açık onay eksik.");
    }
}

public static class Dogrula
{
    public static DateTime Simdi => DateTime.UtcNow.AddHours(3);
    public static DateOnly Bugun => DateOnly.FromDateTime(Simdi);
    public static Hesap Ayir(decimal brut, int oran)
    {
        if (brut <= 0 || brut > 999999999.99m || decimal.Round(brut,2) != brut || oran is not (10 or 20))
            throw FaturaHatasi.Veri("KDV dahil tutar pozitif ve en fazla iki ondalıklı olmalı.");
        var matrah = decimal.Round(brut * 100m / (100 + oran), 2, MidpointRounding.AwayFromZero);
        return new(brut, matrah, brut - matrah);
    }

    public static bool Uygun(Rezervasyon r) =>
        r.Durum is RezervasyonDurumu.Onaylandi or RezervasyonDurumu.Tamamlandi && r.KomisyonTutari > 0;

    public static void Metin(string? s, int max, string alan, bool gerekli = true)
    {
        if (gerekli && string.IsNullOrWhiteSpace(s) || s?.Length > max)
            throw FaturaHatasi.Veri($"{alan} eksik veya uzun. En fazla {max} karakter.");
        try { if (s != null) XmlConvert.VerifyXmlChars(s); }
        catch (XmlException) { throw FaturaHatasi.Veri($"{alan} geçersiz karakter içeriyor."); }
    }

    public static void Kimlik(string? s)
    {
        if (!Regex.IsMatch(s ?? "", @"\A[0-9]{10,11}\z"))
            throw FaturaHatasi.Veri("10 haneli VKN veya 11 haneli TCKN gerekli.");
    }

    public static void TarafKontrol(Taraf? t, bool satici = false)
    {
        if (t == null) throw FaturaHatasi.Veri("Taraf bilgisi eksik.");
        Kimlik(t.Kimlik);
        var firma = t.Kimlik.Length == 10;
        Metin(t.Unvan, 200, "Unvan", firma);
        Metin(t.Ad, 90, "Ad", !firma);
        Metin(t.Soyad, 90, "Soyad", !firma);
        Metin(t.VergiDairesi, 100, "Vergi dairesi", firma || satici);
        Metin(t.Adres, 400, "Adres");
        Metin(t.Ilce, 100, "İlçe");
        Metin(t.Il, 100, "İl");
        Metin(t.Eposta, 250, "E-posta", false);
        if (!string.IsNullOrEmpty(t.Eposta) &&
            (!MailAddress.TryCreate(t.Eposta, out var mail) || mail.Address != t.Eposta))
            throw FaturaHatasi.Veri("Geçersiz e-posta.");
    }

    public static void Tarihler(TaslakIstek t)
    {
        if (t.HizmetTarihi == default || t.HizmetTarihi > Bugun)
            throw FaturaHatasi.Veri("Gerçekleşen hizmetin tarihi gerekli.");
        if (t.Internet is not {} w) return;
        Metin(w.Site, 300, "Satış sitesi");
        if (!Uri.TryCreate(w.Site, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(url.UserInfo) || w.OdemeTarihi == default || w.OdemeTarihi > Bugun)
            throw FaturaHatasi.Veri("Satış sitesi veya ödeme tarihi geçersiz.");
        if (w.OdemeSekli is not ("KREDIKARTI/BANKAKARTI" or "EFT/HAVALE" or "ODEMEARACISI" or "KAPIDAODEME"))
            throw FaturaHatasi.Veri("Ödeme şekli desteklenmiyor.");
        Metin(w.Araci, 150, "Ödeme aracısı", w.OdemeSekli == "ODEMEARACISI");
    }
}
