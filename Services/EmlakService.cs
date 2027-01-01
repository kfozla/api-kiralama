using api_kiralama.Models;
using api_kiralama.Repositories;
using api_kiralama.Dtos;

namespace api_kiralama.Services;

public class EmlakService
{
    private readonly EmlakRepository _repository;
    private readonly HtmlContentService _htmlContentService;
    private readonly EmlakFotografS3Service _fotografS3Service;

    private readonly EmlakTanimService _tanim;
    private readonly Seo.SeoService _seo;

    private static async Task SaveAsync(Func<Task> save)
    {
        try { await save(); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        { throw new ArgumentException("Kayıt değişmiş. Sayfayı yenileyin."); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex)
            when (ex.InnerException is MySqlConnector.MySqlException { Number: 1062 })
        { throw new ArgumentException("Adres veya kayıt zaten kullanılıyor. Yenileyip tekrar deneyin."); }
    }

    public EmlakService(EmlakTanimService tanim, Seo.SeoService seo, EmlakRepository repository,HtmlContentService htmlContentService, EmlakFotografS3Service fotografS3Service)
    {
        _tanim = tanim;
        _seo = seo;
        _repository = repository;
        _htmlContentService = htmlContentService;
        _fotografS3Service = fotografS3Service;
    }

    private static EmlakResponse MapResponse(Emlak e)
    {
        return new EmlakResponse
        {
            Tercihler = e.SeoKaydi == null && e.Tercihler.Count==0 ? null : e.Tercihler,
            Seo = e.SeoKaydi,
            Id = e.Id,
            EmlakSahibiId = e.EmlakSahibiId,
            BolgeId = e.BolgeId,
            EmlakTipi = e.EmlakTipi,
            EmlakAdı = e.EmlakAdı,
            Açıklama = e.Açıklama,
            Kapasite = e.Kapasite,
            YatakOdasıSayısı = e.YatakOdasıSayısı,
            BanyoSayısı = e.BanyoSayısı,
            GenelBilgiler = e.GenelBilgiler,
            OzellikIds = e.EmlakOzellikleri.Select(o => o.Id).ToList(),
            OneCikanOzellikIds =
                e.OneCıkanOzellikler.Select(o => o.Id).ToList(),
            HavuzBilgileri = e.HavuzBilgileri,
            Latitude = e.Latitude,
            Longitude = e.Longitude,
            GirisSaati = e.GirisSaati,
            CikisSaati = e.CikisSaati,
            HasarDepozitosu = e.HasarDepozitosu,
            TemizlikUcreti = e.TemizlikUcreti,
            MinimumKonaklamaSuresi = e.MinimumKonaklamaSuresi,
            MinimumKonaklamaTemizlik = e.MinimumKonaklamaTemizlik,
            KomisyonOrani = e.KomisyonOrani,
            
            Yayinda = e.Yayinda,
            OtoparkSayisi = e.OtoparkSayisi,
            BelgeNo = string.IsNullOrWhiteSpace(e.BelgeNo)
            ? null
            : e.BelgeNo.Trim(),
            CreatedAt = e.CreatedAt,
            UpdatedAt = e.UpdatedAt
        };
    }
    public async Task<bool> UpdateYayinDurumuAsync(int id, bool yayinda)
    {
        return await _repository.UpdateYayinDurumuAsync(id, yayinda);
    }

    private async Task<List<EmlakOzellik>> ValidateAsync(
        EmlakRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EmlakAdı))
            throw new ArgumentException("Emlak adı boş olamaz.");

        if (!await _repository.SahipExistsAsync(request.EmlakSahibiId) && request.EmlakSahibiId != null)
            throw new ArgumentException("Emlak sahibi bulunamadı.");

        if (!await _repository.BolgeExistsAsync(request.BolgeId))
            throw new ArgumentException("Bölge bulunamadı.");

        var ids = request.OzellikIds.Distinct().ToList();
        var oneCikanIds = request.OneCikanOzellikIds.Distinct().ToList();

        if (!oneCikanIds.All(ids.Contains))
            throw new ArgumentException(
                "Öne çıkan özellikler genel özellikler içinde bulunmalıdır.");

        var ozellikler = await _repository.GetOzelliklerAsync(ids);

        if (ozellikler.Count != ids.Count)
            throw new ArgumentException("Bazı özellikler bulunamadı.");

