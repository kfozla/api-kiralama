using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed class SatisMotoru(AppDbContext db, INiyetOkuyucu ai, VillaTeklifServisi teklifler)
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
        CancellationToken ct)
    {
        string text = Duz(mesaj).TrimEnd('!', '.', '?');
        if (mesaj.Length > 1800 || Regex.IsMatch(text,
            @"\b(temsilci\w*|insan|yetkili\w*|şikayet\w*|sikayet\w*|iptal\w*|pazarlik|acil|personel\w*)\b"))
            return Devret("Personel talebi");

        if (text is "merhaba" or "selam" or "merhabalar" or "sa")
            return new(ayar.Karsilama + "\nBir personele ulaşmak için “temsilci” yazabilirsiniz.");

        if (h.Asama == "Onay" && OnayMi(mesaj))
        {
            if (!ayar.RezervasyonAc || h.Secim == null || h.Telefon == null ||
                h.AdSoyad == null || h.KayitId != null || h.SonOnayUtc == null)
                return Devret("Onay bilgisi eksik");
            if (DateTime.UtcNow >= h.SonOnayUtc)
                return await Ozet(h, ct);
            return new("Rezervasyon talebi", Kaydet: true);
        }

        if (text is "vazgeç" or "vazgeçtim" or "hayir")
        {
            h.Temizle();
            h.Asama = "Teklif";
            return new("Yeni talep oluşturmadım. Başka bir villa veya tarih için yardımcı olabilirim.");
        }

        if (h.Asama == "Iletisim")
        {
            if (!ayar.RezervasyonAc) return Devret("Rezervasyon kapalı");
            return await Iletisim(h, mesaj, waNo, ct);
        }

        // Özetten sonraki herhangi bir değişiklik eski onayı geçersiz kılar.
        if (h.Asama == "Onay")
        {
            h.Temizle();
            h.Asama = "Teklif";
        }
        if (text == "onayliyorum") return new("Önce villa ve tarih seçerek güncel bir özet oluşturalım.");

        var n = await ai.Oku(mesaj, h, ayar.SssKullan, ct);
        if (n.Islem == "devir") return Devret("Uzman desteği");
        if (n.Islem == "merhaba") return new(ayar.Karsilama + "\nPersonel için “temsilci” yazabilirsiniz.");
        if (n.Islem is "sss" or "iletisim") return await Bilgi(n, ayar, ct);
        if (n.Islem is not ("ara" or "detay" or "talep") || n.Belirsiz)
            return Devret("Belirsiz istek");

        if (n.Bolge.HasValue && !await db.Bolgeler.AnyAsync(b => b.Id == n.Bolge, ct))
            return Devret("Bölge eşleşmedi");
        var ids = n.Ozellikler.Distinct().ToList();
        if (ids.Count > 12 || (ids.Count > 0 &&
            await db.EmlakOzellikleri.CountAsync(x => ids.Contains(x.Id), ct) != ids.Count))
            return Devret("Özellik eşleşmedi");

        var onceki = h.Secenekler;
        if (n.Sira.HasValue && n.Villa != null && n.Sira > 0 && n.Sira <= onceki.Count &&
            Duz(onceki[n.Sira.Value - 1].Ad) != Duz(n.Villa))
            return new("Villa adı ve sıra numarası farklı. Tam ilan adını paylaşır mısınız?");
        var hedef = h.Secim;
        if (n.Sira.HasValue)
        {
            if (n.Sira < 1 || n.Sira > onceki.Count) return new("Hangi villayı seçtiniz? Adını yazar mısınız?");
            hedef = onceki[n.Sira.Value - 1];
        }
        string? ad = n.Villa?.Trim();
        if (string.IsNullOrEmpty(ad)) ad = null;
        if (ad != null)
        {
            if (ad.Length > 120 || ad.IndexOfAny(['%', '_', '\\']) >= 0)
                return new("İlandaki villa adını paylaşabilir misiniz?");
            var aday = onceki.Where(x => Duz(x.Ad) == Duz(ad)).ToList();
            hedef = aday.Count == 1 ? aday[0] : null;
        }
        h.Giris = n.Giris;
        h.Cikis = n.Cikis;
        h.Kisi = n.Kisi;
        h.Butce = n.Butce;
        h.OzellikIds = ids;
        h.BolgeId = n.Bolge;
        if (h.Butce <= 0) h.Butce = null;
        if (h.Kisi is < 1 or > 100) h.Kisi = null;
        var talep = n.Islem == "talep" || h.Asama == "TalepBilgi";
        if (talep && !ayar.RezervasyonAc) return Devret("Rezervasyon yetkisi kapalı");
        if (!talep && n.Islem == "ara" && ad == null && !n.Sira.HasValue) hedef = null;

        var eksik = new List<string>();
        if (!h.Giris.HasValue) eksik.Add("giriş tarihi");
        if (!h.Cikis.HasValue) eksik.Add("çıkış tarihi");
        if (!h.Kisi.HasValue) eksik.Add("kişi sayısı");
        if (eksik.Count > 0)
        {
            if (talep) h.Asama = "TalepBilgi";
            h.Secim = hedef;
            h.VillaAdi = ad ?? h.VillaAdi;
            if (n.Islem == "detay" && ad != null)
            {
                var bulunan = await db.Emlaklar.Where(v => v.Yayinda && !v.IsDeleted && v.EmlakAdı == ad)
                    .Select(v => v.Id).Take(2).ToListAsync(ct);
                if (bulunan.Count == 1 && await teklifler.Detay(bulunan[0], ct) is string detay)
                    return new(detay + "\nMüsaitlik için " + string.Join(", ", eksik) + " bilgisi paylaşır mısınız?");
            }
            return new("Arama için şu bilgileri paylaşır mısınız? " + string.Join(", ", eksik));
        }
        if (h.Giris < Bugun || h.Cikis <= h.Giris || h.Cikis!.Value.DayNumber - h.Giris!.Value.DayNumber > 90)
            return new("Gelecek tarihler için giriş ve çıkış gününü yıl bilgisiyle yazar mısınız? En fazla 90 gece arayabilirim.");

        ad ??= hedef == null ? h.VillaAdi : null;
        h.VillaAdi = null;
        h.Secim = null;
        h.Asama = "Bilgi";
        var kapsam = n.SonTekliften ? onceki.Select(x => x.Id).ToHashSet() : null;
        h.Secenekler = await teklifler.Ara(h, Math.Max(2, ayar.OneriSayisi), ad, hedef?.Id, ct, kapsam);
        if (h.Secenekler.Count == 0)
            return new($"{Tarih(h)} için uygun bir seçenek bulamadım. Tarihleri veya tercihleri değiştirmek ister misiniz?");

        if (talep || n.Islem == "detay")
        {
            var exact = h.Secenekler.Where(v => Duz(v.Ad) == Duz(ad ?? "")).ToList();
            var secilen = exact.Count == 1 ? exact[0] :
                h.Secenekler.Count == 1 && (ad != null || hedef != null || onceki.Count == 1) ? h.Secenekler[0] : null;
            if (secilen != null)
            {
                h.Secim = secilen;
                if (talep)
                {
                    h.Asama = "Iletisim";
                    return new($"{secilen.Ad} için {Tarih(h)}. Talep oluşturmak için ad soyad ve telefonunuzu tek mesajda yazar mısınız?" +
                        (waNo == null ? "\nÖrnek: Ayşe Kaya 05XXXXXXXXX" :
                        "\nBu numarayı kullanmak için “Ayşe Kaya bu numara” şeklinde yazabilirsiniz."));
                }
                var detay = await teklifler.Detay(secilen.Id, ct);
                h.Asama = "Teklif";
                return detay == null ? Devret("İlan değişti") :
                    new($"{detay}\n{Tarih(h)} için toplam {TL(secilen.Toplam)}.");
            }
        }

        h.Asama = "Teklif";
        h.Secenekler = h.Secenekler.Take(ayar.OneriSayisi).ToList();
        if (h.Secenekler.Count == 1) h.Secim = h.Secenekler[0];
        var satirlar = h.Secenekler.Select((x,i) => $"{i+1}. {x.Ad} — {TL(x.Toplam)}");
        return new($"{Tarih(h)} için seçenekleriniz\n" + string.Join("\n", satirlar) +
            "\nToplamlara varsa temizlik ücreti dahildir. Hasar depozitosu ayrıdır. Hangi villayı inceleyelim?",
            Link: ayar.LinkPaylas);
    }

    private async Task<Yanit> Iletisim(Hafiza h, string mesaj, string? waNo, CancellationToken ct)
    {
        var phone = Regex.Match(mesaj, @"(?<!\d)\+?\d(?:[ ()\-]*\d){9,14}(?!\d)");
        var ayni = Duz(mesaj).EndsWith("bu numara") && waNo != null;
        string isim = ayni ? mesaj.Trim()[..^9].Trim() : (phone.Success ? mesaj.Remove(phone.Index, phone.Length) : mesaj).Trim(' ', ',', '.');
        if (ayni) h.Telefon = waNo;
        else if (phone.Success) h.Telefon = Regex.Replace(phone.Value, @"\D", "");
        if (isim.Length is > 0 and < 95 &&
            Regex.IsMatch(isim, @"^[\p{L}']{2,}(?:[ -][\p{L}']{2,}){1,4}$") && isim.Contains(' '))
            h.AdSoyad = isim;
        if (h.AdSoyad == null || h.Telefon == null)
            return new("Lütfen ad soyad ve telefonunuzu “Ayşe Kaya 05XXXXXXXXX” şeklinde gönderin. Tercih değiştirmek için “vazgeç” yazın.");
        return await Ozet(h, ct);
    }

    private async Task<Yanit> Ozet(Hafiza h, CancellationToken ct)
    {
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

    private async Task<Yanit> Bilgi(Niyet n, SatisAyarlari ayar, CancellationToken ct)
    {
        if (n.Islem == "iletisim")
        {
            var firma = await db.IsletmeAyarlari.AsNoTracking().FirstOrDefaultAsync(ct);
            if (firma != null && !string.IsNullOrWhiteSpace(firma.Telefon))
                return new($"{firma.IsletmeAdi}\n{firma.Telefon} {firma.Email}");
        }
        if (n.Islem == "sss" && ayar.SssKullan)
        {
            var html = await db.SikcaSorulanSorular.Where(x => x.AktifMi && x.Id == n.Sss)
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
