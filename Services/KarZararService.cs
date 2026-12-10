
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class KarZararService
{
    private readonly AppDbContext _db;

    private static readonly TimeZoneInfo TurkeyTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public KarZararService(AppDbContext db)
    {
        _db = db;
    }

    private static DateOnly GetTodayInTurkey()
    {
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow,
            TurkeyTimeZone);

        return DateOnly.FromDateTime(localNow);
    }

    private static DateTime ToUtcStart(DateOnly date)
    {
        var local = date.ToDateTime(
            TimeOnly.MinValue,
            DateTimeKind.Unspecified);

        return TimeZoneInfo.ConvertTimeToUtc(
            local,
            TurkeyTimeZone);
    }

    private static decimal? Margin(
        decimal profit,
        decimal income)
    {
        if (income == 0m)
            return null;

        return Math.Round(
            profit / income * 100m,
            2,
            MidpointRounding.AwayFromZero);
    }

    private static KarZararAylikResponse BuildMonth(
        int yil,
        int ay,
        decimal commission,
        decimal oneTime,
        decimal fixedExpense)
    {
        var totalExpense = oneTime + fixedExpense;
        var profit = commission - totalExpense;

        return new KarZararAylikResponse(
            yil,
            ay,
            commission,
            oneTime,
            fixedExpense,
            totalExpense,
            profit,
            Margin(profit, commission)
        );
    }

    // GET /api/muhasebe/kar-zarar?yil=2026&ay=12
    public async Task<KarZararAylikResponse> GetMonthlyAsync(
        int yil,
        int ay,
        CancellationToken ct)
    {
        if (ay < 1 || ay > 12)
            throw new ArgumentException("Geçersiz ay.");

        var annual = await GetYearlyAsync(yil, ct);

        return annual.Aylar.First(x => x.Ay == ay);
    }

    // GET /api/muhasebe/kar-zarar/yillik?yil=2026
    public async Task<KarZararYillikResponse> GetYearlyAsync(
        int yil,
        CancellationToken ct)
    {
        if (yil < 1 || yil > 9998)
            throw new ArgumentException("Geçersiz yıl.");

        var today = GetTodayInTurkey();

        var start = new DateOnly(yil, 1, 1);
        var end = start.AddYears(1);

        var startUtc = ToUtcStart(start);
        var endUtc = ToUtcStart(end);

        // --------------------------------------------------
        // 1. REZERVASYON KOMISYON GELIRLERI
        // --------------------------------------------------
        //
        // Komisyon, rezervasyonun onaylandigi ay kazanilir.
        //
        // Ornek:
        // Ocakta onaylanan Nisan rezervasyonu:
        // Ocak gelirine yazilir.
        //
        // GirisTarihi bu hesaplamada KULLANILMAZ.
        //
        // Tamamlanan rezervasyonlar da dahildir.
        //
        // Iptal edilen rezervasyonlar mevcut toplamdan
        // cikarilir. Iade/düzeltme hareketleri ayrica
        // modellenmedigi icin bu bir sinirlamadir.

        var reservations = await _db.Rezervasyonlar
            .AsNoTracking()
            .Where(x =>
                (x.Durum == RezervasyonDurumu.Onaylandi ||
                 x.Durum == RezervasyonDurumu.Tamamlandi) &&
                x.OnayTarihiUtc.HasValue &&
                x.OnayTarihiUtc.Value >= startUtc &&
                x.OnayTarihiUtc.Value < endUtc)
            .Select(x => new
            {
                x.OnayTarihiUtc,
                x.KomisyonTutari
            })
            .ToListAsync(ct);

        var commissionByMonth = reservations
            .GroupBy(x =>
                TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(
                        x.OnayTarihiUtc!.Value,
                        DateTimeKind.Utc),
                    TurkeyTimeZone).Month)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(
                    x => x.KomisyonTutari));

        // --------------------------------------------------
        // 2. TEK SEFERLIK GIDERLER
        // --------------------------------------------------
        //
        // Gider hangi tarihte kayitliysa o ayin
        // giderine dahil edilir.

        var expenses = await _db.Giderler
            .AsNoTracking()
            .Where(x =>
                x.Tarih >= start &&
                x.Tarih < end)
            .Select(x => new
            {
                x.Tarih,
                x.Tutar
            })
            .ToListAsync(ct);

        var expenseByMonth = expenses
            .GroupBy(x => x.Tarih.Month)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(x => x.Tutar));

        // --------------------------------------------------
        // 3. SABIT GIDERLER VE TUTAR TARIHCESI
        // --------------------------------------------------
        //
        // Sabit giderler kendi aylarinda hesaplanir.
        //
        // Eski aylarin tutarlari sonradan yapilan
        // kira/maas zamlarindan etkilenmez.

        var fixedExpenses = await _db.SabitGiderler
            .AsNoTracking()
            .Include(x => x.TutarGecmisi)
            .Where(x =>
                x.BaslangicAyi < end &&
                (x.BitisAyi == null ||
                 x.BitisAyi > start))
            .ToListAsync(ct);

        // --------------------------------------------------
        // 4. AYLIK KAR-ZARAR HESAPLAMASI
        // --------------------------------------------------

        var months = new List<KarZararAylikResponse>();

        var currentMonthStart = new DateOnly(
            today.Year,
            today.Month,
            1);

        for (int monthNumber = 1;
             monthNumber <= 12;
             monthNumber++)
        {
            var currentMonth = new DateOnly(
                yil,
                monthNumber,
                1);

            // Gelecekteki aylari gerceklesen
            // gelir/gider olarak gostermiyoruz.
            //
            // Bu kontrol konaklama tarihine bakmaz.
            // Sadece muhasebe donemine bakar.

            if (currentMonth > currentMonthStart)
            {
                months.Add(BuildMonth(
                    yil,
                    monthNumber,
                    0m,
                    0m,
                    0m));

                continue;
            }

            // 4.1. Komisyon geliri

            commissionByMonth.TryGetValue(
                monthNumber,
                out var commission);

            // 4.2. Tek seferlik gider

            expenseByMonth.TryGetValue(
                monthNumber,
                out var oneTimeExpense);

            // 4.3. Sabit gider

            decimal fixedExpenseTotal = 0m;

            foreach (var item in fixedExpenses)
            {
                // Henuz baslamamis gider
                if (item.BaslangicAyi > currentMonth)
                    continue;

                // Bitmis gider
                // BitisAyi exclusive tutuluyor.
                if (item.BitisAyi.HasValue &&
                    item.BitisAyi.Value <= currentMonth)
                {
                    continue;
                }

                // O ay icin gecerli son tutari bul.
                var effectiveAmount = item.TutarGecmisi
                    .Where(x =>
                        x.GecerlilikAyi <= currentMonth)
                    .OrderByDescending(x =>
                        x.GecerlilikAyi)
                    .Select(x => (decimal?)x.Tutar)
                    .FirstOrDefault();

                fixedExpenseTotal += effectiveAmount ?? 0m;
            }

            // 4.4. Aylik sonucu olustur

            months.Add(BuildMonth(
                yil,
                monthNumber,
                commission,
                oneTimeExpense,
                fixedExpenseTotal));
        }

        // --------------------------------------------------
        // 5. YILLIK TOPLAMLAR
        // --------------------------------------------------
        //
        // Yillik toplam, aylik raporlarin toplami.
        //
        // Gelecek aylar 0 olarak eklendigi icin
        // henuz gelmemis aylar gider yaratmaz.

        var incomeTotal = months.Sum(
            x => x.ToplamKomisyon);

        var oneTimeTotal = months.Sum(
            x => x.TekSeferlikGider);

        var fixedTotal = months.Sum(
            x => x.SabitGider);

        var expenseTotal = oneTimeTotal + fixedTotal;

        var profitTotal = incomeTotal - expenseTotal;

        return new KarZararYillikResponse(
            yil,
            incomeTotal,
            oneTimeTotal,
            fixedTotal,
            expenseTotal,
            profitTotal,
            Margin(profitTotal, incomeTotal),
            months
        );
    }
}