        return ozellikler;
    }

    public async Task<List<EmlakResponse>> GetAllAsync()
    {
        var emlaklar = await _repository.GetAllAsync();
        return emlaklar.Select(MapResponse).ToList();
    }

    public async Task<EmlakResponse?> GetByIdAsync(int id)
    {
        var emlak = await _repository.GetByIdAsync(id);

        return emlak == null ? null : MapResponse(emlak);
    }
    
    public async Task<List<EmlakResponse>> GetByEmlakSahibiIdAsync(int emlakSahibiId)
    {
        var emlaklar = await _repository.GetByEmlakSahibiIdAsync(emlakSahibiId);

        return emlaklar.Select(MapResponse).ToList();
    }

    public async Task<EmlakResponse> AddAsync(EmlakRequest request)
    {
        var ozellikler = await ValidateAsync(request);

        var featuredIds = request.OneCikanOzellikIds.ToHashSet();
        if (request.KomisyonOrani < 0 || request.KomisyonOrani > 100)
            throw new ArgumentException("Komisyon oranı 0 ile 100 arasında olmalıdır.");
        var emlak = new Emlak
        {
            EmlakSahibiId = request.EmlakSahibiId,
            BolgeId = request.BolgeId,
            EmlakTipi = request.EmlakTipi,
            EmlakAdı = request.EmlakAdı.Trim(),
            Açıklama = _htmlContentService.Sanitize(request.Açıklama),
            Kapasite = request.Kapasite,
            YatakOdasıSayısı = request.YatakOdasıSayısı,
            BanyoSayısı = request.BanyoSayısı,
            GenelBilgiler = _htmlContentService.Sanitize(request.GenelBilgiler),
            Latitude = request.Latitude,
            Longitude = request.Longitude,

            EmlakOzellikleri = ozellikler,
            OneCıkanOzellikler = ozellikler
                .Where(o => featuredIds.Contains(o.Id))
                .ToList(),
            
            HavuzBilgileri = request.HavuzBilgileri ?? new List<Havuz>(),
            
            GirisSaati = request.GirisSaati,
            CikisSaati = request.CikisSaati,
            HasarDepozitosu = request.HasarDepozitosu,
            TemizlikUcreti = request.TemizlikUcreti,
            MinimumKonaklamaSuresi = request.MinimumKonaklamaSuresi,
            MinimumKonaklamaTemizlik = request.MinimumKonaklamaTemizlik,
            
            KomisyonOrani = request.KomisyonOrani,
            
            Yayinda = request.Yayinda,
            OtoparkSayisi = request.OtoparkSayisi,
            BelgeNo = string.IsNullOrWhiteSpace(request.BelgeNo)
                ? null
                : request.BelgeNo.Trim(),
            
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            IsDeleted = false
        };

        await _tanim.Uygula(emlak,request.Tercihler,request.KategoriKararlari);
        await _seo.Prepare(emlak, request.Seo);
        await SaveAsync(() => _repository.AddAsync(emlak));

        return MapResponse(emlak);
    }

    public async Task<bool> UpdateAsync(
        int id, EmlakRequest request)
    {
        var emlak = await _repository.GetByIdAsync(id);

        if (emlak == null)
            return false;
        if (request.KomisyonOrani < 0 || request.KomisyonOrani > 100)
            throw new ArgumentException("Komisyon oranı 0 ile 100 arasında olmalıdır.");

        var ozellikler = await ValidateAsync(request);
        var featuredIds = request.OneCikanOzellikIds.ToHashSet();

        emlak.EmlakSahibiId = request.EmlakSahibiId;
        emlak.BolgeId = request.BolgeId;
        emlak.EmlakTipi = request.EmlakTipi;
        emlak.EmlakAdı = request.EmlakAdı.Trim();
        emlak.Açıklama = _htmlContentService.Sanitize(request.Açıklama);
        emlak.Kapasite = request.Kapasite;
        emlak.YatakOdasıSayısı = request.YatakOdasıSayısı;
        emlak.BanyoSayısı = request.BanyoSayısı;
        emlak.GenelBilgiler = _htmlContentService.Sanitize(request.GenelBilgiler);
        emlak.HavuzBilgileri = request.HavuzBilgileri;
        emlak.Latitude = request.Latitude;
        emlak.Longitude = request.Longitude;
        
        emlak.KomisyonOrani = request.KomisyonOrani;
        
        emlak.GirisSaati = request.GirisSaati;
        emlak.CikisSaati = request.CikisSaati;
        emlak.HasarDepozitosu = request.HasarDepozitosu;
        emlak.TemizlikUcreti = request.TemizlikUcreti;
        emlak.MinimumKonaklamaSuresi = request.MinimumKonaklamaSuresi;
        emlak.MinimumKonaklamaTemizlik = request.MinimumKonaklamaTemizlik;
        
        
        emlak.OtoparkSayisi = request.OtoparkSayisi;
        emlak.BelgeNo = string.IsNullOrWhiteSpace(request.BelgeNo)
            ? null
            : request.BelgeNo.Trim();
        emlak.KomisyonOrani = request.KomisyonOrani;
        emlak.UpdatedAt = DateTime.UtcNow;
        

        emlak.EmlakOzellikleri.Clear();

        foreach (var ozellik in ozellikler)
            emlak.EmlakOzellikleri.Add(ozellik);

        emlak.OneCıkanOzellikler.Clear();

        foreach (var ozellik in ozellikler)
        {
            if (featuredIds.Contains(ozellik.Id))
                emlak.OneCıkanOzellikler.Add(ozellik);
        }

        await _tanim.Uygula(emlak,request.Tercihler,request.KategoriKararlari);
        await _seo.Prepare(emlak, request.Seo);
        await SaveAsync(() => _repository.UpdateAsync());

        return true;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var emlak = await _repository.GetByIdAsync(id);

        if (emlak == null)
            return false;

        await _repository.DeleteAsync(emlak);
        return true;
    }

    public async Task<List<EmlakResponse>> FilterAsync(
        int? bolgeId,
        EmlakTipi? emlakTipi,
        int? minKapasite,
        List<int>? ozellikIds)
    {
        var emlaklar = await _repository.FilterAsync(
            bolgeId, emlakTipi, minKapasite, ozellikIds);

        return emlaklar.Select(MapResponse).ToList();
    }
    
    public async Task<PagedResponse<EmlakListResponse>> GetPagedAsync(
        EmlakPagedRequest request)
    {
        var result = await _repository.GetPagedAsync(request);

        foreach (var emlak in result.Items)
        {
            emlak.KapakOnizlemeUrl = _fotografS3Service.GetPhotoUrl(emlak.KapakFotografUrl);
            emlak.KapakFotografUrl =
                _fotografS3Service.GetThumbUrl(
                    emlak.KapakFotografUrl);
        }

        return result;
    }
    
    
    public Task<List<EmlakSearchResponse>> SearchAsync(
        string query,
        int limit = 10)
    {
        return _repository.SearchAsync(query, limit);
    }
    
    
   
    public async Task<PagedResponse<EmlakListResponse>> AdvancedSearchAsync(
        AdvancedSearchRequest request)
    {
        var result = await _repository.AdvancedSearchAsync(request);

        foreach (var emlak in result.Items)
        {
            emlak.KapakOnizlemeUrl = _fotografS3Service.GetPhotoUrl(emlak.KapakFotografUrl);
            emlak.KapakFotografUrl =
                _fotografS3Service.GetThumbUrl(
                    emlak.KapakFotografUrl);
        }

        return result;
    }
    
    public async Task<PagedResponse<EmlakListResponse>>
    GetKisaKonaklamaFirsatlariAsync(
        KisaKonaklamaFirsatRequest request)
{
    if (request.Yil.HasValue != request.Ay.HasValue)
    {
        throw new ArgumentException(
            "Yıl ve ay birlikte verilmelidir.");
    }

    var bugun = DateOnly.FromDateTime(
        DateTime.UtcNow.AddHours(3));

    DateOnly giris;
    DateOnly cikis;

    if (request.Yil.HasValue)
    {
        if (request.Yil.Value is < 2000 or > 2100 ||
            request.Ay!.Value is < 1 or > 12)
        {
            throw new ArgumentException(
                "Geçersiz yıl veya ay.");
        }

        giris = new DateOnly(
            request.Yil.Value,
            request.Ay.Value,
            1);

        cikis = giris.AddMonths(1);
    }
    else
    {
        // Ay verilmezse gelecek 366 gün.
        giris = bugun;
        cikis = bugun.AddDays(366);
    }

    // Geçmiş tarihleri arama.
    if (giris < bugun)
        giris = bugun;

    int page = Math.Max(1, request.Page);
    int pageSize = Math.Clamp(request.PageSize, 1, 100);

    if (request.BolgeId is <= 0)
        throw new ArgumentException("Geçersiz bölge ID.");

    var geceSayilari = request.GeceSayilari is { Count: > 0 }
        ? request.GeceSayilari.Distinct().ToList()
        : new List<int> { 2, 3, 4 };

    if (geceSayilari.Any(x => x < 2 || x > 4))
    {
        throw new ArgumentException(
            "Yalnızca 2, 3 veya 4 gece seçilebilir.");
    }

    if (cikis <= giris)
    {
        return new PagedResponse<EmlakListResponse>
        {
            Items = new(),
            Page = page,
            PageSize = pageSize,
            TotalCount = 0
        };
    }

    // Var olan gelişmiş arama algoritmamızı kullan.
    var searchRequest = new AdvancedSearchRequest
    {
        Giris = giris,
        Cikis = cikis,

        KisaKonaklamaGeceleri = geceSayilari,

        BolgeId = request.BolgeId,
        VillaAdi = request.VillaAdi,

        Page = page,
        PageSize = pageSize
    };

    // AdvancedSearchAsync zaten Repository'yi çağırıyor
    // ve kapak fotoğrafı URL'lerini düzenliyor.
    return await AdvancedSearchAsync(searchRequest);
}



}