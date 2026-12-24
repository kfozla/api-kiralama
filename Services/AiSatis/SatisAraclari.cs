using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed partial class SatisMotoru
{
    private sealed record Adim(string Veri, string Soru, bool Liste = false, bool Detay = false,
        Yanit? Son = null)
    {
        public static Adim Bitir(Yanit cevap) => new("", "", Son: cevap);
        public static Adim Sor(string soru) => Bitir(new(soru));
    }

    private static string[] Eksik(Hafiza h)
    {
        var list = new List<string>();
        if (!h.Giris.HasValue) list.Add("giriş tarihi");
        if (!h.Cikis.HasValue) list.Add("çıkış tarihi");
        if (!h.Kisi.HasValue) list.Add("kişi sayısı");
        return list.ToArray();
    }

    private async Task<Adim> Ara(Hafiza h, Parametre p, SatisAyarlari ayar, CancellationToken ct)
    {
        if (p.Bolge is > 0 && !await db.Bolgeler.AnyAsync(x => x.Id == p.Bolge, ct))
            return Adim.Sor("Hangi bölgeyi tercih edersiniz?");
        var ids = p.Ozellikler?.Distinct().ToList();
        if (ids is { Count: > 0 } && (ids.Count > 12 ||
            await db.EmlakOzellikleri.CountAsync(x => ids.Contains(x.Id), ct) != ids.Count))
            return Adim.Sor("Aradığınız villa özelliklerini biraz açar mısınız?");
        if (p.Kisi is < 1 or > 100) return Adim.Sor("Toplam kaç kişi kalacaksınız?");
        if (p.Yeni)
        {
            h.OnayiKapat();
            h.Giris = h.Cikis = null;
            h.Kisi = h.BolgeId = null;
            h.Butce = null;
            h.OzellikIds = [];
            h.Secim = null;
            h.Secenekler = [];
            h.VillaAdi = null;
        }

        h.Giris = p.Giris ?? h.Giris;
        h.Cikis = p.Cikis ?? h.Cikis;
        h.Kisi = p.Kisi ?? h.Kisi;
        if (p.Butce.HasValue) h.Butce = p.Butce > 0 ? p.Butce : null;
        if (p.Bolge.HasValue) h.BolgeId = p.Bolge > 0 ? p.Bolge : null;
        if (ids != null) h.OzellikIds = ids;
        if (p.Kapsam == "alternatif") h.Talep = false;
        if (p.Talep) h.Talep = true;

        return await Bul(h, p, ayar, false, ct);
    }

    private async Task<Adim> Bul(Hafiza h, Parametre p, SatisAyarlari ayar, bool detay, CancellationToken ct)
    {
        if (h.Talep && !ayar.RezervasyonAc) return Adim.Bitir(Devret("Rezervasyon yetkisi kapalı"));
        var onceki = h.Secenekler;
        var hedef = detay || p.Kapsam == "secili" || (h.Talep && p.Kapsam != "alternatif") ? h.Secim : null;
        if (p.Sira is int sira)
        {
            if (sira < 1 || sira > onceki.Count)
                return Adim.Sor("Son listede bu sıra yok. Hangi villayı tercih edersiniz?");
            hedef = onceki[sira - 1];
        }

        string? ad = string.IsNullOrWhiteSpace(p.Villa) ? null : p.Villa.Trim();
        if (ad != null)
        {
            if (ad.Length > 120 || ad.IndexOfAny(['%', '_', '\\', '\n', '\r']) >= 0)
                return Adim.Sor("İlandaki villa adını paylaşır mısınız?");
            if (p.Sira.HasValue && Duz(hedef!.Ad) != Duz(ad))
                return Adim.Sor("Sıra ve ad farklı villaları gösteriyor. Hangisiyle ilerleyelim?");
            var tam = onceki.Where(v => Duz(v.Ad) == Duz(ad)).ToList();
            hedef = tam.Count == 1 ? tam[0] : null;
        }
        if (hedef == null && p.Kapsam is not ("alternatif" or "bunlardan")) ad ??= h.VillaAdi;
        var eksik = Eksik(h);
        if (eksik.Length > 0)
        {
            h.Asama = h.Talep ? "TalepBilgi" : "Bilgi";
            h.VillaAdi = ad ?? hedef?.Ad;
            var soru = "Müsaitliği kontrol edebilmem için " + string.Join(", ", eksik) + " paylaşır mısınız?";
            if (detay && ad != null)
            {
                var bulunan = await db.Emlaklar.Where(v => v.Yayinda && !v.IsDeleted && v.EmlakAdı == ad)
                    .Select(v => v.Id).Take(2).ToListAsync(ct);
                if (bulunan.Count == 1 && await teklifler.Detay(bulunan[0], ct) is string bilgi)
                    return Adim.Sor(bilgi + "\n" + soru);
            }
            return Adim.Sor(soru);
        }

        if (h.Giris < Bugun || h.Cikis <= h.Giris || h.Cikis!.Value.DayNumber - h.Giris!.Value.DayNumber > 90)
        {
            h.Secim = null;
            h.Secenekler = [];
            return Adim.Sor("Giriş ve çıkışı yıl bilgisiyle yazar mısınız? Bugünden itibaren en fazla 90 gece arayabilirim.");
        }

        var mevcut = onceki.Select(x => x.Id).ToHashSet();
        var sonuc = await teklifler.Ara(h, Math.Max(2, ayar.OneriSayisi), hedef == null ? ad : null,
            hedef?.Id, ct, p.Kapsam == "bunlardan" ? mevcut : null, p.Kapsam == "alternatif" ? mevcut : null);
        h.VillaAdi = null;
        if (sonuc.Count == 0)
        {
            if (p.Kapsam != "alternatif" || p.Giris != null || p.Cikis != null || p.Kisi != null ||
                p.Ozellikler != null || p.Bolge != null || p.Butce != null)
            {
                h.Secenekler = [];
                h.Secim = null;
                h.Asama = h.Talep ? "TalepBilgi" : "Bilgi";
            }
            return new($"{Tarih(h)} için bu kriterlerle {(p.Kapsam == "alternatif" ? "başka " : "")}uygun villa bulamadım.",
                "Tarihleri veya tercihleri değiştirmek ister misiniz?");
        }

        var exact = sonuc.Where(v => Duz(v.Ad) == Duz(ad ?? "")).ToList();
        var tek = exact.Count == 1 ? exact[0] : sonuc.Count == 1 ? sonuc[0] : null;
        h.Secim = tek;
        h.Asama = h.Talep ? "TalepBilgi" : "Teklif";
        if ((detay || h.Talep) && tek != null)
        {
            // Detay bakarken orijinal numaralandırmayı kaybetme.
            if (detay && mevcut.Contains(tek.Id))
                h.Secenekler = onceki.Select(x => x.Id == tek.Id ? tek : x).ToList();
            else h.Secenekler = [tek];
            if (h.Talep)
            {
                h.Asama = "Iletisim";
                return Adim.Bitir(IletisimSor(h));
            }
            var bilgi = await teklifler.Detay(tek.Id, ct);
            if (bilgi == null) return Adim.Bitir(Devret("İlan değişti"));
            h.Asama = "Detay";
            return new($"{bilgi}\n{Tarih(h)} için toplam {TL(tek.Toplam)}. Hasar depozitosu {TL(tek.Depozito)} ayrıca alınır.",
                ayar.RezervasyonAc
                    ? "Rezervasyon talebini hazırlamamı isterseniz “devam” yazmanız yeterli. İlerleyelim mi?"
                    : "Rezervasyon için sizi temsilcimize yönlendireyim mi?", Detay: true);
        }

        h.Secenekler = sonuc.Take(ayar.OneriSayisi).ToList();
        h.Secim = h.Secenekler.Count == 1 ? h.Secenekler[0] : null;
        var satirlar = h.Secenekler.Select((x,i) => $"{i+1}. {KisaAd(x.Ad)} — {TL(x.Toplam)}");
        return new($"{Tarih(h)} için seçenekleriniz\n" + string.Join("\n", satirlar) +
            "\nVarsa temizlik ücreti dahildir. Hasar depozitosu ayrıdır.",
            "Hangisini inceleyelim? Villa adını veya listedeki numarasını yazabilirsiniz.", Liste: true);
    }

    private static string KisaAd(string ad) => ad.Length <= 60 ? ad : ad[..57] + "…";

    private static Yanit IletisimSor(Hafiza h) =>
        new($"{h.Secim!.Ad} • {Tarih(h)}, toplam {TL(h.Secim.Toplam)}.\n" +
            "Rezervasyon talebini hazırlamak için ad soyad ve telefonunuzu tek mesajda paylaşır mısınız? " +
            "Özeti onaylamadan kayıt açılmayacak.");
}
