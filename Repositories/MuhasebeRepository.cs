
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Repositories;

public class MuhasebeRepository
{
    private readonly AppDbContext _context;

    private static readonly TimeZoneInfo TurkeyTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public MuhasebeRepository(
        AppDbContext context,
        EmlakService emlakService)
    {
        _context = context;
    }

    // Türkiye yerel tarihinin başlangıcını UTC'ye çevirir.
    private static DateTime ToUtcStart(DateOnly date)
    {
        var local = date.ToDateTime(
            TimeOnly.MinValue,
            DateTimeKind.Unspecified);

        return TimeZoneInfo.ConvertTimeToUtc(
            local,
            TurkeyTimeZone);
    }

    // Bitis tarihi dahil olacak şekilde ertesi günün
    // UTC başlangıcını döndürür.
    private static DateTime ToUtcEndExclusive(DateOnly date)
    {
        return ToUtcStart(date.AddDays(1));
    }

    // Ortak muhasebe sorgusu.
    //
    // Onaylandi ve Tamamlandi rezervasyonlar dahildir.
    // Beklemede ve IptalEdildi dahil değildir.
    //
    // OnayTarihiUtc olmayan eski kayıtlar dahil edilmez.
    private IQueryable<Rezervasyon> BaseQuery()
    {
        return _context.Rezervasyonlar
            .AsNoTracking()
            .Where(r =>
                (r.Durum == RezervasyonDurumu.Onaylandi ||
                 r.Durum == RezervasyonDurumu.Tamamlandi) &&
                r.OnayTarihiUtc.HasValue);
    }

    // ----------------------------------------------------
    // 1. REZERVASYON MUHASEBESI - SAYFALI LISTE
    // ----------------------------------------------------
    public async Task<(
        List<MuhasebeRezervasyonResponse> Items,
        int TotalCount)> GetPagedAsync(
        MuhasebePagedRequest request)
    {
        var query = BaseQuery();

        if (request.EmlakId.HasValue)
        {
            query = query.Where(r =>
                r.EmlakId == request.EmlakId.Value);
        }

        // Yeni filtre isimleri öncelikli.
        // Eski frontend parametreleriyle de uyumlu.
        var baslangic =
            request.OnayTarihiBaslangic ?? request.GirisTarihi;

        var bitis =
            request.OnayTarihiBitis ?? request.CikisTarihi;

        if (baslangic.HasValue &&
            bitis.HasValue &&
            baslangic.Value > bitis.Value)
        {
            throw new ArgumentException(
                "Başlangıç tarihi bitiş tarihinden büyük olamaz.");
        }

        if (baslangic.HasValue)
        {
            var startUtc = ToUtcStart(baslangic.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc >= startUtc);
        }

        if (bitis.HasValue)
        {
            var endUtc = ToUtcEndExclusive(bitis.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc < endUtc);
        }

        var totalCount = await query.CountAsync();

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var items = await query
            .OrderByDescending(r => r.OnayTarihiUtc)
            .ThenByDescending(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new MuhasebeRezervasyonResponse
            {
                Id = r.Id,
                EmlakId = r.EmlakId,

                EmlakAdi = _context.Emlaklar
                    .Where(e => e.Id == r.EmlakId)
                    .Select(e => e.EmlakAdı)
                    .FirstOrDefault() ?? "",

                MusteriAd = r.MusteriAd,
                MusteriSoyad = r.MusteriSoyad,

                // Konaklama tarihlerini tabloda koruyoruz.
                GirisTarihi = r.GirisTarihi,
                CikisTarihi = r.CikisTarihi,

                ToplamFiyat = r.ToplamFiyat,
                TemizlikUcreti = r.TemizlikUcreti,

                OnOdemeTutari = r.OnOdemeTutari,
                KomisyonTutari = r.KomisyonTutari,

                GiristeOdenecek =
                    r.ToplamFiyat - r.OnOdemeTutari,

                EmlakSahibiHakedis =
                    r.ToplamFiyat +
                    r.TemizlikUcreti -
                    r.KomisyonTutari,

                AcenteninBorcu =
                    r.OnOdemeTutari > r.KomisyonTutari
                        ? r.OnOdemeTutari - r.KomisyonTutari
                        : 0m,

                KomisyonAlacagi =
                    r.KomisyonTutari > r.OnOdemeTutari
                        ? r.KomisyonTutari - r.OnOdemeTutari
                        : 0m
            })
            .ToListAsync();

        return (items, totalCount);
    }

