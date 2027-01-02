using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed record AlternatifTarih(DateOnly Giris, DateOnly Cikis, AramaFiyat Fiyat);

public sealed class SiteHatasi(int http, string kod, string mesaj) : Exception(mesaj)
{
    public int Http => http;
    public string Kod => kod;
    public List<AlternatifTarih>? Alternatifler { get; init; }
    public static SiteHatasi Yok() => new(404, "Bulunamadi", "Yayında böyle bir kayıt yok.");
}

// Kapalı aralıkların kaynağı ve rezervasyon kimlikleri hiçbir zaman siteye taşınmaz.
internal sealed record Aralik(int Id, DateOnly Bas, DateOnly Son);
internal sealed record KisaTatil(DateOnly Giris, DateOnly Cikis, AramaFiyat Fiyat);
internal sealed class MusteriTakvim
{
    readonly ILookup<int, EmlakFiyat> fiyat;
    readonly ILookup<int, EmlakIndirim> indirim;
    readonly ILookup<int, Aralik> dolu;
    readonly Dictionary<int, AramaFiyatTakvimi> hesap = [];

    private MusteriTakvim(List<EmlakFiyat> f, List<EmlakIndirim> i, IEnumerable<Aralik> b)
    {
        fiyat = f.ToLookup(x => x.EmlakId);
        indirim = i.ToLookup(x => x.EmlakId);
        dolu = b.OrderBy(x => x.Bas).ToLookup(x => x.Id);
    }

    public static async Task<MusteriTakvim> Oku(AppDbContext db, int[] ids, DateOnly bas, DateOnly son, CancellationToken ct)
    {
        if (ids.Length == 0) return new([], [], []);
        var f = await db.EmlakFiyatlari.AsNoTracking().Where(x => ids.Contains(x.EmlakId) &&
            x.BaslangicTarihi < son && x.BitisTarihi > bas).ToListAsync(ct);
        var i = await db.EmlakIndirimleri.AsNoTracking().Where(x => ids.Contains(x.EmlakId) &&
            x.BaslangicTarihi < son && x.BitisTarihi > bas).ToListAsync(ct);
        var bloklar = await db.EmlakBlokeTarihler.AsNoTracking().Where(x => ids.Contains(x.EmlakId) &&
            x.BaslangicTarihi <= son && x.BitisTarihi >= bas)
            .Select(x => new Aralik(x.EmlakId, x.BaslangicTarihi, x.BitisTarihi)).ToListAsync(ct);
        var kayitlar = await db.Rezervasyonlar.AsNoTracking().Where(x => ids.Contains(x.EmlakId) &&
            x.Durum != RezervasyonDurumu.IptalEdildi && x.GirisTarihi <= son && x.CikisTarihi >= bas)
            .Select(x => new Aralik(x.EmlakId, x.GirisTarihi, x.CikisTarihi)).ToListAsync(ct);
        return new(f, i, bloklar.Concat(kayitlar));
    }

    public bool Dolu(int id, DateOnly bas, DateOnly son) => dolu[id].Any(x => x.Bas < son && x.Son > bas);
    public decimal Indirim(int id, DateOnly bas, DateOnly son) => indirim[id]
        .Where(x => x.BaslangicTarihi < son && x.BitisTarihi > bas && x.IndirimYuzdesi is > 0 and <= 100)
        .Select(x => x.IndirimYuzdesi).DefaultIfEmpty().Max();

    public AramaFiyat? Tutar(Emlak v, DateOnly bas, DateOnly son, AdvancedSearchRequest? filtre = null)
    {
        if (!hesap.TryGetValue(v.Id, out var motor))
            hesap[v.Id] = motor = new AramaFiyatTakvimi(fiyat[v.Id], indirim[v.Id]);
        var sonuc = motor.Quote(v, bas, son, filtre ?? new());
        return sonuc is { MinGecelik: > 0 } ? sonuc : null;
    }

    // Sabit fiyatlı kesitleri tek kez değerlendir. Dolu ve eksik fiyatlı günleri es geç.
    public decimal? Baslangic(Emlak v, DateOnly bas, DateOnly son)
    {
        var sinirlar = new SortedSet<DateOnly> { bas };
        foreach (var r in fiyat[v.Id]) { sinirlar.Add(r.BaslangicTarihi); sinirlar.Add(r.BitisTarihi); }
        foreach (var r in indirim[v.Id]) { sinirlar.Add(r.BaslangicTarihi); sinirlar.Add(r.BitisTarihi); }
        foreach (var r in dolu[v.Id]) sinirlar.Add(r.Son);
        return sinirlar.Where(d => d >= bas && d < son && !Dolu(v.Id, d, d.AddDays(1)))
            .Select(d => Tutar(v, d, d.AddDays(1))?.MinGecelik).Min();
    }

    public KisaTatil? Firsat(Emlak v, DateOnly bas, DateOnly son)
    {
        DateOnly? onceki = null;
        foreach (var r in dolu[v.Id])
        {
            if (onceki is DateOnly a && a >= bas && r.Bas <= son)
            {
                var gece = r.Bas.DayNumber - a.DayNumber;
                if (gece is >= 2 and <= 4 && gece >= v.MinimumKonaklamaSuresi &&
                    Tutar(v, a, r.Bas) is { } toplam) return new(a, r.Bas, toplam);
            }
            if (onceki == null || onceki < r.Son) onceki = r.Son;
        }
        return null;
    }
}

