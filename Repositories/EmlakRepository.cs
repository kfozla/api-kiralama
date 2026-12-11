using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Repositories;

public class EmlakRepository
{
    private readonly AppDbContext _context;
    
    private readonly BolgeRepository _bolgeRepository;

    public EmlakRepository(AppDbContext context, BolgeRepository bolgeRepository)
    {
        _context = context;
        _bolgeRepository = bolgeRepository;
    }

    private IQueryable<Emlak> ActiveEmlaklar()
    {
        return _context.Emlaklar
            .Where(e => !e.IsDeleted);
    }

    public async Task<List<Emlak>> GetAllAsync()
    {
        return await ActiveEmlaklar()
            .Include(e => e.EmlakOzellikleri)
            .Include(e => e.OneCıkanOzellikler)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<Emlak?> GetByIdAsync(int id)
    {
        return await ActiveEmlaklar()
            .Include(e => e.EmlakOzellikleri)
            .Include(e => e.OneCıkanOzellikler)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id);
    }
    public async Task<List<Emlak>> GetByEmlakSahibiIdAsync(int emlakSahibiId)
    {
        return await _context.Emlaklar
            .Where(e => e.EmlakSahibiId == emlakSahibiId && !e.IsDeleted)
            .Include(e => e.EmlakOzellikleri)
            .Include(e => e.OneCıkanOzellikler)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<bool> SahipExistsAsync(int? id)
    {
        return await _context.EmlakSahipleri
            .AnyAsync(s => s.Id == id);
    }

    public async Task<bool> BolgeExistsAsync(int id)
    {
        return await _context.Bolgeler
            .AnyAsync(b => b.Id == id);
    }

    public async Task<List<EmlakOzellik>> GetOzelliklerAsync(
        List<int> ids)
    {
        return await _context.EmlakOzellikleri
            .Where(o => ids.Contains(o.Id))
            .ToListAsync();
    }

    public async Task<Emlak> AddAsync(Emlak emlak)
    {
        await _context.Emlaklar.AddAsync(emlak);
        await _context.SaveChangesAsync();

        return emlak;
    }

    public async Task UpdateAsync()
    {
        await _context.SaveChangesAsync();
    }

    public async Task DeleteAsync(Emlak emlak)
    {
        emlak.IsDeleted = true;
        emlak.DeletedAt = DateTime.UtcNow;
        emlak.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
    }

    public async Task<List<Emlak>> FilterAsync(
        int? bolgeId,
        EmlakTipi? emlakTipi,
        int? minKapasite,
        List<int>? ozellikIds)
    {
        var query = ActiveEmlaklar();

        if (bolgeId.HasValue)
        {
            query = query.Where(e => e.BolgeId == bolgeId.Value);
        }

        if (emlakTipi.HasValue)
        {
            query = query.Where(e => e.EmlakTipi == emlakTipi.Value);
        }

        if (minKapasite.HasValue)
        {
            query = query.Where(
                e => e.Kapasite >= minKapasite.Value);
        }

        if (ozellikIds != null)
        {
            foreach (int id in ozellikIds.Distinct())
            {
                int featureId = id;

                query = query.Where(e =>
                    e.EmlakOzellikleri.Any(o => o.Id == featureId));
            }
        }

        return await query
            .Include(e => e.EmlakOzellikleri)
            .Include(e => e.OneCıkanOzellikler)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync();
    }
    
    
    public async Task<PagedResponse<EmlakListResponse>> GetPagedAsync(
        EmlakPagedRequest request)
    {
        int page = Math.Max(1, request.Page);
        int pageSize = Math.Clamp(request.PageSize, 1, 100);

        IQueryable<Emlak> query = _context.Emlaklar
            .AsNoTracking()
            .Where(e => !e.IsDeleted);

        // Emlak adına göre arama
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim();

            query = query.Where(e =>
                EF.Functions.Like(e.EmlakAdı, $"%{search}%"));
        }

        // Bölge filtresi
        if (request.BolgeIds?.Count > 0)
        {
            var bolgeIds = request.BolgeIds
                .Distinct()
                .ToList();

            query = query.Where(e =>
                bolgeIds.Contains(e.BolgeId));
        }

        // Emlak tipi filtresi
        if (request.EmlakTipi.HasValue)
        {
            query = query.Where(e =>
                (int)e.EmlakTipi == request.EmlakTipi.Value);
        }

        // Minimum kapasite
        if (request.MinKapasite.HasValue)
        {
            query = query.Where(e =>
                e.Kapasite >= request.MinKapasite.Value);
        }

        // Özellik filtresi
        if (request.OzellikIds?.Count > 0)
        {
            var ozellikIds = request.OzellikIds
                .Distinct()
                .ToList();

            foreach (var ozellikId in ozellikIds)
            {
                query = query.Where(e =>
                    e.EmlakOzellikleri.Any(o => o.Id == ozellikId));
            }
        }

        // Pagination öncesi toplam eşleşen kayıt sayısı
        
        int totalCount = await query.CountAsync();

// 1. Yalnızca mevcut sayfanın emlaklarını getir
        var emlaklar = await query
            .OrderByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

// 2. Bu sayfadaki emlak ID'lerini al
        var emlakIds = emlaklar
            .Select(e => e.Id)
            .ToList();

// 3. Bu emlakların kapak fotoğrafı yollarını getir
        var kapaklar = await _context.EmlakFotograflari
            .AsNoTracking()
            .Where(f =>
                emlakIds.Contains(f.EmlakId) &&
                f.KapakMi)
            .ToListAsync();

// 4. EmlakId -> Kapak fotoğrafı yolu
        var kapakMap = new Dictionary<int, string>();

        foreach (var fotograf in kapaklar)
        {
            kapakMap[fotograf.EmlakId] = fotograf.DosyaYolu;
        }

// 5. Liste DTO'suna dönüştür
        var items = new List<EmlakListResponse>();

        foreach (var emlak in emlaklar)
        {
            kapakMap.TryGetValue(
                emlak.Id,
                out var kapakUrl
            );

            items.Add(new EmlakListResponse
            {
                Id = emlak.Id,
                EmlakAdı = emlak.EmlakAdı,
                BolgeId = emlak.BolgeId,
                EmlakTipi = (int)emlak.EmlakTipi,
                Kapasite = emlak.Kapasite,
                YatakOdasıSayısı = emlak.YatakOdasıSayısı,
                BanyoSayısı = emlak.BanyoSayısı,
                KapakFotografUrl = kapakUrl,
                Yayinda = emlak.Yayinda,
                OtoparkSayisi = emlak.OtoparkSayisi,
                BelgeNo = emlak.BelgeNo,
            });
        }

// 6. Pagination response
        return new PagedResponse<EmlakListResponse>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };

    }
    
    public async Task<List<EmlakSearchResponse>> SearchAsync(
        string query,
        int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(query) ||
            query.Trim().Length < 2)
        {
            return new();
        }

        query = query.Trim();
        limit = Math.Clamp(limit, 1, 20);

        return await _context.Emlaklar
            .AsNoTracking()
            .Where(e =>
                !e.IsDeleted &&
                EF.Functions.Like(
                    e.EmlakAdı,
                    $"%{query}%"
                )
            )
            .OrderBy(e => e.EmlakAdı)
            .ThenBy(e => e.Id)
            .Take(limit)
            .Select(e => new EmlakSearchResponse
            {
                Id = e.Id,
                EmlakAdi = e.EmlakAdı
            })
            .ToListAsync();
    }
    public async Task<bool> UpdateYayinDurumuAsync(int id, bool yayinda)
    {
        var emlak = await _context.Emlaklar
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);

        if (emlak == null)
            return false;

        emlak.Yayinda = yayinda;

        await _context.SaveChangesAsync();

        return true;
    }
    
    

    // Tarih aralıklarının tamamında fiyat bulunmalı.
    // Aralıklar [başlangıç, bitiş) olarak kabul edilir.
    private static bool HasFullPriceCoverage(
        DateOnly giris,
        DateOnly cikis,
        IEnumerable<(DateOnly Start, DateOnly End)> ranges)
    {
        if (cikis <= giris) return false;

        var coveredUntil = giris;
        foreach (var range in ranges
                     .Where(p => p.End > p.Start)
                     .OrderBy(p => p.Start)
                     .ThenBy(p => p.End))
        {
            if (range.End <= coveredUntil) continue;
            if (range.Start > coveredUntil) return false;
            if (range.End > coveredUntil) coveredUntil = range.End;
            if (coveredUntil >= cikis) return true;
        }
        return false;
    }

    // Geçerli fiyat aralıklarını, tek sorguyla emlak başına toplar.
    // NOT: EmlakFiyat modelindeki gerçek property adlarını doğrula.
    private async Task<Dictionary<int, List<(DateOnly Start, DateOnly End)>>> 
        LoadPricesAsync(List<int> emlakIds, DateOnly from, DateOnly to)
    {
        if (emlakIds.Count == 0) return new();

        var rows = await _context.EmlakFiyatlari
            .AsNoTracking()
            .Where(f => emlakIds.Contains(f.EmlakId) &&
                        f.BaslangicTarihi < to &&
                        f.BitisTarihi > from)
            .Select(f => new
            {
                f.EmlakId,
                Start = f.BaslangicTarihi,
                End = f.BitisTarihi
            })
            .ToListAsync();

        return rows.GroupBy(x => x.EmlakId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => (x.Start, x.End)).ToList());
    }

    private async Task<List<EmlakListResponse>> ToAdvancedListResponsesAsync(
        List<(Emlak Emlak, List<KisaKonaklamaBoslukResponse> Bosluklar)> rows)
    {
        var ids = rows.Select(x => x.Emlak.Id).ToList();
        var photos = await _context.EmlakFotograflari
            .AsNoTracking()
            .Where(f => ids.Contains(f.EmlakId) && f.KapakMi)
            .Select(f => new { f.EmlakId, f.DosyaYolu })
            .ToListAsync();

        var coverMap = photos.GroupBy(f => f.EmlakId)
            .ToDictionary(g => g.Key, g => g.First().DosyaYolu);

        return rows.Select(row =>
        {
            var e = row.Emlak;
            coverMap.TryGetValue(e.Id, out var cover);
            return new EmlakListResponse
            {
                Id = e.Id,
                EmlakAdı = e.EmlakAdı,
                BolgeId = e.BolgeId,
                EmlakTipi = (int)e.EmlakTipi,
                Kapasite = e.Kapasite,
                YatakOdasıSayısı = e.YatakOdasıSayısı,
                BanyoSayısı = e.BanyoSayısı,
                KapakFotografUrl = cover,
                Yayinda = e.Yayinda,
                OtoparkSayisi = e.OtoparkSayisi,
                BelgeNo = e.BelgeNo,
                Bosluklar = row.Bosluklar
            };
        }).ToList();
    }

    public async Task<PagedResponse<EmlakListResponse>> AdvancedSearchAsync(
        AdvancedSearchRequest request)
    {
        var query = ActiveEmlaklar().AsNoTracking();

        if (request.EmlakTipi.HasValue)
            query = query.Where(e => e.EmlakTipi == request.EmlakTipi.Value);

        if (request.BolgeId.HasValue)
        {
            var ids = await _bolgeRepository.GetTumAltBolgeIdsAsync(request.BolgeId.Value);
            query = query.Where(e => ids.Contains(e.BolgeId));
        }

        if (request.MinKapasite.HasValue)
            query = query.Where(e => e.Kapasite >= request.MinKapasite.Value);

        if (request.MinYatakOdasi.HasValue)
            query = query.Where(e => e.YatakOdasıSayısı >= request.MinYatakOdasi.Value);

        if (request.MinBanyo.HasValue)
            query = query.Where(e => e.BanyoSayısı >= request.MinBanyo.Value);

        if (request.OzellikIds is { Count: > 0 })
        {
            foreach (var id in request.OzellikIds.Distinct())
            {
                var featureId = id;
                query = query.Where(e => e.EmlakOzellikleri.Any(o => o.Id == featureId));
            }
        }

        var isGapSearch = request.KisaKonaklamaGeceleri is { Count: > 0 };
        if (isGapSearch)
        {
            if (!request.Giris.HasValue || !request.Cikis.HasValue ||
                request.Cikis <= request.Giris)
                throw new ArgumentException("Boşluk araması için geçerli giriş/çıkış tarihi zorunlu.");

            if (request.KisaKonaklamaGeceleri!.Any(n => n is < 2 or > 4))
                throw new ArgumentException("Boşluk araması yalnızca 2, 3 veya 4 geceyi destekler.");

            if (request.Cikis.Value.DayNumber - request.Giris.Value.DayNumber > 366)
                throw new ArgumentException("Boşluk araması en fazla 366 gün olabilir.");

            return await SearchShortStayGapsAsync(query, request);
        }

        // Normal gelişmiş arama: müsaitlik + minimum konaklama + tam fiyat kapsamı.
        if (request.Giris.HasValue != request.Cikis.HasValue)
            throw new ArgumentException("Giriş ve çıkış tarihleri birlikte girilmelidir.");

        if (request.Giris.HasValue && request.Cikis.HasValue)
        {
            var giris = request.Giris.Value;
            var cikis = request.Cikis.Value;
            if (cikis <= giris)
                throw new ArgumentException("Çıkış tarihi giriş tarihinden sonra olmalıdır.");

            var nights = cikis.DayNumber - giris.DayNumber;
            query = query.Where(e => e.MinimumKonaklamaSuresi <= nights);

            query = query.Where(e => !_context.Rezervasyonlar.Any(r =>
                r.EmlakId == e.Id &&
                r.Durum != RezervasyonDurumu.IptalEdildi &&
                r.GirisTarihi < cikis && r.CikisTarihi > giris));

            query = query.Where(e => !_context.EmlakBlokeTarihler.Any(b =>
                b.EmlakId == e.Id &&
                b.BaslangicTarihi < cikis && b.BitisTarihi > giris));

            // Fiyat filtresi pagination'dan önce yapılmalı.
            var candidateIds = await query.Select(e => e.Id).ToListAsync();
            var priceMap = await LoadPricesAsync(candidateIds, giris, cikis);
            var validIds = priceMap
                .Where(p => HasFullPriceCoverage(giris, cikis, p.Value))
                .Select(p => p.Key).ToList();

            query = query.Where(e => validIds.Contains(e.Id));
        }

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        int totalCount;
        List<Emlak> emlaklar;

        if (request.HavuzKorunakTipi.HasValue)
        {
            var korunakTipi = request.HavuzKorunakTipi.Value;
            var filtered = (await query.OrderBy(e => e.Id).ToListAsync())
                .Where(e => e.HavuzBilgileri != null &&
                            e.HavuzBilgileri.Any(h => h.HavuzKorunakTipi == korunakTipi))
                .ToList();
            totalCount = filtered.Count;
            emlaklar = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }
        else
        {
            totalCount = await query.CountAsync();
            emlaklar = await query.OrderBy(e => e.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize).ToListAsync();
        }

        var rows = emlaklar
            .Select(e => (Emlak: e, Bosluklar: new List<KisaKonaklamaBoslukResponse>()))
            .ToList();

        return new PagedResponse<EmlakListResponse>
        {
            Items = await ToAdvancedListResponsesAsync(rows),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    
private async Task<PagedResponse<EmlakListResponse>>
    SearchShortStayGapsAsync(
        IQueryable<Emlak> query,
        AdvancedSearchRequest request)
{
    var giris = request.Giris!.Value;
    var cikis = request.Cikis!.Value;

    if (cikis <= giris)
        throw new ArgumentException(
            "Çıkış tarihi giriş tarihinden sonra olmalıdır.");

    var requestedNights = request.KisaKonaklamaGeceleri!
        .Distinct()
        .ToHashSet();

    var page = Math.Max(1, request.Page);
    var pageSize = Math.Clamp(request.PageSize, 1, 100);

    // ÖNEMLİ:
    // EmlakBlokeTarih.BitisTarihi son kapalı günü
    // ifade ediyorsa true olmalı.
    //
    // Örnek:
    // 10-14 Mayıs bloke => 15 Mayıs çıkış/boş.
    //
    // Eğer veritabanında bitiş zaten çıkış günü
    // olarak tutuluyorsa false yap.
    const bool blokeBitisTarihiDahil = true;

    // 1. Diğer filtrelerden geçen emlaklar
    var candidates = await query
        .OrderBy(e => e.Id)
        .ToListAsync();

    if (request.HavuzKorunakTipi.HasValue)
    {
        var korunakTipi = request.HavuzKorunakTipi.Value;

        candidates = candidates
            .Where(e =>
                e.HavuzBilgileri != null &&
                e.HavuzBilgileri.Any(h =>
                    h.HavuzKorunakTipi == korunakTipi))
            .ToList();
    }

    var ids = candidates
        .Select(e => e.Id)
        .ToList();

    if (ids.Count == 0)
    {
        return new PagedResponse<EmlakListResponse>
        {
            Items = new(),
            TotalCount = 0,
            Page = page,
            PageSize = pageSize
        };
    }

    // 2. Fiyat dönemleri
    var priceMap = await LoadPricesAsync(
        ids,
        giris,
        cikis);

    // 3. Rezervasyonlar
    //
    // Sınırdaki rezervasyonlar dahil.
    // Örn: 15'te çıkan ve 17'de başlayan
    // rezervasyonları da almalıyız.
    var reservations = await _context.Rezervasyonlar
        .AsNoTracking()
        .Where(r =>
            ids.Contains(r.EmlakId) &&
            r.Durum != RezervasyonDurumu.IptalEdildi &&
            r.CikisTarihi >= giris &&
            r.GirisTarihi <= cikis)
        .Select(r => new
        {
            r.EmlakId,
            Start = r.GirisTarihi,
            End = r.CikisTarihi
        })
        .ToListAsync();

    // 4. Manuel + otomatik takvim blokeleri
    //
    // Bitiş dahil tutuluyorsa, arama başlangıcından
    // bir gün önce biten blokeyi de almalıyız.
    //
    // Örn: 14'ünde biten bloke, 15'te boşalır.
    var blokeSorguBaslangici =
        blokeBitisTarihiDahil &&
        giris > DateOnly.MinValue
            ? giris.AddDays(-1)
            : giris;

    var blocks = await _context.EmlakBlokeTarihler
        .AsNoTracking()
        .Where(b =>
            ids.Contains(b.EmlakId) &&
            b.BitisTarihi >= blokeSorguBaslangici &&
            b.BaslangicTarihi <= cikis)
        .Select(b => new
        {
            b.EmlakId,
            Start = b.BaslangicTarihi,
            End = b.BitisTarihi
        })
        .ToListAsync();

    // 5. Tüm dolu tarihleri ortak sözlükte topla
    var occupiedByEmlak =
        new Dictionary<int,
            List<(DateOnly Start, DateOnly End)>>();

    void AddOccupied(
        int emlakId,
        DateOnly start,
        DateOnly end)
    {
        if (end <= start)
            return;

        if (!occupiedByEmlak.TryGetValue(
                emlakId,
                out var ranges))
        {
            ranges = new List<(
                DateOnly Start,
                DateOnly End)>();

            occupiedByEmlak[emlakId] = ranges;
        }

        ranges.Add((start, end));
    }

    // Rezervasyonlarda çıkış günü zaten hariç.
    foreach (var r in reservations)
    {
        AddOccupied(
            r.EmlakId,
            r.Start,
            r.End);
    }

    // Bloke bitişlerini tek bir [başlangıç, bitiş)
    // standardına dönüştür.
    foreach (var b in blocks)
    {
        var normalizedEnd = b.End;

        if (blokeBitisTarihiDahil)
        {
            if (normalizedEnd == DateOnly.MaxValue)
                continue;

            normalizedEnd = normalizedEnd.AddDays(1);
        }

        AddOccupied(
            b.EmlakId,
            b.Start,
            normalizedEnd);
    }

    // 6. Boşluk hesapla
    var matches = new List<(
        Emlak Emlak,
        List<KisaKonaklamaBoslukResponse> Bosluklar)>();

    foreach (var emlak in candidates)
    {
        if (!occupiedByEmlak.TryGetValue(
                emlak.Id,
                out var rawRanges))
        {
            continue;
        }

        // Fiyatı olmayan emlakları çıkar
        if (!priceMap.TryGetValue(
                emlak.Id,
                out var priceRanges))
        {
            continue;
        }

        // Çakışan ve bitişik dolulukları birleştir
        var merged = new List<(
            DateOnly Start,
            DateOnly End)>();

        foreach (var range in rawRanges
                     .OrderBy(x => x.Start)
                     .ThenBy(x => x.End))
        {
            if (merged.Count == 0)
            {
                merged.Add(range);
                continue;
            }

            var lastIndex = merged.Count - 1;
            var last = merged[lastIndex];

            if (range.Start <= last.End)
            {
                merged[lastIndex] = (
                    last.Start,
                    range.End > last.End
                        ? range.End
                        : last.End);
            }
            else
            {
                merged.Add(range);
            }
        }

        if (merged.Count < 2)
            continue;

        var gaps =
            new List<KisaKonaklamaBoslukResponse>();

        // Her iki dolu aralık arasındaki boşluğu bul
        for (var i = 0; i < merged.Count - 1; i++)
        {
            var gapStart = merged[i].End;
            var gapEnd = merged[i + 1].Start;

            var nights =
                gapEnd.DayNumber - gapStart.DayNumber;

            // Pozitif ve seçilen gece sayısına eşit olmalı
            if (nights <= 0 ||
                !requestedNights.Contains(nights))
            {
                continue;
            }

            // Boşluğun tamamı arama dönemi içinde olmalı
            if (gapStart < giris || gapEnd > cikis)
            {
                continue;
            }

            // Boşluğun tüm gecelerinde fiyat bulunmalı
            if (!HasFullPriceCoverage(
                    gapStart,
                    gapEnd,
                    priceRanges))
            {
                continue;
            }

            gaps.Add(new KisaKonaklamaBoslukResponse
            {
                Giris = gapStart,
                Cikis = gapEnd,
                GeceSayisi = nights,

                NormalMinimumGece =
                    emlak.MinimumKonaklamaSuresi,

                MinimumSureAltinda =
                    nights < emlak.MinimumKonaklamaSuresi
            });
        }

        if (gaps.Count > 0)
        {
            matches.Add((emlak, gaps));
        }
    }

    // 7. Pagination
    var totalCount = matches.Count;

    var rows = matches
        .OrderBy(x => x.Bosluklar.Min(b => b.Giris))
        .ThenBy(x => x.Emlak.Id)
        .Skip((page - 1) * pageSize)
        .Take(pageSize)
        .ToList();

    // 8. Mevcut DTO + kapak fotoğrafı dönüşümü
    return new PagedResponse<EmlakListResponse>
    {
        Items = await ToAdvancedListResponsesAsync(rows),
        TotalCount = totalCount,
        Page = page,
        PageSize = pageSize
    };
}

}
