using api_kiralama.Data;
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
}