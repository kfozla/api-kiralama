using System.Data;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class EmlakTopluFiyatService
{
    private readonly AppDbContext _context;
    private readonly EmlakTakvimLock _takvimLock;

    public EmlakTopluFiyatService(AppDbContext context, EmlakTakvimLock takvimLock)
    {
        _context = context;
        _takvimLock = takvimLock;
    }

    public record Donem(DateOnly BaslangicTarihi, DateOnly BitisTarihi, decimal GecelikFiyat);

    public record Plan(int EmlakId, string EmlakAdi, List<Donem> Eski, List<Donem> Yeni);

    private static decimal ValidatePrice(decimal price)
    {
        var roundedPrice = decimal.Round(price, 2, MidpointRounding.AwayFromZero);

        if (roundedPrice <= 0 || roundedPrice > 9999999999999999m)
            throw new ArgumentException("Yeni fiyat geçersiz.");

        return roundedPrice;
    }

    private async Task<List<Plan>> Planla(
        TopluFiyatRequest request,
        int[] ids,
        CancellationToken cancellationToken)
    {
        TopluIslemOrtak.Tarih(request.BaslangicTarihi, request.BitisTarihi);
        if (request.Mod is not ("sabit" or "yuzde" or "tutar") || Math.Abs(request.Deger) > 999999999m)
            throw new ArgumentException("Fiyat yöntemi/değeri geçersiz.");
        var villas = await TopluIslemOrtak.Villalar(_context, ids, cancellationToken);
        var rows = await _context.EmlakFiyatlari
            .AsNoTracking()
            .Where(f => ids.Contains(f.EmlakId) 
                && f.BaslangicTarihi < request.BitisTarihi 
                && f.BitisTarihi > request.BaslangicTarihi)
            .OrderBy(f => f.BaslangicTarihi)
            .ThenBy(f => f.Id)
            .ToListAsync(cancellationToken);
        var lookup = rows.ToLookup(f => f.EmlakId);
        var result = new List<Plan>();
        foreach (var villa in villas)
        {
            var oldPeriods = lookup[villa.Id]
                .Select(f => new Donem(
                    f.BaslangicTarihi,
                    f.BitisTarihi,
                    f.GecelikFiyat))
                .ToList();

            var newPeriods = new List<Donem>();
            var cursor = request.BaslangicTarihi;

            foreach (var period in oldPeriods)
            {
                var start = period.BaslangicTarihi > request.BaslangicTarihi
                    ? period.BaslangicTarihi
                    : request.BaslangicTarihi;

                var end = period.BitisTarihi < request.BitisTarihi
                    ? period.BitisTarihi
                    : request.BitisTarihi;

                if (start < cursor)
                    throw new InvalidOperationException(
                        $"{villa.Ad}: mevcut fiyat dönemleri çakışıyor.");

                if (request.Mod != "sabit" && start != cursor)
                    throw new ArgumentException(
                        $"{villa.Ad}: fiyatı olmayan günler var. Sabit fiyat kullanın.");

                // Seçilen aralıktan önce kalan fiyatı koru.
                if (period.BaslangicTarihi < start)
                {
                    newPeriods.Add(new Donem(
                        period.BaslangicTarihi, start, period.GecelikFiyat));
                }

                if (request.Mod != "sabit")
                {
                    decimal newPrice;

                    if (request.Mod == "yuzde")
                    {
                        newPrice = period.GecelikFiyat * (1 + request.Deger / 100);
                    }
                    else
                    {
                        newPrice = period.GecelikFiyat + request.Deger;
                    }

                    newPeriods.Add(new Donem(start, end, ValidatePrice(newPrice)));
                }

                // Seçilen aralıktan sonra kalan fiyatı koru.
                if (period.BitisTarihi > end)
                {
                    newPeriods.Add(new Donem(end, period.BitisTarihi, period.GecelikFiyat));
                }

                cursor = end;
            }

            if (request.Mod == "sabit")
            {
                newPeriods.Add(new Donem(
                    request.BaslangicTarihi,
                    request.BitisTarihi,
                    ValidatePrice(request.Deger)));
            }
            else if (cursor != request.BitisTarihi)
            {
                throw new ArgumentException($"{villa.Ad}: fiyatı olmayan günler var.");
            }

            result.Add(new Plan(
                villa.Id,
                villa.Ad,
                oldPeriods,
                newPeriods.OrderBy(x => x.BaslangicTarihi).ToList()));
        }

        return result;
    }

    public async Task<object> PreviewAsync(TopluFiyatRequest request, CancellationToken cancellationToken)
    {
        var plan = await Planla(request, TopluIslemOrtak.Idler(request), cancellationToken);
        return new
        {
            villalar = plan,
            onizlemeToken = TopluIslemOrtak.Token(plan)
        };
    }

    public async Task<object> ApplyAsync(TopluFiyatRequest request, CancellationToken cancellationToken)
    {
        var ids = TopluIslemOrtak.Idler(request);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await TopluIslemOrtak.Kilitle(_takvimLock, ids, cancellationToken);
        var plan = await Planla(request, ids, cancellationToken);
        TopluIslemOrtak.Kontrol(request.OnizlemeToken, plan);
        var old = await _context.EmlakFiyatlari
            .Where(f => ids.Contains(f.EmlakId) 
                && f.BaslangicTarihi < request.BitisTarihi 
                && f.BitisTarihi > request.BaslangicTarihi)
            .ToListAsync(cancellationToken);
        _context.EmlakFiyatlari.RemoveRange(old);
        await _context.SaveChangesAsync(cancellationToken);
        _context.EmlakFiyatlari.AddRange(plan.SelectMany(v => v.Yeni.Select(f => new EmlakFiyat
        {
            EmlakId = v.EmlakId,
            BaslangicTarihi = f.BaslangicTarihi,
            BitisTarihi = f.BitisTarihi,
            GecelikFiyat = f.GecelikFiyat
        })));
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new
        {
            guncellenen = ids.Length
        };
    }
}
