
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class SabitGiderService
{
    private readonly AppDbContext _db;

    public SabitGiderService(AppDbContext db)
    {
        _db = db;
    }

    private static SabitGiderResponse Map(
        SabitGider gider,
        DateOnly currentMonth)
    {
        var active =
            gider.BaslangicAyi <= currentMonth &&
            (gider.BitisAyi == null ||
             gider.BitisAyi > currentMonth);

        var amount = gider.TutarGecmisi
            .Where(x => x.GecerlilikAyi <= currentMonth)
            .OrderByDescending(x => x.GecerlilikAyi)
            .Select(x => (decimal?)x.Tutar)
            .FirstOrDefault();

        return new SabitGiderResponse(
            gider.Id,
            gider.Ad,
            gider.Kategori,
            gider.Aciklama,
            gider.BaslangicAyi,
            gider.BitisAyi,
            amount,
            active
        );
    }

    public async Task<List<SabitGiderResponse>> GetAllAsync(
        CancellationToken ct)
    {
        var month = MuhasebeTarihHelper.BuAy();

        var items = await _db.SabitGiderler
            .AsNoTracking()
            .Include(x => x.TutarGecmisi)
            .OrderBy(x => x.Ad)
            .ToListAsync(ct);

        return items
            .Select(x => Map(x, month))
            .ToList();
    }

    public async Task<SabitGiderResponse?> GetAsync(
        int id,
        CancellationToken ct)
    {
        var item = await _db.SabitGiderler
            .AsNoTracking()
            .Include(x => x.TutarGecmisi)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        return item == null
            ? null
            : Map(item, MuhasebeTarihHelper.BuAy());
    }

    public async Task<SabitGiderResponse> CreateAsync(
        SabitGiderCreateRequest request,
        CancellationToken ct)
    {
        var month = MuhasebeTarihHelper.AyBasi(
            request.BaslangicAyi);

        var gider = new SabitGider
        {
            Ad = request.Ad.Trim(),
            Kategori = request.Kategori.Trim(),
            Aciklama = request.Aciklama?.Trim(),
            BaslangicAyi = month,
            CreatedAt = DateTime.UtcNow
        };

        gider.TutarGecmisi.Add(
            new SabitGiderTutarGecmisi
            {
                Tutar = request.Tutar,
                GecerlilikAyi = month,
                CreatedAt = DateTime.UtcNow
            });

        _db.SabitGiderler.Add(gider);
        await _db.SaveChangesAsync(ct);

        return Map(gider, MuhasebeTarihHelper.BuAy());
    }

    public async Task<SabitGiderResponse?> UpdateAsync(
        int id,
        SabitGiderUpdateRequest request,
        CancellationToken ct)
    {
        var gider = await _db.SabitGiderler
            .Include(x => x.TutarGecmisi)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (gider == null)
            return null;

        gider.Ad = request.Ad.Trim();
        gider.Kategori = request.Kategori.Trim();
        gider.Aciklama = request.Aciklama?.Trim();

        await _db.SaveChangesAsync(ct);

        return Map(gider, MuhasebeTarihHelper.BuAy());
    }

    public async Task<SabitGiderResponse?> UpdateAmountAsync(
        int id,
        decimal amount,
        CancellationToken ct)
    {
        var gider = await _db.SabitGiderler
            .Include(x => x.TutarGecmisi)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (gider == null)
            return null;

        var effectiveMonth =
            MuhasebeTarihHelper.SonrakiAy();

        if (gider.BitisAyi.HasValue &&
            gider.BitisAyi.Value <= effectiveMonth)
        {
            throw new InvalidOperationException(
                "Durdurulmuş giderin tutarı değiştirilemez.");
        }

        // Baslangic gelecek ay ise ilk aktif ayda uygula.
        if (gider.BaslangicAyi > effectiveMonth)
            effectiveMonth = gider.BaslangicAyi;

        var existing = gider.TutarGecmisi
            .FirstOrDefault(x =>
                x.GecerlilikAyi == effectiveMonth);

        if (existing != null)
        {
            existing.Tutar = amount;
        }
        else
        {
            gider.TutarGecmisi.Add(
                new SabitGiderTutarGecmisi
                {
                    GecerlilikAyi = effectiveMonth,
                    Tutar = amount,
                    CreatedAt = DateTime.UtcNow
                });
        }

        await _db.SaveChangesAsync(ct);

        return Map(gider, MuhasebeTarihHelper.BuAy());
    }

    public async Task<bool> StopAsync(
        int id,
        CancellationToken ct)
    {
        var gider = await _db.SabitGiderler
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (gider == null)
            return false;

        var stopMonth = MuhasebeTarihHelper.SonrakiAy();

        if (gider.BaslangicAyi > stopMonth)
            stopMonth = gider.BaslangicAyi;

        if (gider.BitisAyi == null ||
            gider.BitisAyi > stopMonth)
        {
            gider.BitisAyi = stopMonth;
            await _db.SaveChangesAsync(ct);
        }

        return true;
    }
}
