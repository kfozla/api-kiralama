using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class EmlakTanimService(AppDbContext db)
{
    public static async Task Varsayilanlar(AppDbContext db, IEnumerable<Emlak> villas, CancellationToken ct = default)
    {
        var defaults = await db.Set<EmlakTanim>().AsNoTracking()
            .Where(t => t.Aktif && t.Goster && (t.Tur == "kural" || t.Tur == "hizmet")).ToListAsync(ct);
        foreach (var villa in villas)
            villa.Tercihler = defaults.Select(t => new VillaTercih { TanimId = t.Id, Durum = t.Durum, Aciklama = t.Aciklama }).ToList();
    }

    // Gönderilmeyen liste eski istemcilerde kayıtları korur. Boş liste tüm aktif seçimleri kaldırır.
    public async Task Uygula(Emlak villa, List<TercihGirdi>? values, List<KategoriKarar>? kararlar=null)
    {
        await WebService.Karar(db,villa,kararlar);
        if (values == null)
        {
            if (villa.Id == 0) await Varsayilanlar(db, [villa]);
            return;
        }
        var available = await db.Set<EmlakTanim>().AsNoTracking()
            .Where(x => x.Aktif && x.Tur != "mesafe").ToDictionaryAsync(x => x.Id);
        // Pasifleştirilen satırlar düzenleme sırasında kaybolmasın.
        var saved = villa.Tercihler.ToDictionary(x => x.TanimId);
        var seen = new HashSet<int>();
        foreach (var input in values)
        {
            if (input == null || !seen.Add(input.TanimId))
                throw new ArgumentException("Aynı tanım birden fazla kez seçilemez.");
            saved.TryGetValue(input.TanimId, out var row);
            if (!available.TryGetValue(input.TanimId, out var t))
            {
                if (row != null && row.Durum == input.Durum && row.Aciklama == (input.Aciklama ?? "")) continue;
                throw new ArgumentException("Tanım artık aktif değil. Sayfayı yenileyin.");
            }
            if (!t.Uygun(input.Durum) || input.Aciklama?.Length > 400)
                throw new ArgumentException("Ev kuralları veya hizmetlerde geçersiz seçim var. Tanımları kontrol edin.");
            if (row == null)
            {
                row = new VillaTercih { TanimId = input.TanimId };
                villa.Tercihler.Add(row);
            }
            row.Durum = input.Durum;
            row.Aciklama = input.Aciklama?.Trim() ?? "";
        }
        villa.Tercihler.RemoveAll(x => available.ContainsKey(x.TanimId) && !seen.Contains(x.TanimId));
    }

    public static double Metre(double lat, double lng, double otherLat, double otherLng)
    {
        const double rad = Math.PI / 180;
        var a = Math.Pow(Math.Sin((otherLat - lat) * rad / 2), 2) + Math.Cos(lat * rad) * Math.Cos(otherLat * rad) *
            Math.Pow(Math.Sin((otherLng - lng) * rad / 2), 2);
        return 12742000 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }

    public async Task<object> Mesafeler(double lat, double lng, CancellationToken ct)
    {
        var types = await db.Set<EmlakTanim>().AsNoTracking().Where(t => t.Aktif && t.Tur == "mesafe")
            .OrderBy(t => t.Sira).ThenBy(t => t.Id).ToListAsync(ct);
        var places = await db.Set<CevreYeri>().AsNoTracking().Where(y => y.Aktif).ToListAsync(ct);
        var groups = places.ToLookup(y => y.TanimId);
        return types.SelectMany(t => groups[t.Id].Select(y => new
        {
            y.Id,
            y.Ad,
            t.Ikon,
            tur = t.Ad,
            metre = Metre(lat, lng, y.Latitude, y.Longitude)
        }).OrderBy(x => x.metre).ThenBy(x => x.Id).Take(t.Adet)).ToArray();
    }
}
