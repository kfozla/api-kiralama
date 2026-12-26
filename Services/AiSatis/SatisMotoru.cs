using System.Text.Json;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed partial class SatisMotoru(AppDbContext db, INiyetOkuyucu ai, VillaTeklifServisi teklifler)
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    public static DateOnly Bugun => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Europe/Istanbul"));
    public static string TL(decimal x) => x.ToString("N2", Tr) + " TL";
    private static string Tarih(Hafiza h) =>
        $"{h.Giris:dd.MM.yyyy} giriş – {h.Cikis:dd.MM.yyyy} çıkış, {h.Kisi} kişi";
    private static string Duz(string s) => s.Trim().ToLower(Tr).Replace('ı', 'i');
    public static bool OnayMi(string mesaj) => Duz(mesaj).TrimEnd('!', '.') == "onayliyorum";

    public static Yanit Devret(string neden) =>
        new("Görüşmeyi ekibimize aktarıyorum. Temsilcimiz buradan devam edecek.", Devir: neden);

    public async Task<Yanit> Isle(Hafiza h, string mesaj, string? waNo, SatisAyarlari ayar,
        CancellationToken ct, IReadOnlyList<Satir>? gecmis = null)
    {
        var text = Duz(mesaj).TrimEnd('!', '.', '?');
        if (mesaj.Length > 1800 || Regex.IsMatch(text,
            @"\b(temsilci\w*|insan|yetkili\w*|şikayet\w*|sikayet\w*|acil|personel\w*)\b"))
            return Devret("Personel talebi");

        if (OnayMi(mesaj))
        {
            if (h.Asama != "Onay") return new("Önce güncel bir rezervasyon özeti hazırlayalım. Hangi villa için ilerleyelim?");
            if (!ayar.RezervasyonAc || h.Secim == null || h.Telefon == null ||
                h.AdSoyad == null || h.KayitId != null || h.SonOnayUtc == null)
                return Devret("Onay bilgisi eksik");
            if (DateTime.UtcNow >= h.SonOnayUtc) return await Ozet(h, ct);
            return new("Rezervasyon talebi", Kaydet: true);
        }

        if (text is "vazgeç" or "vazgeçtim" or "hayir")
        {
            h.OnayiKapat();
            h.Asama = h.Secenekler.Count == 0 ? "Bilgi" : "Teklif";
            return new("Yeni talep oluşturmadım. Başka bir villa veya tarih için yardımcı olabilirim.");
        }
        if (text is "merhaba" or "selam" or "merhabalar" or "sa")
        {
            if (h.Asama == "Onay") return new("Merhaba, son özetteki bilgiler doğruysa ONAYLIYORUM yazabilirsiniz.");
            if (h.Asama == "Iletisim" && h.Secim != null) return IletisimSor(h);
            if (h.Secim != null && Eksik(h).Length == 0)
                return new($"Tekrar merhaba! {h.Secim.Ad} için {Tarih(h)} konuşmuştuk. Aynı tercihlerle devam edelim mi?");
            if (h.Asama == "Bilgi" && h.Giris == null && h.Cikis == null && h.Kisi == null)
                return new(ayar.Karsilama + "\nBir personele ulaşmak için “temsilci” yazabilirsiniz.");
        }

        var olumlu = text is "tamam" or "tamamdir" or "olur" or "evet" or "devam" or "devam edelim";
        if (h.Asama == "Onay" && olumlu)
            return new("Henüz kayıt açılmadı. Özeti kabul ediyorsanız yalnızca ONAYLIYORUM yazın.");

        if (h.Asama == "Iletisim")
        {
            if (!ayar.RezervasyonAc || h.Secim == null) return Devret("Rezervasyon kontrolü");
            if (olumlu) return IletisimSor(h);
            if (text is "rezervasyon alalim" or "rezervasyon yapmak istiyorum")
                return IletisimSor(h);
            if (text.EndsWith("bu numara") || Regex.IsMatch(mesaj, @"\d(?:[ ()\-]*\d){9,14}") ||
                (IsimOlabilir(mesaj) && !Regex.IsMatch(text,
                    @"rezervasyon|ödeme|tarih|fiyat|villa|değiş|başka|kişi|kapora|gece|ücret|müsait|iptal")))
                return await Iletisim(h, mesaj, waNo, ct);
        }
        if (h.Asama is "Iletisim" or "Onay")
        {
            h.OnayiKapat();
            h.Asama = "Detay";
        }

        // Doğrudan liste yanıtlarını modele yeniden sınıflandırma. Sıra, müşteriye gösterilen sıradır.
        if (olumlu && h.Secim != null && h.Asama == "Teklif")
            return Sonuc(await Bul(h, new(), ayar, true, ct), null, ayar);
        if (olumlu && h.Secim != null && h.Asama == "Detay")
        {
            if (!ayar.RezervasyonAc) return Devret("Rezervasyon talebi");
            h.Talep = true;
            return Sonuc(await Bul(h, new(), ayar, true, ct), null, ayar);
        }
        if (h.Secenekler.Count > 0)
        {
            if (h.Secenekler.Count(v => Duz(v.Ad) == text) > 1)
                return new("Aynı adda birden fazla villa var. Listedeki numarasını yazar mısınız?");
            int sira = h.Secenekler.FindIndex(v => Duz(v.Ad) == text) + 1;
            if (sira == 0 && Regex.IsMatch(text, @"^\d{1,2}$")) sira = int.Parse(text);
            if (sira > 0)
                return Sonuc(await Bul(h, new() { Sira = sira }, ayar, true, ct), null, ayar);
        }

        var tur = await ai.Baslat(h, ayar, gecmis ?? h.TestGecmisi, mesaj, ct);
        Adim? son = null;
        var calisan = new HashSet<string>();
        for (int i = 0; i < 4; i++)
        {
            Cagri c;
            try { c = await ai.Sec(tur, ayar.RezervasyonAc, ct); }
            catch (api_kiralama.Services.YapayZeka.AiLimitHatasi) { throw; }
            catch (Exception) when (son != null && !ct.IsCancellationRequested)
            {
                return Sonuc(son, null, ayar);
            }
            var p = c.P;
            if (!calisan.Add(c.Ad + JsonSerializer.Serialize(p))) break;
            switch (c.Ad)
            {
                case "temsilci":
                    return Devret("Uzman desteği");
                case "bilgi_al":
                    var bilgi = await Bilgi(p.Sss, ayar, ct);
                    if (bilgi.Devir != null) return bilgi;
                    son = new(bilgi.Metin, "Başka hangi konuda yardımcı olabilirim?");
                    break;
                case "villa_ara":
                    son = await Ara(h, p, ayar, ct);
                    break;
                case "villa_detay":
                case "rezervasyon_hazirla":
                    if (c.Ad == "rezervasyon_hazirla") h.Talep = true;
                    if (h.Secim == null && h.Secenekler.Count > 1 && p.Sira == null && p.Villa == null)
                        return new("Hangi villa için ilerleyelim? Listedeki numarasını veya adını yazar mısınız?");
                    son = await Bul(h, p, ayar, true, ct);
                    break;
                case "teklif_sun":
                    if (son == null)
                        son = await Bul(h, new() { Kapsam = h.Secenekler.Count > 0 ? "bunlardan" : "tum" },
                            ayar, false, ct);
                    return Sonuc(son, p.Metin, ayar, p.Tekrar);
                case "yanitla":
                    return Sonuc(son, p.Metin, ayar);
                default:
                    return Devret("Bilinmeyen araç");
            }
            if (son.Son != null) return son.Son;
            var content = JsonSerializer.Serialize(new
            {
                veri = SohbetGecmisi.Gizle(son.Veri), son.Soru, son.Liste, son.Detay
            });
            tur.Add(new { role = "tool", tool_call_id = c.Id, content });
        }
        return Sonuc(son, null, ayar);
    }

    private static Yanit Sonuc(Adim? adim, string? metin, SatisAyarlari ayar, bool tekrar = false)
    {
        if (adim?.Son != null) return adim.Son;
        var yazi = metin?.Trim() ?? "";
        // Fiyat, bağlantı, onay ve kişisel bilgi toplama metinlerini yalnız sunucu üretir.
        if (yazi.Length > 320 || Regex.IsMatch(Duz(yazi),
            @"\d|[₺€$@]|https?|\bwww\.|\b\w+\.(com|net|tr|org)\b|\b(tl|try|usd|eur|lira|bin|milyon)\b|iban|ödeme|kart |telefon|soyad|kimlik|onayliyorum|onayland|kesinleş|oluştur[ud]|kaydetti|ayird|rezerve edil|kapora|müsait|uygunluk var|indirim"))
            yazi = "";
        if (adim == null)
            return yazi.Length == 0 ? Devret("Yanıt doğrulanamadı") : new(yazi);

        var devam = yazi.EndsWith('?') && (!adim.Detay ||
            Regex.IsMatch(Duz(yazi), "rezervasyon|talep|ilerle|devam|temsilci")) ? yazi : adim.Soru;
        if (yazi.Length > 0 && !yazi.EndsWith('?') && !adim.Detay)
            devam = yazi + " " + adim.Soru;
        if (adim.Veri.Length + devam.Length > 800) devam = adim.Soru;
        return new(adim.Veri + "\n" + devam, Link: adim.Liste && ayar.LinkPaylas, Tekrar: tekrar);
    }


    private static bool IsimOlabilir(string s) => s.Length is > 0 and < 95 && s.Contains(' ') &&
        Regex.IsMatch(s, @"^[\p{L}']{2,}(?:[ -][\p{L}']{2,}){1,4}$");

    private async Task<Yanit> Iletisim(Hafiza h, string mesaj, string? waNo, CancellationToken ct)
    {
        var phone = Regex.Match(mesaj, @"(?<!\d)\+?\d(?:[ ()\-]*\d){9,14}(?!\d)");
        var ayni = Duz(mesaj).EndsWith("bu numara") && waNo != null;
        string isim = ayni ? mesaj.Trim()[..^9].Trim() : (phone.Success ? mesaj.Remove(phone.Index, phone.Length) : mesaj).Trim(' ', ',', '.');
        if (ayni) h.Telefon = waNo;
        else if (phone.Success) h.Telefon = Regex.Replace(phone.Value, @"\D", "");
        if (IsimOlabilir(isim))
            h.AdSoyad = isim;
        if (h.AdSoyad == null)
            return new("Ad soyad bilginizi paylaşır mısınız?");
        if (h.Telefon == null)
            return new("Telefon numaranızı paylaşır mısınız?" +
                (waNo == null ? "" : " Bu hattı kullanmak için “bu numara” yazabilirsiniz."));
        return await Ozet(h, ct);
    }

    private async Task<Yanit> Ozet(Hafiza h, CancellationToken ct)
    {
        if (h.Giris < Bugun || h.Telefon?.Length is not (>= 10 and <= 15)) return Devret("İletişim veya tarih kontrolü");
        var yeni = (await teklifler.Ara(h, 1, null, h.Secim!.Id, ct)).FirstOrDefault();
        if (yeni == null) return Devret("Müsaitlik değişti");
        h.Secim = yeni;
        h.Asama = "Onay";
        h.SonOnayUtc = DateTime.UtcNow.AddMinutes(10);
        return new($"{yeni.Ad} • {Tarih(h)}\n{h.AdSoyad}, telefon son 4 hane {h.Telefon![^4..]}\n" +
            $"Konaklama {TL(yeni.Konaklama)}, temizlik {TL(yeni.Temizlik)}, toplam {TL(yeni.Toplam)}.\n" +
            $"Ayrıca hasar depozitosu {TL(yeni.Depozito)}.\n" +
            "Bekleyen talep için 10 dakika içinde yalnızca ONAYLIYORUM yazın. Kesin rezervasyon için personel onayı gerekir. Vazgeçmek için VAZGEÇ yazın.");
    }

    private async Task<Yanit> Bilgi(int? sss, SatisAyarlari ayar, CancellationToken ct)
    {
        if (sss == null)
        {
            var firma = await db.IsletmeAyarlari.AsNoTracking().FirstOrDefaultAsync(ct);
            if (firma != null && !string.IsNullOrWhiteSpace(firma.Telefon))
                return new($"{firma.IsletmeAdi}\n{firma.Telefon} {firma.Email}");
        }
        if (sss.HasValue && ayar.SssKullan)
        {
            var html = await db.SikcaSorulanSorular.Where(x => x.AktifMi && x.Id == sss)
                .Select(x => x.CevapHtml).FirstOrDefaultAsync(ct);
            if (html != null)
            {
                var text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")).Trim();
                if (text.Length is > 0 and < 800) return new(text);
            }
        }
        return Devret("Bilgi bulunamadı");
    }
}
