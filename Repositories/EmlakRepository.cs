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
    
    

public async Task<PagedResponse<EmlakListResponse>> AdvancedSearchAsync(
    AdvancedSearchRequest request)
{
    var query = ActiveEmlaklar().AsNoTracking();

    // 1. Emlak tipi
    if (request.EmlakTipi.HasValue)
    {
        query = query.Where(e =>
            e.EmlakTipi == request.EmlakTipi.Value);
    }

    // 2. Bölge ve alt bölgeler
    if (request.BolgeId.HasValue)
    {
        var bolgeIds = await _bolgeRepository
            .GetTumAltBolgeIdsAsync(request.BolgeId.Value);

        query = query.Where(e =>
            bolgeIds.Contains(e.BolgeId));
    }

    // 3. Kapasite
    if (request.MinKapasite.HasValue)
    {
        query = query.Where(e =>
            e.Kapasite >= request.MinKapasite.Value);
    }

    // 4. Yatak odası
    if (request.MinYatakOdasi.HasValue)
    {
        query = query.Where(e =>
            e.YatakOdasıSayısı >= request.MinYatakOdasi.Value);
    }

    // 5. Banyo
    if (request.MinBanyo.HasValue)
    {
        query = query.Where(e =>
            e.BanyoSayısı >= request.MinBanyo.Value);
    }

    // 6. Özellikler - AND
    if (request.OzellikIds != null)
    {
        foreach (var id in request.OzellikIds.Distinct())
        {
            var featureId = id;

            query = query.Where(e =>
                e.EmlakOzellikleri.Any(o =>
                    o.Id == featureId));
        }
    }
    // 7. Kısa süreli konaklama / Boşluk Avcısı
    if (request.KisaKonaklamaGeceleri?.Count > 0)
    {
        return await SearchShortStayGapsAsync(
            query,
            request);
    }

    // 7. Tarih ve müsaitlik
    if (request.Giris.HasValue &&
        request.Cikis.HasValue)
    {
        var giris = request.Giris.Value;
        var cikis = request.Cikis.Value;

        if (cikis <= giris)
        {
            throw new ArgumentException(
                "Çıkış tarihi giriş tarihinden sonra olmalı.");
        }

        var geceSayisi =
            cikis.DayNumber - giris.DayNumber;

        query = query.Where(e =>
            e.MinimumKonaklamaSuresi <= geceSayisi);

        query = query.Where(e =>
            !_context.Rezervasyonlar.Any(r =>
                r.EmlakId == e.Id &&
                r.Durum != RezervasyonDurumu.IptalEdildi &&
                r.GirisTarihi < cikis &&
                r.CikisTarihi > giris));

        query = query.Where(e =>
            !_context.EmlakBlokeTarihler.Any(b =>
                b.EmlakId == e.Id &&
                b.BaslangicTarihi < cikis &&
                b.BitisTarihi > giris));
    }

    // 8. Pagination
    var page = Math.Max(1, request.Page);
    var pageSize = Math.Clamp(request.PageSize, 1, 100);

    int totalCount;
    List<Emlak> emlaklar;

    if (request.HavuzKorunakTipi.HasValue)
    {
        // HavuzBilgileri mevcut yapıda C# tarafında
        // filtrelendiği için aynı davranışı koruyoruz.
        var korunakTipi = request.HavuzKorunakTipi.Value;

        var filtered = (await query
                .OrderBy(e => e.Id)
                .ToListAsync())
            .Where(e =>
                e.HavuzBilgileri != null &&
                e.HavuzBilgileri.Any(h =>
                    h.HavuzKorunakTipi == korunakTipi))
            .ToList();

        totalCount = filtered.Count;

        emlaklar = filtered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();
    }
    else
    {
        // Normal durumda gerçek SQL pagination
        totalCount = await query.CountAsync();

        emlaklar = await query
            .OrderBy(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
    }

    // 9. Yalnızca sayfadaki emlakların fotoğrafları
    var emlakIds = emlaklar.Select(e => e.Id).ToList();

    var fotograflar = await _context.EmlakFotograflari
        .AsNoTracking()
        .Where(f =>
            emlakIds.Contains(f.EmlakId) &&
            f.KapakMi)
        .Select(f => new
        {
            f.EmlakId,
            f.DosyaYolu
        })
        .ToListAsync();

    var kapakMap = fotograflar
        .GroupBy(f => f.EmlakId)
        .ToDictionary(
            g => g.Key,
            g => g.First().DosyaYolu
        );

    // 10. DTO dönüşümü
    var items = emlaklar.Select(e =>
    {
        kapakMap.TryGetValue(
            e.Id,
            out var kapakFotograf
        );

        return new EmlakListResponse
        {
            Id = e.Id,
            EmlakAdı = e.EmlakAdı,
            BolgeId = e.BolgeId,
            EmlakTipi = (int)e.EmlakTipi,
            Kapasite = e.Kapasite,
            YatakOdasıSayısı = e.YatakOdasıSayısı,
            BanyoSayısı = e.BanyoSayısı,
            KapakFotografUrl = kapakFotograf

            // Normal GetPagedAsync DTO mapping'inde
            // başka alanlar varsa onları da buraya ekle.
        };
    }).ToList();

    return new PagedResponse<EmlakListResponse>
    {
        Items = items,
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

    var requestedNights = request.KisaKonaklamaGeceleri!
        .Distinct()
        .ToHashSet();

    // Diger gelismis arama filtrelerinden gecen emlaklar.
    // Kisa sureli aramada minimum gece siniri uygulanmaz.
    var candidates = await query
        .OrderBy(e => e.Id)
        .ToListAsync();

    // Mevcut havuz korunak tipi filtresini koruyoruz.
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

    var emlakIds = candidates
        .Select(e => e.Id)
        .ToList();

    if (emlakIds.Count == 0)
    {
        return new PagedResponse<EmlakListResponse>
        {
            Items = new List<EmlakListResponse>(),
            TotalCount = 0,
            Page = Math.Max(1, request.Page),
            PageSize = Math.Clamp(request.PageSize, 1, 100)
        };
    }

    // Onayli, tamamlanmis ve bekleyen rezervasyonlar
    // tarihi dolu kabul edilir. Iptaller haric.
    //
    // Sinir tarihlerindeki rezervasyonlari da aliyoruz.
    // Boylece boslugun iki tarafinda rezervasyon var mi
    // anlayabiliyoruz.
    var reservations = await _context.Rezervasyonlar
        .AsNoTracking()
        .Where(r =>
            emlakIds.Contains(r.EmlakId) &&
            r.Durum != RezervasyonDurumu.IptalEdildi &&
            r.CikisTarihi >= giris &&
            r.GirisTarihi <= cikis)
        .Select(r => new
        {
            r.EmlakId,
            r.GirisTarihi,
            r.CikisTarihi
        })
        .ToListAsync();

    // Manuel blokeler ve rezervasyondan tureyen
    // blokeler burada guvenlik amaciyla kontrol edilir.
    var blocks = await _context.EmlakBlokeTarihler
        .AsNoTracking()
        .Where(b =>
            emlakIds.Contains(b.EmlakId) &&
            b.BaslangicTarihi < cikis &&
            b.BitisTarihi > giris)
        .Select(b => new
        {
            b.EmlakId,
            b.BaslangicTarihi,
            b.BitisTarihi
        })
        .ToListAsync();

    var reservationsByEmlak = reservations
        .GroupBy(r => r.EmlakId)
        .ToDictionary(g => g.Key, g => g.ToList());

    var blocksByEmlak = blocks
        .GroupBy(b => b.EmlakId)
        .ToDictionary(g => g.Key, g => g.ToList());

    // Bir villa birden fazla bosluk icerebilir.
    var matches = new List<(
        Emlak Emlak,
        List<KisaKonaklamaBoslukResponse> Bosluklar)>();

    foreach (var emlak in candidates)
    {
        if (!reservationsByEmlak.TryGetValue(
                emlak.Id, out var villaReservations))
        {
            continue;
        }

        // Iki rezervasyon olmadan aradaki bosluk olusmaz.
        if (villaReservations.Count < 2)
            continue;

        var sorted = villaReservations
            .OrderBy(r => r.GirisTarihi)
            .ThenBy(r => r.CikisTarihi)
            .ToList();

        // Cakisan veya bitisik rezervasyonlari
        // tek dolu araliga birlestiriyoruz.
        var occupied = new List<(
            DateOnly Start,
            DateOnly End)>();

        foreach (var r in sorted)
        {
            if (r.CikisTarihi <= r.GirisTarihi)
                continue;

            if (occupied.Count == 0)
            {
                occupied.Add((
                    r.GirisTarihi,
                    r.CikisTarihi));

                continue;
            }

            var lastIndex = occupied.Count - 1;
            var last = occupied[lastIndex];

            if (r.GirisTarihi <= last.End)
            {
                if (r.CikisTarihi > last.End)
                {
                    occupied[lastIndex] = (
                        last.Start,
                        r.CikisTarihi);
                }
            }
            else
            {
                occupied.Add((
                    r.GirisTarihi,
                    r.CikisTarihi));
            }
        }

        if (occupied.Count < 2)
            continue;

        var gaps = new List<KisaKonaklamaBoslukResponse>();

        for (var i = 0; i < occupied.Count - 1; i++)
        {
            var gapStart = occupied[i].End;
            var gapEnd = occupied[i + 1].Start;

            // Iki rezervasyon arasindaki tam bosluk,
            // arama araliginin tamamen icinde olmali.
            if (gapStart < giris || gapEnd > cikis)
                continue;

            var nights =
                gapEnd.DayNumber - gapStart.DayNumber;

            if (nights <= 0 ||
                !requestedNights.Contains(nights))
                continue;

            // Boslukta herhangi bir bloke varsa
            // sonucu firsat olarak gostermiyoruz.
            var hasBlock = blocksByEmlak.TryGetValue(
                emlak.Id, out var villaBlocks) &&
                villaBlocks.Any(b =>
                    b.BaslangicTarihi < gapEnd &&
                    b.BitisTarihi > gapStart);

            if (hasBlock)
                continue;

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

    // Villa bazli pagination.
    // Her villa yalnizca bir kez listelenir.
    var page = Math.Max(1, request.Page);
    var pageSize = Math.Clamp(request.PageSize, 1, 100);
    var totalCount = matches.Count;

    var paged = matches
        .OrderBy(x => x.Bosluklar.Min(b => b.Giris))
        .ThenBy(x => x.Emlak.Id)
        .Skip((page - 1) * pageSize)
        .Take(pageSize)
        .ToList();

    var pageIds = paged
        .Select(x => x.Emlak.Id)
        .ToList();

    // Yalnizca sayfadaki kapak fotograflari.
    var photos = await _context.EmlakFotograflari
        .AsNoTracking()
        .Where(f =>
            pageIds.Contains(f.EmlakId) &&
            f.KapakMi)
        .Select(f => new
        {
            f.EmlakId,
            f.DosyaYolu
        })
        .ToListAsync();

    var coverMap = photos
        .GroupBy(f => f.EmlakId)
        .ToDictionary(
            g => g.Key,
            g => g.First().DosyaYolu);

    var items = paged.Select(x =>
    {
        var e = x.Emlak;

        coverMap.TryGetValue(
            e.Id,
            out var cover);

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

            Bosluklar = x.Bosluklar
                .OrderBy(b => b.Giris)
                .ToList()
        };
    }).ToList();

    return new PagedResponse<EmlakListResponse>
    {
        Items = items,
        TotalCount = totalCount,
        Page = page,
        PageSize = pageSize
    };
}





}