
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class GiderService
{
    private readonly AppDbContext _db;

    public GiderService(AppDbContext db)
    {
        _db = db;
    }

    private static GiderResponse Map(Gider g) =>
        new(
            g.Id,
            g.Ad,
            g.Tutar,
            g.Tarih,
            g.Kategori,
            g.Aciklama,
            g.EmlakId,
            g.CreatedAt
        );

    public async Task<GiderListResponse> GetListAsync(
        int? yil,
        int? ay,
        int? emlakId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var query = _db.Giderler
            .AsNoTracking()
            .AsQueryable();

        if (yil.HasValue)
        {
            var start = new DateOnly(yil.Value, 1, 1);
            var end = start.AddYears(1);

            if (ay.HasValue)
            {
                start = new DateOnly(yil.Value, ay.Value, 1);
                end = start.AddMonths(1);
            }

            query = query.Where(x =>
                x.Tarih >= start && x.Tarih < end);
        }

        if (emlakId.HasValue)
        {
            query = query.Where(x =>
                x.EmlakId == emlakId.Value);
        }

        var total = await query.CountAsync(ct);

        var list = await query
            .OrderByDescending(x => x.Tarih)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new GiderListResponse(
            list.Select(Map).ToList(),
            page,
            pageSize,
            total,
            (int)Math.Ceiling(total / (double)pageSize)
        );
    }

    public async Task<GiderResponse?> GetAsync(
        int id,
        CancellationToken ct)
    {
        var gider = await _db.Giderler
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        return gider == null ? null : Map(gider);
    }

    public async Task<GiderResponse> CreateAsync(
        GiderRequest request,
        CancellationToken ct)
    {
        if (request.EmlakId.HasValue)
        {
            var exists = await _db.Emlaklar.AnyAsync(
                x => x.Id == request.EmlakId.Value &&
                     !x.IsDeleted,
                ct);

            if (!exists)
                throw new ArgumentException(
                    "Seçilen emlak bulunamadı.");
        }

        var gider = new Gider
        {
            Ad = request.Ad.Trim(),
            Tutar = request.Tutar,
            Tarih = request.Tarih,
            Kategori = request.Kategori.Trim(),
            Aciklama = request.Aciklama?.Trim(),
            EmlakId = request.EmlakId,
            CreatedAt = DateTime.UtcNow
        };

        _db.Giderler.Add(gider);
        await _db.SaveChangesAsync(ct);

        return Map(gider);
    }

    public async Task<GiderResponse?> UpdateAsync(
        int id,
        GiderRequest request,
        CancellationToken ct)
    {
        var gider = await _db.Giderler
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (gider == null)
            return null;

        if (request.EmlakId.HasValue)
        {
            var exists = await _db.Emlaklar.AnyAsync(
                x => x.Id == request.EmlakId.Value &&
                     !x.IsDeleted,
                ct);

            if (!exists)
                throw new ArgumentException(
                    "Seçilen emlak bulunamadı.");
        }

        gider.Ad = request.Ad.Trim();
        gider.Tutar = request.Tutar;
        gider.Tarih = request.Tarih;
        gider.Kategori = request.Kategori.Trim();
        gider.Aciklama = request.Aciklama?.Trim();
        gider.EmlakId = request.EmlakId;
        gider.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return Map(gider);
    }

    public async Task<bool> DeleteAsync(
        int id,
        CancellationToken ct)
    {
        var gider = await _db.Giderler
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (gider == null)
            return false;

        _db.Giderler.Remove(gider);
        await _db.SaveChangesAsync(ct);

        return true;
    }
}
