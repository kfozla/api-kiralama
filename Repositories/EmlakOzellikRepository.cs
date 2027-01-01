using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Repositories;

public class EmlakOzellikRepository
{
    private readonly AppDbContext _context;

    public EmlakOzellikRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<bool> GrupVar(int id) => _context.Set<OzellikGrubu>().AnyAsync(x=>x.Id==id);

    public async Task<List<EmlakOzellik>> GetAllAsync()
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<EmlakOzellik?> GetByIdAsync(int id)
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .FirstOrDefaultAsync(x => x.Id == id);
    }
    
    public async Task<EmlakOzellik?> GetByIdForLogoAsync(int id)
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .FirstOrDefaultAsync(x => x.Id == id);
    }

    public async Task SaveChangesAsync()
    {
        await _context.SaveChangesAsync();
    }

    public async Task<List<EmlakOzellik>> GetByKategoriAsync(
        int kategori)
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .Where(x => x.Kategori == kategori)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<List<EmlakOzellik>> GetByIdsAsync(
        List<int> ids)
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .Where(x => ids.Contains(x.Id))
            .ToListAsync();
    }

    public async Task<bool> ExistsAsync(
        string ozellikAdi,
        int kategori,
        int? excludeId = null)
    {
        return await _context.EmlakOzellikleri.Include(x=>x.Grup)
            .AnyAsync(x =>
                x.OzellikAdi == ozellikAdi &&
                x.Kategori == kategori &&
                (!excludeId.HasValue || x.Id != excludeId.Value));
    }

    public async Task<EmlakOzellik> AddAsync(EmlakOzellik ozellik)
    {
        ozellik.Grup = await _context.Set<OzellikGrubu>().FindAsync(ozellik.Kategori)
            ?? throw new ArgumentException("Özellik grubu bulunamadı.");
        await _context.EmlakOzellikleri.AddAsync(ozellik);
        await _context.SaveChangesAsync();

        return ozellik;
    }

    public async Task UpdateAsync(EmlakOzellik ozellik)
    {
        await _context.SaveChangesAsync();
    }

    public async Task DeleteAsync(EmlakOzellik ozellik)
    {
        _context.EmlakOzellikleri.Remove(ozellik);
        await _context.SaveChangesAsync();
    }

    public async Task<bool> IsUsedAsync(int ozellikId)
    {
        return await _context.Emlaklar.AnyAsync(e => e.EmlakOzellikleri.Any(o => o.Id == ozellikId))
            || (await _context.Set<WebKayit>().AsNoTracking().Where(x=>x.Tur=="kategori" || x.Tur=="liste")
                .ToListAsync()).Any(x=>x.Oku().Filtre.Ozellikler.Contains(ozellikId));
    }
}