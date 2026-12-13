using System.Data;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using api_kiralama.Repositories;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class EmlakIndirimService
{
    private readonly AppDbContext _context;
    private readonly EmlakIndirimRepository _repository;
    private readonly EmlakTakvimLock _takvimLock;

    public EmlakIndirimService(AppDbContext context,
        EmlakIndirimRepository repository, EmlakTakvimLock takvimLock)
    {
        _context = context;
        _repository = repository;
        _takvimLock = takvimLock;
    }

    public Task<List<EmlakIndirim>> GetByEmlakIdAsync(int emlakId) =>
        _repository.GetByEmlakIdAsync(emlakId);

    public Task<EmlakIndirim?> GetByIdAsync(int id) =>
        _repository.GetByIdAsync(id);

    private static void Validate(EmlakIndirimRequest request)
    {
        if (request.EmlakId <= 0)
            throw new ArgumentException("Geçersiz emlak ID.");
        if (request.BaslangicTarihi >= request.BitisTarihi)
            throw new ArgumentException("İndirim tarih aralığı geçersiz.");
        if (request.IndirimYuzdesi <= 0 || request.IndirimYuzdesi >= 100)
            throw new ArgumentException("İndirim yüzdesi 0'dan büyük, 100'den küçük olmalı.");
        if (decimal.Round(request.IndirimYuzdesi, 2) != request.IndirimYuzdesi)
            throw new ArgumentException("Yüzde için en fazla iki ondalık basamak kullanın.");
    }

    public async Task<EmlakIndirim> AddAsync(EmlakIndirimRequest request)
    {
        Validate(request);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);
        await _takvimLock.LockAsync(request.EmlakId);

        if (!await _context.Emlaklar.AnyAsync(e => e.Id == request.EmlakId && !e.IsDeleted))
            throw new ArgumentException("Emlak bulunamadı.");

        if (await _repository.HasOverlapAsync(request.EmlakId,
                request.BaslangicTarihi, request.BitisTarihi))
            throw new InvalidOperationException("Bu dönemde başka bir takvim indirimi var.");

        var item = new EmlakIndirim
        {
            EmlakId = request.EmlakId,
            BaslangicTarihi = request.BaslangicTarihi,
            BitisTarihi = request.BitisTarihi,
            IndirimYuzdesi = request.IndirimYuzdesi
        };
        _context.Set<EmlakIndirim>().Add(item);
        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
        return item;
    }

    public async Task<bool> UpdateAsync(int id, EmlakIndirimRequest request)
    {
        Validate(request);
        // Emlak ID değişikliğine izin verme; lock'tan önce ID'yi öğren.
        var old = await _context.Set<EmlakIndirim>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id);
        if (old == null) return false;
        if (old.EmlakId != request.EmlakId)
            throw new ArgumentException("İndirimin emlak ID'si değiştirilemez.");

        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);
        await _takvimLock.LockAsync(old.EmlakId);
        var item = await _repository.GetByIdAsync(id);
        if (item == null) return false;
        if (item.EmlakId != old.EmlakId)
            throw new InvalidOperationException("Emlak bilgisi değişmiş.");
        if (await _repository.HasOverlapAsync(item.EmlakId,
                request.BaslangicTarihi, request.BitisTarihi, id))
            throw new InvalidOperationException("Başka indirim dönemiyle çakışıyor.");

        item.BaslangicTarihi = request.BaslangicTarihi;
        item.BitisTarihi = request.BitisTarihi;
        item.IndirimYuzdesi = request.IndirimYuzdesi;
        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var old = await _context.Set<EmlakIndirim>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id);
        if (old == null) return false;
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);
        await _takvimLock.LockAsync(old.EmlakId);
        var item = await _repository.GetByIdAsync(id);
        if (item == null) return false;
        _context.Set<EmlakIndirim>().Remove(item);
        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }
    
    public async Task<PagedResponse<AktifEmlakIndirimResponse>>
        GetActivePagedAsync(AktifEmlakIndirimRequest request)
    {
        if (request.Yil.HasValue != request.Ay.HasValue)
            throw new ArgumentException(
                "Yıl ve ay birlikte verilmelidir.");

        if (request.EmlakId is <= 0)
            throw new ArgumentException("Geçersiz emlak ID.");

        var bugun = DateOnly.FromDateTime(
            DateTime.UtcNow.AddHours(3));

        DateOnly baslangic;
        DateOnly bitis;

        if (request.Yil.HasValue)
        {
            if (request.Yil.Value is < 2000 or > 2100 ||
                request.Ay!.Value is < 1 or > 12)
            {
                throw new ArgumentException(
                    "Geçersiz yıl veya ay.");
            }

            baslangic = new DateOnly(
                request.Yil.Value,
                request.Ay.Value,
                1);

            bitis = baslangic.AddMonths(1);
        }
        else
        {
            baslangic = bugun;
            bitis = bugun.AddDays(366);
        }

        if (baslangic < bugun)
            baslangic = bugun;

        // Geçmiş ay seçilmişse boş sonuç döndür.
        if (bitis <= baslangic)
        {
            return new PagedResponse<AktifEmlakIndirimResponse>
            {
                Items = new(),
                Page = Math.Max(1, request.Page),
                PageSize = Math.Clamp(request.PageSize, 1, 100),
                TotalCount = 0
            };
        }

        return await _repository.GetActivePagedAsync(
            baslangic,
            bitis,
            bugun,
            request);
    }
}
