using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class RaporService
{
    private readonly AppDbContext _db;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static DateOnly TodayUtc => DateOnly.FromDateTime(DateTime.UtcNow);

    public RaporService(AppDbContext db) => _db = db;

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
    private static int Nights(DateOnly a, DateOnly b) => Math.Max(0, b.DayNumber - a.DayNumber);
    private static decimal Part(decimal amount, int partNights, int totalNights) => totalNights == 0 ? 0m : Money(amount * partNights / totalNights);
    private static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);
    private static IEnumerable<DateOnly> Months(DateOnly start, DateOnly endExclusive)
    {
        for (var date = MonthStart(start); date < endExclusive; date = date.AddMonths(1))
            yield return date;
    }

    public async Task<RaporDetayDto> CalculateAsync(RaporOlusturRequest request, CancellationToken ct)
    {
        if (request.BaslangicTarihi == default || request.BitisTarihi <= request.BaslangicTarihi ||
            Nights(request.BaslangicTarihi, request.BitisTarihi) > 3660)
            throw new ArgumentException("Geçerli ve en fazla 10 yıllık bir tarih aralığı girin. Bitiş tarihi hariçtir.");
        if (string.IsNullOrWhiteSpace(request.RaporAdi) || request.RaporAdi.Length > 150)
            throw new ArgumentException("Rapor adı zorunlu ve en fazla 150 karakter olmalıdır.");

        var start = request.BaslangicTarihi;
        var end = request.BitisTarihi;
        // Gerçekleşen hacim için gelecek geceleri ayrı tutuyoruz.
        var actualEnd = Min(end, TodayUtc.AddDays(1));
        var villas = await _db.Emlaklar.AsNoTracking()
            .Select(v => new { v.Id, v.EmlakAdı, v.BolgeId, v.IsDeleted })
            .ToListAsync(ct);
        var regions = await _db.Bolgeler.AsNoTracking()
            .Select(b => new { b.Id, b.Ad }).ToListAsync(ct);
        var regionNames = regions.ToDictionary(x => x.Id, x => x.Ad);
        var filteredVillas = villas.Where(v =>
                (!request.EmlakId.HasValue || v.Id == request.EmlakId) &&
                (!request.BolgeId.HasValue || v.BolgeId == request.BolgeId))
            .ToList();
        var selectedIds = filteredVillas.Select(x => x.Id).ToHashSet();
        var villaNames = villas.ToDictionary(x => x.Id, x => x.EmlakAdı);
        var villaRegion = villas.ToDictionary(x => x.Id, x => x.BolgeId);
        var filtered = request.EmlakId.HasValue || request.BolgeId.HasValue;

        // Satışlar: hem konaklaması dönemle çakışanları hem dönemde oluşturulanları
        // hem de gelecek 90 güne giriş yapanları getiriyoruz.
        var futureEnd = TodayUtc.AddDays(91);
        var rawBookings = await _db.Rezervasyonlar.AsNoTracking()
            .Where(r => selectedIds.Contains(r.EmlakId) &&
                ((r.GirisTarihi < end && r.CikisTarihi > start) ||
                 (r.CreatedAt >= start.ToDateTime(TimeOnly.MinValue) &&
                  r.CreatedAt < end.ToDateTime(TimeOnly.MinValue)) ||
                 (r.GirisTarihi >= TodayUtc && r.GirisTarihi < futureEnd)))
            .ToListAsync(ct);

        var detail = new RaporDetayDto
        {
            RaporAdi = request.RaporAdi.Trim(),
            BaslangicTarihi = start,
            BitisTarihi = end,
            OlusturulmaTarihiUtc = DateTime.UtcNow,
            EmlakId = request.EmlakId,
            BolgeId = request.BolgeId
        };
        var months = Months(start, end).ToArray();
        var monthly = months.ToDictionary(m => m, m => new RaporAylikDto { Ay = m.ToString("yyyy-MM") });
        var villaReport = filteredVillas.ToDictionary(v => v.Id, v => new RaporVillaDto
        {
            EmlakId = v.Id, EmlakAdi = v.EmlakAdı,
            BolgeAdi = regionNames.GetValueOrDefault(v.BolgeId, "Bilinmeyen")
        });
        var regionReport = filteredVillas.GroupBy(v => v.BolgeId).ToDictionary(g => g.Key,
            g => new RaporBolgeDto
            {
                BolgeId = g.Key, BolgeAdi = regionNames.GetValueOrDefault(g.Key, "Bilinmeyen"),
                VillaSayisi = g.Count()
            });

        foreach (var r in rawBookings)
        {
            var confirmed = r.Durum is RezervasyonDurumu.Onaylandi or RezervasyonDurumu.Tamamlandi;
            if (!confirmed || r.GirisTarihi >= actualEnd || r.CikisTarihi <= start) continue;

            int totalNights = Nights(r.GirisTarihi, r.CikisTarihi);
            int periodNights = Nights(Max(start, r.GirisTarihi), Min(actualEnd, r.CikisTarihi));
            if (totalNights == 0 || periodNights == 0) continue;

            // ToplamFiyat temizlik dahil. Depozito zaten dahil değil.
            var lodging = Math.Max(0m, r.ToplamFiyat - r.TemizlikUcreti);
            var proratedLodging = Part(lodging, periodNights, totalNights);
            var proratedCommission = Part(r.KomisyonTutari, periodNights, totalNights);
            var proratedDiscount = Part(r.IndirimTutari, periodNights, totalNights);
            var proratedCleaning = Part(r.TemizlikUcreti, periodNights, totalNights);
            detail.Ozet.KiralamaHacmi += proratedLodging;
            detail.Ozet.KomisyonGeliri += proratedCommission;
            detail.Ozet.ToplamIndirim += proratedDiscount;
            detail.Ozet.TemizlikUcretiToplami += proratedCleaning;
            detail.Ozet.OnayliRezervasyonSayisi++;
            detail.Ozet.SatilanGece += periodNights;

            var v = villaReport[r.EmlakId];
            v.RezervasyonSayisi++;
            v.SatilanGece += periodNights;
            v.KiralamaHacmi += proratedLodging;
            v.Komisyon += proratedCommission;
            var zone = regionReport[villaRegion[r.EmlakId]];
            zone.RezervasyonSayisi++;
            zone.SatilanGece += periodNights;
            zone.KiralamaHacmi += proratedLodging;
            zone.Komisyon += proratedCommission;

            detail.Rezervasyonlar.Add(new RaporRezervasyonDto
            {
                RezervasyonId = r.Id,
                EmlakId = r.EmlakId,
                EmlakAdi = villaNames.GetValueOrDefault(r.EmlakId, "Silinmiş villa"),
                Durum = r.Durum.ToString(),
                GirisTarihi = r.GirisTarihi,
                CikisTarihi = r.CikisTarihi,
                OlusturulmaTarihiUtc = DateOnly.FromDateTime(r.CreatedAt),
                DonemIciGece = periodNights,
                DonemIciKonaklama = proratedLodging,
                DonemIciKomisyon = proratedCommission,
                DonemIciIndirim = proratedDiscount
            });

            foreach (var m in months)
            {
                var mEnd = m.AddMonths(1);
                int nights = Nights(Max(r.GirisTarihi, Max(start, m)),
                    Min(r.CikisTarihi, Min(actualEnd, mEnd)));
                if (nights <= 0) continue;
                monthly[m].SatilanGece += nights;
                monthly[m].KiralamaHacmi += Part(lodging, nights, totalNights);
                monthly[m].Komisyon += Part(r.KomisyonTutari, nights, totalNights);
            }
        }

        // Tarih bazlı değişken giderler (sabit giderlerle ayrı tablo).
        var rawExpenses = await _db.Giderler.AsNoTracking()
            .Where(g => g.Tarih >= start && g.Tarih < end)
            .ToListAsync(ct);
        foreach (var g in rawExpenses.Where(g =>
            filtered ? g.EmlakId.HasValue && selectedIds.Contains(g.EmlakId.Value) : true))
        {
            detail.Giderler.Add(new RaporGiderDto
            {
                Tur = "Değişken", Kategori = g.Kategori, Ad = g.Ad,
                Tarih = g.Tarih, EmlakId = g.EmlakId, Tutar = g.Tutar
            });
            detail.Ozet.DegiskenGider += g.Tutar;
            monthly[MonthStart(g.Tarih)].DegiskenGider += g.Tutar;
            if (g.EmlakId.HasValue && villaReport.TryGetValue(g.EmlakId.Value, out var vr))
                vr.DogrudanGider += g.Tutar;
        }

        // Villa / bölge filtresinde genel ofis giderini villaya keyfi atamayız.
        if (!filtered)
        {
            var fixedExpenses = await _db.SabitGiderler.AsNoTracking()
                .Include(x => x.TutarGecmisi).ToListAsync(ct);
            foreach (var fixedExpense in fixedExpenses)
            foreach (var month in months)
            {
                if (month < fixedExpense.BaslangicAyi ||
                    (fixedExpense.BitisAyi.HasValue && month >= fixedExpense.BitisAyi.Value)) continue;
                var rate = fixedExpense.TutarGecmisi
                    .Where(x => x.GecerlilikAyi <= month)
                    .OrderByDescending(x => x.GecerlilikAyi)
                    .Select(x => (decimal?)x.Tutar).FirstOrDefault();
                if (rate is null) continue;
                int includedDays = Nights(Max(month, start), Min(month.AddMonths(1), end));
                decimal amount = Part(rate.Value, includedDays, Nights(month, month.AddMonths(1)));
                if (amount == 0) continue;
                detail.Giderler.Add(new RaporGiderDto
                {
                    Tur = "Sabit", Kategori = fixedExpense.Kategori, Ad = fixedExpense.Ad,
                    Tarih = Max(month, start), Tutar = amount
                });
                detail.Ozet.SabitGider += amount;
                monthly[month].SabitGider += amount;
            }
        }

        detail.AylikPerformans = monthly.OrderBy(x => x.Key).Select(x => x.Value).ToList();
        detail.Villalar = villaReport.Values.OrderByDescending(x => x.Komisyon).ThenBy(x => x.EmlakAdi).ToList();
        detail.Bolgeler = regionReport.Values.OrderByDescending(x => x.Komisyon).ToList();
        detail.Giderler = detail.Giderler.OrderByDescending(x => x.Tarih).ToList();
        detail.GiderKategorileri = detail.Giderler.GroupBy(x => x.Kategori)
            .Select(g => new RaporGiderKategoriDto { Kategori = g.Key, Tutar = g.Sum(x => x.Tutar) })
            .OrderByDescending(x => x.Tutar).ToList();
        detail.Rezervasyonlar = detail.Rezervasyonlar.OrderBy(x => x.GirisTarihi).ToList();

        var createdInPeriod = rawBookings.Where(r =>
            DateOnly.FromDateTime(r.CreatedAt) >= start &&
            DateOnly.FromDateTime(r.CreatedAt) < end).ToList();
        int cancellations = createdInPeriod.Count(r => r.Durum == RezervasyonDurumu.IptalEdildi);
        var confirmedCreated = createdInPeriod.Where(r =>
            r.Durum is RezervasyonDurumu.Onaylandi or RezervasyonDurumu.Tamamlandi).ToList();
        detail.RezervasyonAnalizi = new RaporRezervasyonAnaliziDto
        {
            DonemdeOlusturulan = createdInPeriod.Count,
            DonemdeOlusturulupOnayliVeyaTamamlanmis = confirmedCreated.Count,
            DonemdeOlusturulupIptalEdilmis = cancellations,
            IptalOrani = createdInPeriod.Count == 0 ? 0 : Money(100m * cancellations / createdInPeriod.Count),
            IptalEdilenPotansiyelHacim = createdInPeriod.Where(r => r.Durum == RezervasyonDurumu.IptalEdildi)
                .Sum(r => Math.Max(0, r.ToplamFiyat - r.TemizlikUcreti)),
            OrtalamaRezervasyonOnSuresiGun = confirmedCreated.Count == 0 ? 0 : Money(
                (decimal)confirmedCreated.Average(r => (r.GirisTarihi.DayNumber - DateOnly.FromDateTime(r.CreatedAt).DayNumber))),
            OlusturulmaAyinaGore = createdInPeriod.GroupBy(r => r.CreatedAt.ToString("yyyy-MM"))
                .ToDictionary(g => g.Key, g => g.Count())
        };

        var portfolioCount = filteredVillas.Count(v => !v.IsDeleted);
        var theoretical = portfolioCount * Nights(start, end);
        detail.Kapasite = new RaporKapasiteDto
        {
            PortfoyVillaSayisi = portfolioCount,
            TakvimGunu = Nights(start, end),
            TeorikKiralanabilirGece = theoretical,
            AcenteninSattigiGece = detail.Ozet.SatilanGece,
            AcenteSatilanGeceOrani = theoretical == 0 ? 0 : Money(100m * detail.Ozet.SatilanGece / theoretical),
            KiralanabilirGeceBasinaHacim = theoretical == 0 ? 0 : Money(detail.Ozet.KiralamaHacmi / theoretical)
        };

        var lastMonth = months.Length;
        var fixedMonthlyAverage = lastMonth == 0 ? 0 : Money(detail.Ozet.SabitGider / lastMonth);
        var effectiveRate = detail.Ozet.EfektifKomisyonOrani;
        detail.KarlilikEsigi = new RaporKarlilikEsigiDto
        {
            AylikOrtalamaSabitGider = fixedMonthlyAverage,
            EfektifKomisyonOrani = effectiveRate,
            SabitGideriKarsilamakIcinAylikKiralamaHacmi = effectiveRate <= 0
                ? 0 : Money(fixedMonthlyAverage / (effectiveRate / 100m))
        };
        foreach (int horizon in new[] { 30, 60, 90 })
        {
            var until = TodayUtc.AddDays(horizon);
            var upcoming = rawBookings.Where(r =>
                (r.Durum is RezervasyonDurumu.Onaylandi or RezervasyonDurumu.Tamamlandi) &&
                r.GirisTarihi >= TodayUtc && r.GirisTarihi < until).ToList();
            detail.Gelecek.Add(new RaporGelecekDto
            {
                Gun = horizon,
                RezervasyonSayisi = upcoming.Count,
                Gece = upcoming.Sum(r => Nights(r.GirisTarihi, r.CikisTarihi)),
                BeklenenKiralama = upcoming.Sum(r => Math.Max(0, r.ToplamFiyat - r.TemizlikUcreti)),
                BeklenenKomisyon = upcoming.Sum(r => r.KomisyonTutari)
            });
        }

        detail.HesaplamaNotlari.Add("Yalnızca Onaylandi ve Tamamlandi rezervasyonlar ve raporun üretildiği güne kadar gerçekleşmiş geceler kiralama hacmine dahil edilir.");
        detail.HesaplamaNotlari.Add("Konaklama hacmi = ToplamFiyat - TemizlikUcreti. Hasar depozitosu hariçtir.");
        detail.HesaplamaNotlari.Add("Dönemi aşan rezervasyonların gece, komisyon, indirim ve hacmi gece sayısı oranında dağıtılır.");
        detail.HesaplamaNotlari.Add("Kâr = kaydedilmiş komisyon - değişken gider - sabit gider. Vergi, diğer gelirler ve tahsilat durumu dahil değildir.");
        detail.HesaplamaNotlari.Add("İptal raporu iptalin gerçekleştiği tarihe değil, rapor döneminde oluşturulan rezervasyonların güncel durumuna göredir.");
        detail.HesaplamaNotlari.Add("Villa bazında doğrudan katkı ortak sabit giderleri içermez.");
        detail.HesaplamaNotlari.Add("Doluluk benzeri oran, güncel portföy üzerinden yalnızca acentenin sattığı geceleri kullanır; gerçek doluluk değildir.");
        detail.HesaplamaNotlari.Add("Gelecek 30/60/90 gün, rapor döneminden bağımsız olarak rapor oluşturma tarihine göre hesaplanır.");
        if (filtered) detail.HesaplamaNotlari.Add("Villa/bölge filtresinde genel ofis giderleri dağıtılmadığından sabit giderler hariç; yalnızca villa ile eşleşen değişken giderler alınır.");
        return detail;
    }

    public async Task<(int Id, RaporDetayDto Data)> CreateAsync(RaporOlusturRequest request, CancellationToken ct)
    {
        var data = await CalculateAsync(request, ct);
        var saved = new OlusturulanRapor
        {
            RaporAdi = data.RaporAdi, BaslangicTarihi = data.BaslangicTarihi,
            BitisTarihi = data.BitisTarihi, OlusturulmaTarihiUtc = data.OlusturulmaTarihiUtc,
            FiltrelerJson = JsonSerializer.Serialize(request, JsonOptions),
            RaporVerisiJson = JsonSerializer.Serialize(data, JsonOptions)
        };
        _db.Set<OlusturulanRapor>().Add(saved);
        await _db.SaveChangesAsync(ct);
        return (saved.Id, data);
    }

    public async Task<List<RaporListeItemDto>> ListAsync(CancellationToken ct) =>
        await _db.Set<OlusturulanRapor>().AsNoTracking()
            .OrderByDescending(x => x.OlusturulmaTarihiUtc)
            .Select(x => new RaporListeItemDto(x.Id, x.RaporAdi, x.BaslangicTarihi,
                x.BitisTarihi, x.OlusturulmaTarihiUtc)).ToListAsync(ct);

    public async Task<RaporDetayDto?> GetAsync(int id, CancellationToken ct)
    {
        var report = await _db.Set<OlusturulanRapor>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return report is null ? null : JsonSerializer.Deserialize<RaporDetayDto>(report.RaporVerisiJson, JsonOptions);
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct)
    {
        var report = await _db.Set<OlusturulanRapor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (report is null) return false;
        _db.Set<OlusturulanRapor>().Remove(report);
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
