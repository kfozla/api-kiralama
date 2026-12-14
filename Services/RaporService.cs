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
    private static readonly TimeZoneInfo IstanbulTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    private static DateTime IstanbulDayStartUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), IstanbulTimeZone);
    private static DateOnly IstanbulDate(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), IstanbulTimeZone));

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
        // Finansal satışlar onay tarihinde kaydedilir; konaklama analizleri ayrı hesaplanır.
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

        // Onay tarihine göre satışlar + konaklama, oluşturulma ve gelecek 90 gün analizleri.
        var futureEnd = TodayUtc.AddDays(91);
        var rawBookings = await _db.Rezervasyonlar.AsNoTracking()
            .Where(r => selectedIds.Contains(r.EmlakId) &&
                ((r.GirisTarihi < end && r.CikisTarihi > start) ||
                 (r.OnayTarihiUtc.HasValue &&
                  r.OnayTarihiUtc.Value >= IstanbulDayStartUtc(start) &&
                  r.OnayTarihiUtc.Value < IstanbulDayStartUtc(end)) ||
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
            if (!confirmed) continue;

            int totalNights = Nights(r.GirisTarihi, r.CikisTarihi);
            if (totalNights <= 0) continue;

            var lodging = Math.Max(0m, r.ToplamFiyat + r.TemizlikUcreti);
            var villa = villaReport[r.EmlakId];
            var zone = regionReport[villaRegion[r.EmlakId]];

            // 1) Konaklama performansı: giriş/çıkış tarihine göre ayrı tutulur.
            // Böylece doluluk ve konaklama ADR'si, onay tarihinde satılan gecelerden etkilenmez.
            int stayNights = Nights(Max(start, r.GirisTarihi), Min(end, r.CikisTarihi));
            if (stayNights > 0)
            {
                detail.Ozet.KonaklamaDonemiSatilanGece += stayNights;
                detail.Ozet.KonaklamaDonemiRezervasyonSayisi++;
                villa.KonaklamaDonemiSatilanGece += stayNights;
                // Aylık ortalama konaklama, her ay içindeki konaklama gecelerinden hesaplanır.
                // Ay sınırından geçen rezervasyon her iki ayda birer kez sayılabilir.
                foreach (var month in months)
                {
                    var nightsInMonth = Nights(Max(month, r.GirisTarihi), Min(Min(month.AddMonths(1), end), r.CikisTarihi));
                    if (nightsInMonth <= 0) continue;
                    monthly[month].KonaklamaDonemiGece += nightsInMonth;
                    monthly[month].KonaklamaDonemiRezervasyonSayisi++;
                }
                var stayLodging = Part(lodging, stayNights, totalNights);
                detail.Ozet.KonaklamaDonemiHacmi += stayLodging;
                villa.KonaklamaDonemiHacmi += stayLodging;
            }

            // 2) Satış performansı: rezervasyonun tüm geceleri ve bedelleri onay ayına yazılır.
            if (!r.OnayTarihiUtc.HasValue) continue;
            var approvalDate = IstanbulDate(r.OnayTarihiUtc.Value); // Türkiye yerel rapor günü
            if (approvalDate < start || approvalDate >= end) continue;

            detail.Ozet.KiralamaHacmi += lodging;
            detail.Ozet.KomisyonGeliri += r.KomisyonTutari;
            detail.Ozet.ToplamIndirim += r.IndirimTutari;
            detail.Ozet.TemizlikUcretiToplami += r.TemizlikUcreti;
            detail.Ozet.OnayliRezervasyonSayisi++;
            detail.Ozet.OnayliRezervasyonToplamGece += totalNights;
            detail.Ozet.SatilanGece += totalNights;
            villa.SatilanGece += totalNights;
            zone.SatilanGece += totalNights;
            monthly[MonthStart(approvalDate)].SatilanGece += totalNights;

            villa.RezervasyonSayisi++;
            villa.KiralamaHacmi += lodging;
            villa.Komisyon += r.KomisyonTutari;
            zone.RezervasyonSayisi++;
            zone.KiralamaHacmi += lodging;
            zone.Komisyon += r.KomisyonTutari;

            detail.Rezervasyonlar.Add(new RaporRezervasyonDto
            {
                RezervasyonId = r.Id,
                EmlakId = r.EmlakId,
                EmlakAdi = villaNames.GetValueOrDefault(r.EmlakId, "Silinmiş villa"),
                Durum = r.Durum.ToString(),
                GirisTarihi = r.GirisTarihi,
                CikisTarihi = r.CikisTarihi,
                OlusturulmaTarihiUtc = DateOnly.FromDateTime(r.CreatedAt),
                DonemIciGece = totalNights, // Bu satışın toplam gecesi, dönem içi konaklama gecesi değil.
                DonemIciKonaklama = lodging,
                DonemIciKomisyon = r.KomisyonTutari,
                DonemIciIndirim = r.IndirimTutari
            });

            monthly[MonthStart(approvalDate)].KiralamaHacmi += lodging;
            monthly[MonthStart(approvalDate)].Komisyon += r.KomisyonTutari;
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
                .Sum(r => Math.Max(0, r.ToplamFiyat + r.TemizlikUcreti)),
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
            AcenteninSattigiGece = detail.Ozet.KonaklamaDonemiSatilanGece,
            KonaklamaDonemiHacmi = detail.Ozet.KonaklamaDonemiHacmi,
            AcenteSatilanGeceOrani = theoretical == 0 ? 0 : Money(100m * detail.Ozet.KonaklamaDonemiSatilanGece / theoretical),
            KiralanabilirGeceBasinaHacim = theoretical == 0 ? 0 : Money(detail.Ozet.KonaklamaDonemiHacmi / theoretical)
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
                BeklenenKiralama = upcoming.Sum(r => Math.Max(0, r.ToplamFiyat + r.TemizlikUcreti)),
                BeklenenKomisyon = upcoming.Sum(r => r.KomisyonTutari)
            });
        }

        detail.HesaplamaNotlari.Add("RAPOR ARALIĞI: Başlangıç tarihi dahil, bitiş tarihi hariçtir. Örneğin 1 Mart–1 Nisan raporu sadece mart ayını kapsar; arayüzde son gün dahil gösterilir." );
        detail.HesaplamaNotlari.Add("KİRALAMA HACMİ: Durumu Onaylandi veya Tamamlandi olan rezervasyonun net konaklama bedeli, OnayTarihiUtc alanının Türkiye saatiyle denk geldiği aya tek seferde yazılır. Beklemede ve IptalEdildi dahil edilmez." );
        detail.HesaplamaNotlari.Add("NET KONAKLAMA BEDELİ: Max(0, ToplamFiyat - TemizlikUcreti). Temizlik ücreti kiralama hacminden düşülür; ayrı TemizlikUcretiToplami metriğinde gösterilir. Hasar depozitosu bu hesapta yer almaz." );
        detail.HesaplamaNotlari.Add("KOMİSYON GELİRİ: Rezervasyon.KomisyonTutari alanındaki kaydedilmiş tutar, onay tarihine bir defada yazılır. Güncel villa komisyon oranı üzerinden tekrar hesaplanmaz. Bu tutar tahsilat kaydı değildir." );
        detail.HesaplamaNotlari.Add("SATILAN GECE: Rapor döneminde onaylanan rezervasyonların CikisTarihi - GirisTarihi kadar TÜM geceleri sayılır; konaklama daha sonraki aylarda olsa da satış onay ayındadır. Aylık, villa ve bölge satılan gece alanları aynı kurala uyar." );
        detail.HesaplamaNotlari.Add("ONAYLANAN REZERVASYON ADEDİ: OnayTarihiUtc rapor dönemindeyse ve durumu halen Onaylandi/Tamamlandi ise 1 sayılır. Sonradan iptal edilmiş kayıtlar ana satış rakamlarından çıkarılır." );
        detail.HesaplamaNotlari.Add("ORTALAMA KONAKLAMA SÜRESİ: Onay tarihini KULLANMAZ. Rapor dönemiyle çakışan konaklama geceleri / o dönemde en az bir konaklama gecesi olan onaylı/tamamlanmış rezervasyon sayısı. Örneğin martta 14 konaklama gecesi ve 2 rezervasyon varsa 7 gece." );
        detail.HesaplamaNotlari.Add("AYLIK ORTALAMA KONAKLAMA: Her ay için o ayla kesişen konaklama geceleri / o ayda en az bir gecesi olan rezervasyon adedi. Ayı aşan konaklama iki ayda ayrı ayrı sayılabilir; aylık ortalamaların basit aritmetik ortalaması yıllık ortalamaya eşit olmak zorunda değildir." );
        detail.HesaplamaNotlari.Add("KONAKLAMA DÖNEMİ GECELERİ: GirisTarihi dahil, CikisTarihi hariç aralık ile rapor aralığının kesişimindeki gecelerdir. SatılanGece (onay bazlı) ile farklıdır; karıştırılmamalıdır." );
        detail.HesaplamaNotlari.Add("ADR / ORTALAMA GECELİK FİYAT: Konaklama dönemine dağıtılmış net konaklama hacmi / konaklama dönemi geceleri. Birden fazla aya uzanan rezervasyonun bedeli gece sayısına orantılı dağıtılır. ADR satış onay ayı bazlı değildir." );
        detail.HesaplamaNotlari.Add("ORTALAMA REZERVASYON BEDELİ: Onay ayında sayılan net kiralama hacmi / aynı dönemde onaylanan rezervasyon sayısıdır." );
        detail.HesaplamaNotlari.Add("AYLIK FİNANSAL PERFORMANS: Hacim ve komisyon onay ayına; değişken gider kendi Tarih ayına; sabit gider geçerli olduğu aya yazılır. Bu nedenle aylık faaliyet kârı tahsil edilen nakit anlamına gelmez." );
        detail.HesaplamaNotlari.Add("GİDERLER: Değişken giderler Gider.Tarih değerine göre, sabit giderler ise SabitGiderTutarGecmisi kayıtlarında o ay için geçerli tutara ve dönemle örtüşen gün sayısına göre hesaplanır." );
        detail.HesaplamaNotlari.Add("FAALİYET KÂRI: KomisyonGeliri - DegiskenGider - SabitGider. Vergi, diğer gelir, ev sahibine ödenecek borç ve tahsilat durumları dahil değildir. Faaliyet kâr marjı, faaliyet kârı / komisyon geliridir." );
        detail.HesaplamaNotlari.Add("EFEKTİF KOMİSYON ORANI: Toplam kayıtlı komisyon / net kiralama hacmi × 100. Rezervasyon başına oranların basit ortalaması değildir." );
        detail.HesaplamaNotlari.Add("VİLLA VE BÖLGE SIRALAMALARI: Onay dönemindeki rezervasyon sayısı, toplam satılan gece, kiralama hacmi ve komisyona göredir. Villa doğrudan katkısı = villa komisyonu - villaya bağlanmış değişken gider; ortak sabit gideri içermez." );
        detail.HesaplamaNotlari.Add("REZERVASYON OLUŞTURMA VE İPTAL ANALİZİ: Rapor döneminde CreatedAt ile açılmış rezervasyonlar sayılır; iptal oranı bunların rapor oluşturulduğundaki güncel iptal statüsüne bakar. İptalin fiilen gerçekleştiği tarih esas alınmaz." );
        detail.HesaplamaNotlari.Add("ORTALAMA REZERVASYON ÖN SÜRESİ: Rapor döneminde oluşturulan, halen onaylı/tamamlanmış rezervasyonlarda GirisTarihi - CreatedAt tarihi farkının gün ortalamasıdır." );
        detail.HesaplamaNotlari.Add("DOLULUK BENZERİ ORAN: Rapor dönemine düşen acente konaklama geceleri / güncel portföy villa sayısı × rapor gün sayısı. Başka acentelerin satışları, iCal blokeleri ve satılamayan günler bilinmediğinden gerçek doluluk değildir." );
        detail.HesaplamaNotlari.Add("KAPASİTE BAŞINA HACİM: Konaklama dönemine orantılanmış net konaklama hacmi / teorik villa-gece kapasitesidir. Onay ayı hacmiyle karıştırılmamalıdır." );
        detail.HesaplamaNotlari.Add("GELECEK 30/60/90 GÜN: Rapor tarih aralığından bağımsızdır; rapor oluşturulurken bugünden itibaren giriş yapacak halen onaylı/tamamlanmış rezervasyonların tüm gece, hacim ve komisyonunu öngörü olarak gösterir. Gelecekte kesinleşecek tahsilat garantisi değildir." );
        detail.HesaplamaNotlari.Add("KÂRLILIK EŞİĞİ: Aylık ortalama sabit gider / efektif komisyon oranı kullanılarak yaklaşık gerekli aylık kiralama hacmi hesaplanır. Değişken giderleri, vergileri ve diğer maliyetleri içermeyen kaba bir eşiktir." );
        detail.HesaplamaNotlari.Add("ZAMAN DİLİMİ VE ONAY TARİHİ: OnayTarihiUtc UTC anından Europe/Istanbul yerel takvim gününe çevrilir. OnayTarihiUtc boş olan geçmiş kayıtlar onay tarihli satışlara dahil edilmez, fakat konaklama döneminin gecelerinde yer alabilir." );
        detail.HesaplamaNotlari.Add("RAPOR SNAPSHOT: Oluşturulan rapor hesaplandığı andaki verilerle saklanır. Sonraki rezervasyon iptali, gider veya komisyon değişikliği eski raporu otomatik değiştirmez; yeni rapor gerekir." );
        if (filtered) detail.HesaplamaNotlari.Add("Villa/bölge filtresinde genel ofis ve ortak sabit giderler keyfî dağıtılmaz. Yalnızca seçilen villaya bağlanmış değişken giderler eklenir; bu durumda faaliyet kârı kurum genelindeki kârla doğrudan karşılaştırılamaz." );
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
