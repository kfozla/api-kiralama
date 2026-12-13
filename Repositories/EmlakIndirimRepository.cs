using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Repositories;

public class EmlakIndirimRepository
{
    private readonly AppDbContext _context;
    public EmlakIndirimRepository(AppDbContext context) => _context = context;

    public Task<List<EmlakIndirim>> GetByEmlakIdAsync(int emlakId) =>
        _context.Set<EmlakIndirim>().AsNoTracking()
            .Where(x => x.EmlakId == emlakId)
            .OrderBy(x => x.BaslangicTarihi).ToListAsync();

    public Task<List<EmlakIndirim>> GetByDateRangeAsync(
        int emlakId, DateOnly baslangic, DateOnly bitis) =>
        _context.Set<EmlakIndirim>().AsNoTracking()
            .Where(x => x.EmlakId == emlakId &&
                        x.BaslangicTarihi < bitis && x.BitisTarihi > baslangic)
            .ToListAsync();

    public Task<EmlakIndirim?> GetByIdAsync(int id) =>
        _context.Set<EmlakIndirim>().FirstOrDefaultAsync(x => x.Id == id);

    public Task<bool> HasOverlapAsync(int emlakId, DateOnly baslangic,
        DateOnly bitis, int? excludeId = null) =>
        _context.Set<EmlakIndirim>().AnyAsync(x =>
            x.EmlakId == emlakId &&
            (!excludeId.HasValue || x.Id != excludeId.Value) &&
            x.BaslangicTarihi < bitis && x.BitisTarihi > baslangic);
  
    public async Task<PagedResponse<AktifEmlakIndirimResponse>>
    GetActivePagedAsync(
        DateOnly baslangic,
        DateOnly bitis,
        DateOnly bugun,
        AktifEmlakIndirimRequest request)
{
    int page = Math.Max(1, request.Page);
    int pageSize = Math.Clamp(request.PageSize, 1, 100);

    var query =
        from i in _context.Set<EmlakIndirim>().AsNoTracking()
        join e in _context.Emlaklar.AsNoTracking()
            on i.EmlakId equals e.Id
        where !e.IsDeleted
              && i.BitisTarihi > bugun
              && i.BaslangicTarihi < bitis
              && i.BitisTarihi > baslangic
        select new { Indirim = i, Emlak = e };

    if (request.EmlakId.HasValue)
    {
        query = query.Where(x =>
            x.Emlak.Id == request.EmlakId.Value);
    }

    int totalCount = await query.CountAsync();

    var rows = await query
        .OrderBy(x => x.Indirim.BaslangicTarihi)
        .ThenBy(x => x.Indirim.Id)
        .Skip((page - 1) * pageSize)
        .Take(pageSize)
        .Select(x => new
        {
            x.Indirim.Id,
            x.Indirim.EmlakId,
            EmlakAdi = x.Emlak.EmlakAdı,
            x.Emlak.BolgeId,
            x.Indirim.BaslangicTarihi,
            x.Indirim.BitisTarihi,
            x.Indirim.IndirimYuzdesi
        })
        .ToListAsync();

    var items = rows.Select(x => new AktifEmlakIndirimResponse
    {
        Id = x.Id,
        EmlakId = x.EmlakId,
        EmlakAdi = x.EmlakAdi,
        BolgeId = x.BolgeId,

        BaslangicTarihi = x.BaslangicTarihi,
        BitisTarihi = x.BitisTarihi,
        IndirimYuzdesi = x.IndirimYuzdesi,

        KalanGun = Math.Max(
            0,
            x.BitisTarihi.DayNumber -
            Math.Max(
                bugun.DayNumber,
                x.BaslangicTarihi.DayNumber)),

        SuAnAktif =
            x.BaslangicTarihi <= bugun &&
            x.BitisTarihi > bugun
    }).ToList();

    return new PagedResponse<AktifEmlakIndirimResponse>
    {
        Items = items,
        Page = page,
        PageSize = pageSize,
        TotalCount = totalCount
    };
}
}