using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public record VillaOlcut(int Id, int BolgeId, int Tip, int Kapasite, int Oda, double? Lat, double? Lng,
    int[] Ozellikler, HavuzOlcut[] Havuzlar, KuralOlcut[] Kurallar, bool Varsayilan = false);
public record HavuzOlcut(string Tip, int Korunak);
public record KuralOlcut(int Id, string Durum);
public record Sonuc(int Id, bool Otomatik, bool Dahil, int Sira, bool Vitrin);

// Kural sonuçları kayda kopyalanmaz. Önizleme ve kalıcı listeler aynı seçiciyi kullanır.
public sealed class WebEslesme(IEnumerable<Bolge> bolgeler, IEnumerable<CevreYeri> yerler)
{
    readonly Dictionary<int, int?> ust = bolgeler.ToDictionary(x => x.Id, x => x.ParentBolgeId);
    readonly ILookup<int, CevreYeri> noktalar = yerler.Where(x => x.Aktif).ToLookup(x => x.TanimId);
    readonly Dictionary<(int, int), double> mesafeler = [];

    public static async Task<WebEslesme> Kur(AppDbContext db, CancellationToken ct) =>
        new(await db.Bolgeler.AsNoTracking().ToListAsync(ct), await db.Set<CevreYeri>().AsNoTracking().Where(x => x.Aktif).ToListAsync(ct));

    public static Task<List<VillaOlcut>> Oku(AppDbContext db, CancellationToken ct) => Sorgu(db).ToListAsync(ct);

    public static IQueryable<VillaOlcut> Sorgu(AppDbContext db, bool site = false, int? id = null) =>
        db.Emlaklar.AsNoTracking().Where(x => !x.IsDeleted && (!id.HasValue || x.Id == id) &&
                (!site || x.Yayinda && x.SeoKaydi != null && x.SeoKaydi.Slug != "")).AsSplitQuery()
            .Select(x => new VillaOlcut(x.Id, x.BolgeId, (int)x.EmlakTipi, x.Kapasite, x.YatakOdasıSayısı,
                x.Latitude, x.Longitude, x.EmlakOzellikleri.Select(a => a.Id).ToArray(),
                x.HavuzBilgileri!.Select(h => new HavuzOlcut(h.HavuzTipi, (int)h.HavuzKorunakTipi)).ToArray(),
                x.Tercihler.Select(t => new KuralOlcut(t.TanimId, t.Durum)).ToArray(), false));

    bool Bolgede(int id, int[] secim, bool alt)
    {
        for (int i = 0; i <= ust.Count; i++)
        {
            if (secim.Contains(id)) return true;
            if (!alt || ust.GetValueOrDefault(id) is not int parent) break;
            id = parent;
        }
        return false;
    }

    bool Kural(VillaOlcut v, WebFiltre f, Dictionary<int, HashSet<int>>? kategoriler)
    {
        if (f.Mod == "manuel" || !f.KriterVar()) return false;
        if (f.Bolgeler.Length != 0 && !Bolgede(v.BolgeId, f.Bolgeler, f.AltBolgeler)) return false;
        if (f.Tip.HasValue && v.Tip != f.Tip || v.Kapasite < f.Min || v.Kapasite > f.Max || v.Oda < f.Oda) return false;
        if ((f.Korunak != null || f.Havuz != "") && !v.Havuzlar.Any(h =>
            (f.Korunak == null || h.Korunak == f.Korunak) && (f.Havuz == "" || h.Tip == f.Havuz))) return false;
        if (f.Kural != null && !v.Kurallar.Any(t => t.Id == f.Kural && t.Durum == f.Durum)) return false;
        if (f.Ozellikler.Length + f.Kategoriler.Length > 0)
        {
            var checks = f.Ozellikler.Select(id => v.Ozellikler.Contains(id))
                .Concat(f.Kategoriler.Select(id => kategoriler?.GetValueOrDefault(id)?.Contains(v.Id) == true));
            if (!(f.Tumu ? checks.All(x => x) : checks.Any(x => x))) return false;
        }
        if (f.Mesafe is int m)
        {
            if (v.Lat == null || v.Lng == null || f.Metre == null) return false;
            if (!mesafeler.TryGetValue((v.Id, m), out double distance))
                mesafeler[(v.Id, m)] = distance = noktalar[m].Select(p => EmlakTanimService.Metre(v.Lat.Value, v.Lng.Value, p.Latitude, p.Longitude))
                    .DefaultIfEmpty(double.PositiveInfinity).Min();
            if (distance > f.Metre) return false;
        }
        return true;
    }

    public List<Sonuc> Sec(WebForm form, IEnumerable<VillaOlcut> villalar, Dictionary<int, HashSet<int>>? kategoriler = null)
    {
        var secimler = form.Uyeler.ToDictionary(x => x.Id);
        return villalar.Select(v =>
        {
            var elle = secimler.GetValueOrDefault(v.Id);
            var oto = form.BolgeId is int id ? Bolgede(v.BolgeId, [id], true) : Kural(v, form.Filtre, kategoriler);
            var dahil = form.BolgeId != null || form.Filtre.Mod == "oto" ? oto :
                elle?.Durum switch { "dahil" => true, "haric" => false, _ => oto };
            return new Sonuc(v.Id, oto, dahil, elle?.Sira ?? 0, elle?.Vitrin ?? false);
        }).OrderByDescending(x => x.Vitrin).ThenBy(x => x.Sira == 0 ? int.MaxValue : x.Sira).ThenByDescending(x => x.Id).ToList();
    }

    public Dictionary<int, HashSet<int>> Kategoriler(IEnumerable<WebForm> formlar, List<VillaOlcut> villalar) =>
        formlar.Where(x => x.Aktif).ToDictionary(x => x.Id, x => Sec(x, villalar).Where(a => a.Dahil).Select(a => a.Id).ToHashSet());
}