public sealed partial class MusteriKatalog
{
    public static DateOnly Bugun => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    static void Tarihler(DateOnly bas, DateOnly son, int limit = 90)
    {
        if (bas < Bugun || son <= bas || son > Bugun.AddYears(2) || son.DayNumber - bas.DayNumber > limit)
            throw new SiteHatasi(400, "Tarih", $"Önümüzdeki iki yıl içinde 1–{limit} gece seçin.");
    }

    public async Task<object> Takvim(int id, DateOnly? giris, DateOnly? cikis, CancellationToken ct)
    {
        var bas = giris ?? Bugun;
        var son = cikis ?? bas.AddDays(Math.Min(60, DateOnly.MaxValue.DayNumber - bas.DayNumber));
        Tarihler(bas, son, 366);
        var v = await Yayin.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw SiteHatasi.Yok();
        var t = await MusteriTakvim.Oku(db, [id], bas, son, ct);
        var gunler = Enumerable.Range(0, son.DayNumber - bas.DayNumber).Select(i =>
        {
            var tarih = bas.AddDays(i);
            var dolu = t.Dolu(id, tarih, tarih.AddDays(1));
            var gecelik = dolu ? null : t.Tutar(v, tarih, tarih.AddDays(1))?.MinGecelik;
            return new
            {
                tarih,
                gecelik,
                durum = dolu ? "dolu" : gecelik == null ? "fiyatSor" : "musait",
                indirim = gecelik == null ? 0 : t.Indirim(id, tarih, tarih.AddDays(1))
            };
        }).ToArray();
        return new
        {
            villaId = id,
            giris = bas,
            cikis = son,
            minimumGece = v.MinimumKonaklamaSuresi,
            paraBirimi = "TRY",
            gunler
        };
    }

    // Aynı gece sayısı korunur. Eşit uzaklıkta önce daha erken tarih gösterilir.
    async Task<List<AlternatifTarih>> Alternatifler(Emlak v, KonaklamaSorgu q, CancellationToken ct)
    {
        var ilk = DateOnly.FromDayNumber(Math.Max(Bugun.DayNumber, q.Giris.DayNumber - 30));
        var son = DateOnly.FromDayNumber(Math.Min(Bugun.AddYears(2).DayNumber, q.Cikis.DayNumber + 30));
        var t = await MusteriTakvim.Oku(db, [v.Id], ilk, son, ct);
        var sonuc = new List<AlternatifTarih>();
        for (int fark = 1; fark <= 30; fark++)
        {
            foreach (int i in new[] { -fark, fark })
            {
                var a = q.Giris.AddDays(i);
                var b = q.Cikis.AddDays(i);
                if (a < ilk || b > son || t.Dolu(v.Id, a, b)) continue;
                if (t.Tutar(v, a, b) is { } fiyat) sonuc.Add(new(a, b, fiyat));
                if (sonuc.Count == 3) return sonuc;
            }
        }
        return sonuc;
    }

    public async Task<MusteriFiyati> Hesapla(KonaklamaSorgu q, CancellationToken ct)
    {
        Tarihler(q.Giris, q.Cikis);
        var v = await Yayin.SingleOrDefaultAsync(x => x.Id == q.VillaId, ct) ?? throw SiteHatasi.Yok();
        if (q.Kisi < 1 || q.Kisi > v.Kapasite) throw new SiteHatasi(400, "Kapasite", "Kişi sayısını kontrol edin.");
        if (q.Cikis.DayNumber - q.Giris.DayNumber < v.MinimumKonaklamaSuresi)
            throw new SiteHatasi(409, "MinimumGece", $"En az {v.MinimumKonaklamaSuresi} gece seçin.");
        var t = await MusteriTakvim.Oku(db, [v.Id], q.Giris, q.Cikis, ct);
        if (t.Dolu(v.Id, q.Giris, q.Cikis))
            throw new SiteHatasi(409, "Dolu", "Bu tarihler artık müsait değil. Başka tarihler seçin.")
            { Alternatifler = await Alternatifler(v, q, ct) };
        var fiyat = t.Tutar(v, q.Giris, q.Cikis) ??
            throw new SiteHatasi(409, "FiyatSor", "Bu tarihler için fiyatı acenteden öğrenebilirsiniz.");
        var oran = await db.IsletmeAyarlari.AsNoTracking().OrderBy(x => x.Id).Select(x => (decimal?)x.OnOdemeOrani).FirstOrDefaultAsync(ct);
        if (oran == null) throw new SiteHatasi(503, "Ayar", "Fiyat hesabı şu anda kullanılamıyor.");
        return new(v.Id, v.EmlakAdı, q.Giris, q.Cikis, q.Kisi, fiyat, v.HasarDepozitosu,
            Math.Round(fiyat.Konaklama * oran.Value / 100m, 2, MidpointRounding.AwayFromZero));
    }
}