    // ----------------------------------------------------
    // 2. FINANSAL GENEL BAKIS
    // ----------------------------------------------------
    public async Task<MuhasebeOzetResponse> GetOzetAsync(
        MuhasebeOzetRequest request)
    {
        var query = BaseQuery();

        if (request.BaslangicTarihi.HasValue)
        {
            var startUtc =
                ToUtcStart(request.BaslangicTarihi.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc >= startUtc);
        }

        if (request.BitisTarihi.HasValue)
        {
            var endUtc =
                ToUtcEndExclusive(request.BitisTarihi.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc < endUtc);
        }

        if (request.EmlakId.HasValue)
        {
            query = query.Where(r =>
                r.EmlakId == request.EmlakId.Value);
        }

        // Finansal hesaplamaları SQL tarafında yap.
        var ozet = await query
            .GroupBy(r => 1)
            .Select(g => new MuhasebeOzetResponse
            {
                RezervasyonSayisi = g.Count(),

                ToplamRezervasyonHacmi =
                    g.Sum(r =>
                        r.ToplamFiyat + r.TemizlikUcreti),

                ToplamOnOdeme =
                    g.Sum(r => r.OnOdemeTutari),

                ToplamKomisyon =
                    g.Sum(r => r.KomisyonTutari),

                ToplamEmlakSahibiHakedis =
                    g.Sum(r =>
                        r.ToplamFiyat +
                        r.TemizlikUcreti -
                        r.KomisyonTutari),

                ToplamGiristeOdenecek =
                    g.Sum(r =>
                        r.ToplamFiyat +
                        r.TemizlikUcreti -
                        r.OnOdemeTutari),

                ToplamAcenteBorcu =
                    g.Sum(r =>
                        r.OnOdemeTutari > r.KomisyonTutari
                            ? r.OnOdemeTutari -
                              r.KomisyonTutari
                            : 0m),

                ToplamKomisyonAlacagi =
                    g.Sum(r =>
                        r.KomisyonTutari > r.OnOdemeTutari
                            ? r.KomisyonTutari -
                              r.OnOdemeTutari
                            : 0m)
            })
            .FirstOrDefaultAsync();

        return ozet ?? new MuhasebeOzetResponse();
    }

    // ----------------------------------------------------
    // 3. AYLIK FINANSAL GRAFIK
    // ----------------------------------------------------
    public async Task<List<MuhasebeAylikGrafikResponse>>
        GetAylikGrafikAsync(MuhasebeOzetRequest request)
    {
        var query = BaseQuery();

        if (request.BaslangicTarihi.HasValue)
        {
            var startUtc =
                ToUtcStart(request.BaslangicTarihi.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc >= startUtc);
        }

        if (request.BitisTarihi.HasValue)
        {
            var endUtc =
                ToUtcEndExclusive(request.BitisTarihi.Value);

            query = query.Where(r =>
                r.OnayTarihiUtc < endUtc);
        }

        if (request.EmlakId.HasValue)
        {
            query = query.Where(r =>
                r.EmlakId == request.EmlakId.Value);
        }

        // Sadece grafik için gereken alanları getiriyoruz.
        // Türkiye saatine göre doğru ay gruplaması
        // EF sağlayıcısına bağımlı kalmadan yapılır.
        var records = await query
            .Select(r => new
            {
                OnayTarihiUtc =
                    r.OnayTarihiUtc!.Value,

                r.ToplamFiyat,
                r.TemizlikUcreti,
                r.OnOdemeTutari,
                r.KomisyonTutari
            })
            .ToListAsync();

        var result = records
            .GroupBy(r =>
            {
                var turkeyDate =
                    TimeZoneInfo.ConvertTimeFromUtc(
                        DateTime.SpecifyKind(
                            r.OnayTarihiUtc,
                            DateTimeKind.Utc),
                        TurkeyTimeZone);

                return new
                {
                    turkeyDate.Year,
                    turkeyDate.Month
                };
            })
            .Select(g => new MuhasebeAylikGrafikResponse
            {
                Yil = g.Key.Year,
                Ay = g.Key.Month,

                RezervasyonHacmi =
                    g.Sum(r =>
                        r.ToplamFiyat + r.TemizlikUcreti),

                OnOdeme =
                    g.Sum(r => r.OnOdemeTutari),

                Komisyon =
                    g.Sum(r => r.KomisyonTutari),

                EvSahibiHakedis =
                    g.Sum(r =>
                        r.ToplamFiyat +
                        r.TemizlikUcreti -
                        r.KomisyonTutari)
            })
            .OrderBy(x => x.Yil)
            .ThenBy(x => x.Ay)
            .ToList();

        return result;
    }
}
