using System.Data;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Repositories;
using api_kiralama.Dtos;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class RezervasyonService
{
    private readonly AppDbContext _context;
    private readonly EmlakFotografS3Service _photos;
    private readonly RezervasyonRepository _repository;
    private readonly EmlakFiyatRepository _fiyatRepository;
    private readonly EmlakTakvimLock _takvimLock;
    private readonly SmsAutomationService _smsAutomation;

    public RezervasyonService(
        AppDbContext context,
        RezervasyonRepository repository,
        EmlakFiyatRepository fiyatRepository,
        EmlakTakvimLock takvimLock, SmsAutomationService smsAutomation,
        EmlakFotografS3Service photos)
    {
        _context = context;
        _repository = repository;
        _fiyatRepository = fiyatRepository;
        _takvimLock = takvimLock;
        _smsAutomation = smsAutomation;
        _photos = photos;
    }

    public Task<List<Rezervasyon>> GetAllAsync()
        => _repository.GetAllAsync();

    public Task<Rezervasyon?> GetByIdAsync(int id)
        => _repository.GetByIdAsync(id);

    public Task<List<Rezervasyon>> GetByEmlakIdAsync(int emlakId)
        => _repository.GetByEmlakIdAsync(emlakId);
    
    
    public async Task<PagedResponse<RezervasyonListResponse>> GetPagedAsync(
        RezervasyonPagedRequest request)
    {
        if (request.GirisBaslangic.HasValue &&
            request.GirisBitis.HasValue &&
            request.GirisBaslangic.Value >
            request.GirisBitis.Value)
        {
            throw new ArgumentException(
                "Giriş başlangıç tarihi, bitiş tarihinden büyük olamaz."
            );
        }

        if (request.Durum.HasValue &&
            !Enum.IsDefined(
                typeof(RezervasyonDurumu),
                request.Durum.Value))
        {
            throw new ArgumentException(
                "Geçersiz rezervasyon durumu."
            );
        }

        var result = await _repository.GetPagedAsync(request);
        var ids = result.Items.Select(r => r.EmlakId).Distinct().ToArray();
        if (ids.Length == 0) return result;

        // One lookup for the current page. A missing cover never removes a reservation.
        var villas = await (
            from e in _context.Emlaklar.AsNoTracking()
            where ids.Contains(e.Id) && !e.IsDeleted
            join b in _context.Bolgeler on e.BolgeId equals b.Id into regions
            from region in regions.DefaultIfEmpty()
            select new
            {
                e.Id,
                Region = region == null ? null : region.Ad,
                Cover = _context.EmlakFotograflari
                    .Where(f => f.EmlakId == e.Id && f.KapakMi)
                    .OrderBy(f => f.Sira).ThenBy(f => f.Id)
                    .Select(f => f.DosyaYolu)
                    .FirstOrDefault()
            }).ToDictionaryAsync(v => v.Id);

        foreach (var row in result.Items)
        {
            if (!villas.TryGetValue(row.EmlakId, out var villa)) continue;
            row.BolgeAdi = villa.Region;
            row.KapakFotografUrl = _photos.GetThumbUrl(villa.Cover);
            row.KapakOnizlemeUrl = _photos.GetPhotoUrl(villa.Cover);
        }

        return result;
    }
    
    public async Task<RezervasyonStatsResponse> GetStatsAsync()
    {
        return await _repository.GetStatsAsync();
    }
    
    
    public async Task<RezervasyonTakvimResponse> GetTakvimAsync(
        RezervasyonTakvimRequest request)
    {
        if (request.Year < 2000 || request.Year > 2100 ||
            request.Month < 1 || request.Month > 12 ||
            request.Today == default)
        {
            throw new ArgumentException(
                "Geçersiz takvim parametreleri."
            );
        }

        return await _repository.GetTakvimAsync(
            request
        );
    }




    private static void ValidateDates(
        DateOnly giris, DateOnly cikis)
    {
        if (giris >= cikis)
            throw new ArgumentException(
                "Çıkış tarihi giriş tarihinden sonra olmalı.");

        if (giris < DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ArgumentException(
                "Geçmiş tarihe rezervasyon yapılamaz.");
    }
    private static void ValidateRequest(RezervasyonRequest request)
    {
        ValidateDates(request.GirisTarihi, request.CikisTarihi);

        if (request.KisiSayisi <= 0)
            throw new ArgumentException("Kişi sayısı geçersiz.");

        if (string.IsNullOrWhiteSpace(request.MusteriAd) ||
            string.IsNullOrWhiteSpace(request.MusteriSoyad) ||
            string.IsNullOrWhiteSpace(request.Telefon))
        {
            throw new ArgumentException(
                "Müşteri adı, soyadı ve telefon zorunludur.");
        }
    }

    public async Task<decimal> CalculatePriceAsync(
        int emlakId,
        DateOnly giris,
        DateOnly cikis)
    {
        if (giris >= cikis)
            throw new ArgumentException("Tarih aralığı geçersiz.");

        var fiyatlar = await _fiyatRepository.GetByDateRangeAsync(
            emlakId, giris, cikis);

        var indirimler = await _context.EmlakIndirimleri
            .AsNoTracking()
            .Where(i =>
                i.EmlakId == emlakId &&
                i.BaslangicTarihi < cikis &&
                i.BitisTarihi > giris)
            .ToListAsync();

        decimal toplam = 0m;

        for (var gun = giris; gun < cikis; gun = gun.AddDays(1))
        {
            var gunFiyatlari = fiyatlar
                .Where(f =>
                    f.BaslangicTarihi <= gun &&
                    f.BitisTarihi > gun)
                .ToList();

            if (gunFiyatlari.Count != 1)
                throw new InvalidOperationException(
                    $"{gun:yyyy-MM-dd} için geçerli tek bir fiyat bulunamadı.");

            decimal gecelikFiyat = gunFiyatlari[0].GecelikFiyat;

            var gunIndirimleri = indirimler
                .Where(i =>
                    i.BaslangicTarihi <= gun &&
                    i.BitisTarihi > gun)
                .ToList();

            if (gunIndirimleri.Count > 1)
                throw new InvalidOperationException(
                    $"{gun:yyyy-MM-dd} için çakışan indirimler var.");

            if (gunIndirimleri.Count == 1)
            {
                decimal yuzde = gunIndirimleri[0].IndirimYuzdesi;

                if (yuzde < 0m || yuzde > 100m)
                    throw new InvalidOperationException(
                        "Takvim indirimi yüzdesi geçersiz.");

                gecelikFiyat = Math.Round(
                    gecelikFiyat * (100m - yuzde) / 100m,
                    2,
                    MidpointRounding.AwayFromZero);
            }

            toplam += gecelikFiyat;
        }

        return toplam;
    }
    
    private async Task<bool> HasBlockConflictAsync(
        int emlakId,
        DateOnly giris,
        DateOnly cikis,
        int? excludeRezervasyonId = null)
    {
        return await _context.Set<EmlakBlokeTarih>()
            .AnyAsync(b =>
                b.EmlakId == emlakId &&
                (!excludeRezervasyonId.HasValue ||
                 b.RezervasyonId != excludeRezervasyonId.Value) &&
                b.BaslangicTarihi < cikis &&
                giris < b.BitisTarihi);
    }


    // Temizlik sadece belirlenen gece sınırının ALTINDA uygulanır.
    // Sınır 0 ise temizlik bedeli otomatik uygulanmaz.
    internal static decimal CalculateCleaningFee(Emlak emlak, int geceSayisi)
    {
        return emlak.MinimumKonaklamaTemizlik > 0 &&
               geceSayisi < emlak.MinimumKonaklamaTemizlik
            ? emlak.TemizlikUcreti
            : 0m;
    }

    
    private static int ValidateMinimumNights(
        Emlak emlak,
        DateOnly giris,
        DateOnly cikis,
        bool minimumSureIstisnasiOnaylandi = false)
    {
        int geceSayisi = cikis.DayNumber - giris.DayNumber;

        if (geceSayisi <= 0)
        {
            throw new ArgumentException(
                "Çıkış tarihi giriş tarihinden sonra olmalıdır.");
        }

        if (geceSayisi < emlak.MinimumKonaklamaSuresi &&
            !minimumSureIstisnasiOnaylandi)
        {
            throw new ArgumentException(
                $"Bu emlak için minimum konaklama süresi " +
                $"{emlak.MinimumKonaklamaSuresi} gecedir. " +
                $"Seçilen konaklama {geceSayisi} gecedir. " +
                "Oluşturmak için ek onay gereklidir.");
        }

        return geceSayisi;
    }


    
public async Task<Rezervasyon> AddAsync(
    RezervasyonRequest request)
{
    ValidateRequest(request);

    await using var transaction = await _context.Database
        .BeginTransactionAsync(IsolationLevel.Serializable);

    var sonuc = await KaydiEkleAsync(request);
    await transaction.CommitAsync();
    return sonuc;
}

// Bot çağrısında sohbet, yanıt ve rezervasyon aynı transaction içinde kaydedilir.
internal async Task<Rezervasyon> KaydiEkleAsync(
    RezervasyonRequest request, AiSatis.Secenek? onaylanan = null)
{
    if (onaylanan != null) ValidateRequest(request);
    await _takvimLock.LockAsync(request.EmlakId);

    var emlak = await _context.Emlaklar
        .FirstOrDefaultAsync(e =>
            e.Id == request.EmlakId && !e.IsDeleted);

    if (emlak == null)
        throw new ArgumentException("Emlak bulunamadı.");

    int geceSayisi = ValidateMinimumNights(
        emlak,
        request.GirisTarihi,
        request.CikisTarihi,
        request.MinimumSureIstisnasiOnaylandi);

    if (request.KisiSayisi > emlak.Kapasite)
        throw new ArgumentException(
            "Kişi sayısı emlak kapasitesini aşıyor.");

    bool conflict = await _repository.HasConflictAsync(
        request.EmlakId,
        request.GirisTarihi,
        request.CikisTarihi);

    if (conflict)
        throw new InvalidOperationException(
            "Bu tarih aralığında villa müsait değil.");

    // İndirimlerden önceki orijinal konaklama bedeli.
    decimal brutKonaklamaTutari = await CalculatePriceAsync(
        request.EmlakId,
        request.GirisTarihi,
        request.CikisTarihi);

    var isletmeAyarlari = await _context.IsletmeAyarlari
        .AsNoTracking()
        .OrderBy(x => x.Id)
        .FirstOrDefaultAsync();

    if (isletmeAyarlari == null)
        throw new InvalidOperationException(
            "İşletme ayarları bulunamadı.");

    // Bütün fiyatlandırma backend'de yapılıyor.
    var finans = CalculateFinancials(
        emlak,
        request,
        brutKonaklamaTutari,
        isletmeAyarlari.OnOdemeOrani,
        geceSayisi);

    if (onaylanan != null)
    {
        var degisti = !emlak.Yayinda || emlak.Id != onaylanan.Id ||
            emlak.EmlakAdı != onaylanan.Ad ||
            finans.NetKonaklamaTutari != onaylanan.Konaklama ||
            finans.TemizlikUcreti != onaylanan.Temizlik ||
            emlak.HasarDepozitosu != onaylanan.Depozito;

        var talepVar = await _context.Rezervasyonlar.AnyAsync(r =>
            r.EmlakId == request.EmlakId && r.Durum != RezervasyonDurumu.IptalEdildi &&
            r.GirisTarihi < request.CikisTarihi && r.CikisTarihi > request.GirisTarihi);
        if (degisti || talepVar)
            throw new InvalidOperationException("Teklif değişti veya artık uygun değil.");
    }

    var rezervasyon = new Rezervasyon
    {
        EmlakId = request.EmlakId,

        MusteriAd = request.MusteriAd.Trim(),
        MusteriSoyad = request.MusteriSoyad.Trim(),
        Telefon = request.Telefon.Trim(),
        Email = request.Email,

        GirisTarihi = request.GirisTarihi,
        CikisTarihi = request.CikisTarihi,
        KisiSayisi = request.KisiSayisi,

        HasarDepozitosu = emlak.HasarDepozitosu,

        Durum = RezervasyonDurumu.Beklemede,
        CreatedAt = DateTime.UtcNow
    };

    // İndirimleri ve nihai fiyatları rezervasyona yaz.
    ApplyFinancials(rezervasyon, request, finans);

    await _repository.AddAsync(rezervasyon);


    return rezervasyon;
}

    
   
public async Task<bool> UpdateAsync(
    int id,
    RezervasyonRequest request)
{
    ValidateRequest(request);

    var current = await _context.Rezervasyonlar
        .AsNoTracking()
        .FirstOrDefaultAsync(r => r.Id == id);

    if (current == null)
        return false;

    if (current.EmlakId != request.EmlakId)
        throw new ArgumentException(
            "Rezervasyonun emlak ID'si değiştirilemez.");

    await using var transaction = await _context.Database
        .BeginTransactionAsync(IsolationLevel.Serializable);

    await _takvimLock.LockAsync(current.EmlakId);

    var rezervasyon = await _context.Rezervasyonlar
        .FirstOrDefaultAsync(r => r.Id == id);

    if (rezervasyon == null)
        return false;

    if (rezervasyon.EmlakId != current.EmlakId)
        throw new InvalidOperationException(
            "Rezervasyonun emlak bilgisi değişmiş.");

    if (rezervasyon.Durum == RezervasyonDurumu.IptalEdildi ||
        rezervasyon.Durum == RezervasyonDurumu.Tamamlandi)
    {
        throw new InvalidOperationException(
            "İptal edilmiş veya tamamlanmış rezervasyon güncellenemez.");
    }

    var emlak = await _context.Emlaklar
        .FirstOrDefaultAsync(e =>
            e.Id == request.EmlakId && !e.IsDeleted);

    if (emlak == null)
        throw new ArgumentException("Emlak bulunamadı.");

    int geceSayisi = ValidateMinimumNights(
        emlak,
        request.GirisTarihi,
        request.CikisTarihi,
        request.MinimumSureIstisnasiOnaylandi);

    if (request.KisiSayisi > emlak.Kapasite)
        throw new ArgumentException(
            "Kişi sayısı emlak kapasitesini aşıyor.");

    bool tarihDegisti =
        rezervasyon.GirisTarihi != request.GirisTarihi ||
        rezervasyon.CikisTarihi != request.CikisTarihi;

    if (tarihDegisti)
    {
        bool blokeCakismasi = await HasBlockConflictAsync(
            request.EmlakId,
            request.GirisTarihi,
            request.CikisTarihi,
            id);

        if (blokeCakismasi)
            throw new InvalidOperationException(
                "Yeni tarihlerde bloke bulunuyor.");

        // Mevcut repository metodu blokeleri kontrol ediyor.
        // Bu çağrı aynı kontrolü tekrarlar; ayrıca bağımsız
        // rezervasyon kontrolü yapmıyor.
        bool repositoryConflict = await _repository.HasConflictAsync(
            request.EmlakId,
            request.GirisTarihi,
            request.CikisTarihi,
            id);

        if (repositoryConflict)
            throw new InvalidOperationException(
                "Yeni tarihlerde başka bir bloke bulunuyor.");
    }

    decimal brutKonaklamaTutari = await CalculatePriceAsync(
        request.EmlakId,
        request.GirisTarihi,
        request.CikisTarihi);

    var isletmeAyarlari = await _context.IsletmeAyarlari
        .AsNoTracking()
        .OrderBy(x => x.Id)
        .FirstOrDefaultAsync();

    if (isletmeAyarlari == null)
        throw new InvalidOperationException(
            "İşletme ayarları bulunamadı.");

    var finans = CalculateFinancials(
        emlak,
        request,
        brutKonaklamaTutari,
        isletmeAyarlari.OnOdemeOrani,
        geceSayisi);

    // Finansal değerleri güncelle
    ApplyFinancials(rezervasyon, request, finans);

    if (tarihDegisti &&
        rezervasyon.Durum == RezervasyonDurumu.Onaylandi)
    {
        var bloke = await _context.Set<EmlakBlokeTarih>()
            .FirstOrDefaultAsync(b =>
                b.RezervasyonId == rezervasyon.Id);

        if (bloke == null)
        {
            bloke = new EmlakBlokeTarih
            {
                EmlakId = rezervasyon.EmlakId,
                RezervasyonId = rezervasyon.Id,
                BaslangicTarihi = request.GirisTarihi,
                BitisTarihi = request.CikisTarihi,
                Aciklama = $"Rezervasyon #{rezervasyon.Id}"
            };

            await _context.Set<EmlakBlokeTarih>()
                .AddAsync(bloke);
        }
        else
        {
            bloke.BaslangicTarihi = request.GirisTarihi;
            bloke.BitisTarihi = request.CikisTarihi;
        }
    }

    rezervasyon.MusteriAd = request.MusteriAd.Trim();
    rezervasyon.MusteriSoyad = request.MusteriSoyad.Trim();
    rezervasyon.Telefon = request.Telefon.Trim();
    rezervasyon.Email = request.Email;

    rezervasyon.GirisTarihi = request.GirisTarihi;
    rezervasyon.CikisTarihi = request.CikisTarihi;
    rezervasyon.KisiSayisi = request.KisiSayisi;

    // Hasar depozitosu ve onay tarihi korunuyor.
    rezervasyon.UpdatedAt = DateTime.UtcNow;

    await _repository.UpdateAsync();
    await transaction.CommitAsync();

    return true;
}


    

public async Task<bool> ChangeStatusAsync(
    int id,
    RezervasyonDurumu durum,
    bool? smsGonderilsinMi = null)
{
    if (!Enum.IsDefined(typeof(RezervasyonDurumu), durum))
        throw new ArgumentException(
            "Geçersiz rezervasyon durumu.");

    var mevcut = await _context.Rezervasyonlar
        .AsNoTracking()
        .FirstOrDefaultAsync(r => r.Id == id);

    if (mevcut == null)
        return false;

    await using var transaction = await _context.Database
        .BeginTransactionAsync(IsolationLevel.Serializable);

    await _takvimLock.LockAsync(mevcut.EmlakId);

    var rezervasyon = await _context.Rezervasyonlar
        .FirstOrDefaultAsync(r => r.Id == id);

    if (rezervasyon == null)
        return false;

    if (rezervasyon.EmlakId != mevcut.EmlakId)
        throw new InvalidOperationException(
            "Rezervasyonun emlak bilgisi değişmiş.");

    // Aynı duruma yeniden geçiş yapılırsa SMS tekrar gönderilmez.
    if (rezervasyon.Durum == durum)
    {
        await transaction.CommitAsync();
        return true;
    }

    if (rezervasyon.Durum == RezervasyonDurumu.Tamamlandi)
        throw new InvalidOperationException(
            "Tamamlanan rezervasyonun durumu değiştirilemez.");

    if (rezervasyon.Durum == RezervasyonDurumu.IptalEdildi)
        throw new InvalidOperationException(
            "İptal edilen rezervasyon tekrar aktif hale getirilemez.");

    if (durum == RezervasyonDurumu.Beklemede)
        throw new InvalidOperationException(
            "Rezervasyon beklemede durumuna geri alınamaz.");

    if (durum == RezervasyonDurumu.Tamamlandi &&
        rezervasyon.Durum != RezervasyonDurumu.Onaylandi)
    {
        throw new InvalidOperationException(
            "Yalnızca onaylı rezervasyon tamamlanabilir.");
    }

    // SMS için eski rezervasyon durumunu saklıyoruz.
    var eskiDurum = rezervasyon.Durum;

    var mevcutBloke = await _context.Set<EmlakBlokeTarih>()
        .FirstOrDefaultAsync(b => b.RezervasyonId == id);

    // ===================================================
    // 1. REZERVASYON ONAYLANDI
    // ===================================================
    if (durum == RezervasyonDurumu.Onaylandi)
    {
        bool blokeCakismasi = await HasBlockConflictAsync(
            rezervasyon.EmlakId,
            rezervasyon.GirisTarihi,
            rezervasyon.CikisTarihi,
            id);

        if (blokeCakismasi)
            throw new InvalidOperationException(
                "Bu tarih aralığı bloke edilmiş. " +
                "Rezervasyon onaylanamaz.");

        bool rezervasyonCakismasi =
            await _repository.HasConflictAsync(
                rezervasyon.EmlakId,
                rezervasyon.GirisTarihi,
                rezervasyon.CikisTarihi,
                id);

        if (rezervasyonCakismasi)
            throw new InvalidOperationException(
                "Bu tarihlerde başka bir rezervasyon bulunuyor.");

        if (mevcutBloke == null)
        {
            var bloke = new EmlakBlokeTarih
            {
                EmlakId = rezervasyon.EmlakId,
                RezervasyonId = rezervasyon.Id,
                BaslangicTarihi = rezervasyon.GirisTarihi,
                BitisTarihi = rezervasyon.CikisTarihi,
                Aciklama = $"Rezervasyon #{rezervasyon.Id}"
            };

            await _context.Set<EmlakBlokeTarih>()
                .AddAsync(bloke);
        }
        else
        {
            mevcutBloke.BaslangicTarihi =
                rezervasyon.GirisTarihi;

            mevcutBloke.BitisTarihi =
                rezervasyon.CikisTarihi;
        }
    }

    // ===================================================
    // 2. REZERVASYON İPTAL EDİLDİ
    // ===================================================
    if (durum == RezervasyonDurumu.IptalEdildi)
    {
        if (mevcutBloke != null)
        {
            _context.Set<EmlakBlokeTarih>()
                .Remove(mevcutBloke);
        }
    }

    // ===================================================
    // 3. REZERVASYON TAMAMLANDI
    // Bloke korunuyor.
    // ===================================================

    var now = DateTime.UtcNow;

    if (durum == RezervasyonDurumu.Onaylandi &&
        rezervasyon.OnayTarihiUtc == null)
    {
        rezervasyon.OnayTarihiUtc = now;
    }

    rezervasyon.Durum = durum;
    rezervasyon.UpdatedAt = now;

    // ===================================================
    // 4. SMS BİLGİLERİNİ HAZIRLA
    // Yalnızca onay veya iptal sırasında.
    // ===================================================

    bool onayIslemi =
        durum == RezervasyonDurumu.Onaylandi &&
        eskiDurum == RezervasyonDurumu.Beklemede;

    bool iptalIslemi =
        durum == RezervasyonDurumu.IptalEdildi &&
        (eskiDurum == RezervasyonDurumu.Beklemede ||
         eskiDurum == RezervasyonDurumu.Onaylandi);

    if (onayIslemi || iptalIslemi)
    {
        var emlak = await _context.Emlaklar
            .AsNoTracking()
            .FirstOrDefaultAsync(e =>
                e.Id == rezervasyon.EmlakId);

        if (emlak == null)
            throw new InvalidOperationException(
                "Rezervasyona ait emlak bulunamadı.");

        var smsBilgisi = new SmsRezervasyonBilgisi(
            RezervasyonId: rezervasyon.Id,
            MusteriTelefon: rezervasyon.Telefon,
            MusteriAdi: (
                $"{rezervasyon.MusteriAd} " +
                $"{rezervasyon.MusteriSoyad}"
            ).Trim(),
            VillaAdi: emlak.EmlakAdı,
            Giris: rezervasyon.GirisTarihi,
            Cikis: rezervasyon.CikisTarihi
        );

        // ===============================================
        // 5. REZERVASYON ONAY SMS
        // ===============================================
        if (onayIslemi)
        {
            await _smsAutomation.QueueOnApprovalAsync(
                smsBilgisi,
                smsGonderilsinMi
            );
        }

        // ===============================================
        // 6. REZERVASYON İPTAL SMS
        // ===============================================
        if (iptalIslemi)
        {
            await _smsAutomation.QueueOnCancellationAsync(
                smsBilgisi,
                smsGonderilsinMi
            );
        }
    }

    // ===================================================
    // 7. VERİTABANI İŞLEMLERİNİ KAYDET
    // ===================================================

    await _context.SaveChangesAsync();

    await transaction.CommitAsync();

    return true;
}



    public async Task<bool> CheckAvailabilityAsync(
        int emlakId,
        DateOnly giris,
        DateOnly cikis)
    {
        // Tarih doğrulaması
        ValidateDates(giris, cikis);

        // Emlak mevcut mu, silinmiş mi ve minimum konaklamaya uyuyor mu?
        var emlak = await _context.Emlaklar
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == emlakId && !e.IsDeleted);

        if (emlak == null)
            throw new ArgumentException("Emlak bulunamadı.");

        if (cikis.DayNumber - giris.DayNumber < emlak.MinimumKonaklamaSuresi)
            return false;

        // Rezervasyon ve manuel bloke kontrolü
        bool conflict = await _repository.HasConflictAsync(
            emlakId,
            giris,
            cikis
        );

        if (conflict)
            return false;

        // Seçilen tüm geceler için fiyat kontrolü
        try
        {
            await CalculatePriceAsync(emlakId, giris, cikis);

            return true;
        }
        catch (InvalidOperationException)
        {
            // Fiyat tanımlanmamış veya çakışan fiyatlar var
            return false;
        }
    }
    
    public async Task<bool> DeleteAsync(int id)
    {
        var current = await _context.Rezervasyonlar
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id);

        if (current == null)
            return false;

        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);

        await _takvimLock.LockAsync(current.EmlakId);

        // Kilitten sonra kaydı yeniden alıyoruz.
        var rezervasyon = await _repository.GetByIdAsync(id);

        if (rezervasyon == null)
            return false;

        if (rezervasyon.EmlakId != current.EmlakId)
        {
            throw new InvalidOperationException(
                "Rezervasyonun emlak bilgisi değişmiş.");
        }

        // Yalnızca bekleyen rezervasyonlar silinebilir.
        if (rezervasyon.Durum != RezervasyonDurumu.Beklemede)
        {
            throw new InvalidOperationException(
                "Yalnızca bekleyen rezervasyonlar silinebilir. " +
                "Onaylı rezervasyonları iptal etmelisiniz.");
        }

        // Bekleyen rezervasyonun otomatik blokesi olmamalı.
        // Veri tutarsızlığı varsa silmeyi engelliyoruz.
        bool hasBlock = await _context.EmlakBlokeTarihler
            .AnyAsync(b => b.RezervasyonId == rezervasyon.Id);

        if (hasBlock)
        {
            throw new InvalidOperationException(
                "Bu rezervasyona bağlı bloke kaydı bulunuyor. " +
                "Rezervasyon silinemez.");
        }

        await _repository.DeleteAsync(rezervasyon);

        await transaction.CommitAsync();

        return true;
    }
    
    private static decimal RoundMoney(decimal value)
{
    return Math.Round(
        value,
        2,
        MidpointRounding.AwayFromZero);
}

    private sealed record RezervasyonFinansSonuc(
        decimal BrutKonaklamaTutari,
        decimal GenelIndirimTutari,
        decimal EvSahibiIndirimTutari,
        decimal AcenteIndirimTutari,
        decimal IndirimTutari,
        decimal NetKonaklamaTutari,
        decimal TemizlikUcreti,
        decimal BazKomisyonTutari,
        decimal NetKomisyonTutari,
        decimal OnOdemeTutari
    );

private static decimal CalculateDiscount(
    RezervasyonIndirimTipi tip,
    decimal deger,
    decimal hesaplamaTabani)
{
    if (!Enum.IsDefined(typeof(RezervasyonIndirimTipi), tip))
        throw new ArgumentException("Geçersiz indirim tipi.");

    if (deger < 0)
        throw new ArgumentException(
            "İndirim değeri negatif olamaz.");

    if (tip == RezervasyonIndirimTipi.Yok)
    {
        if (deger != 0)
            throw new ArgumentException(
                "İndirim tipi Yok iken indirim değeri sıfır olmalıdır.");

        return 0m;
    }

    if (tip == RezervasyonIndirimTipi.Yuzde)
    {
        if (deger > 100)
            throw new ArgumentException(
                "Yüzdelik indirim 100'den büyük olamaz.");

        return RoundMoney(hesaplamaTabani * deger / 100m);
    }

    if (deger > hesaplamaTabani)
        throw new ArgumentException(
            "Sabit indirim, indirim uygulanabilecek tutarı aşamaz.");

    return RoundMoney(deger);
}


private static RezervasyonFinansSonuc CalculateFinancials(
    Emlak emlak,
    RezervasyonRequest request,
    decimal brutKonaklamaTutari,
    decimal onOdemeOrani,
    int geceSayisi)
{
    decimal komisyonOrani = emlak.KomisyonOrani;

    if (onOdemeOrani < 0 || onOdemeOrani > 100)
        throw new InvalidOperationException(
            "İşletme ön ödeme oranı geçersiz.");

    if (komisyonOrani < 0 || komisyonOrani > 100)
        throw new InvalidOperationException(
            "Emlak komisyon oranı geçersiz.");

    decimal brut = RoundMoney(brutKonaklamaTutari);

    if (brut < 0)
        throw new InvalidOperationException(
            "Konaklama tutarı negatif olamaz.");

    // İndirim öncesi komisyon
    decimal bazKomisyon = RoundMoney(
        brut * komisyonOrani / 100m);

    // Genel indirim ve özel indirimler
    // aynı anda uygulanamaz.
    bool genelSecildi =
        request.GenelIndirimTipi !=
        RezervasyonIndirimTipi.Yok;

    bool ozelSecildi =
        request.EvSahibiIndirimTipi !=
            RezervasyonIndirimTipi.Yok ||
        request.AcenteIndirimTipi !=
            RezervasyonIndirimTipi.Yok;

    if (genelSecildi && ozelSecildi)
    {
        throw new ArgumentException(
            "Genel indirim ve ev sahibi/acente " +
            "indirimi birlikte uygulanamaz.");
    }

    // Bütün indirimlerin geçerliliğini kontrol et.
    decimal genelIndirim = CalculateDiscount(
        request.GenelIndirimTipi,
        request.GenelIndirimDegeri,
        brut);

    decimal evSahibiIndirimi = CalculateDiscount(
        request.EvSahibiIndirimTipi,
        request.EvSahibiIndirimDegeri,
        brut);

    decimal acenteIndirimi = CalculateDiscount(
        request.AcenteIndirimTipi,
        request.AcenteIndirimDegeri,
        bazKomisyon);

    decimal netKonaklama;
    decimal netKomisyon;

    if (genelSecildi)
    {
        // Örnek:
        // Brüt: 80.000 TL
        // Genel indirim: 20.000 TL
        // Net konaklama: 60.000 TL

        netKonaklama = brut - genelIndirim;

        // Komisyonu indirimli tutardan hesapla.
        // %20 komisyon = 12.000 TL
        netKomisyon = RoundMoney(
            netKonaklama * komisyonOrani / 100m);
    }
    else
    {
        // Mevcut ev sahibi / acente
        // özel indirim mantığını koruyoruz.

        decimal evSahibiPayi =
            brut - bazKomisyon;

        if (evSahibiIndirimi > evSahibiPayi)
        {
            throw new ArgumentException(
                "Ev sahibi indirimi kendi payını aşamaz.");
        }

        netKonaklama =
            brut -
            evSahibiIndirimi -
            acenteIndirimi;

        netKomisyon =
            bazKomisyon - acenteIndirimi;
    }

    decimal toplamIndirim =
        genelIndirim +
        evSahibiIndirimi +
        acenteIndirimi;

    if (netKonaklama < 0 || netKomisyon < 0)
    {
        throw new ArgumentException(
            "İndirimlerden sonra geçersiz tutar oluştu.");
    }

    // Temizlik ücreti tercihine dokunmuyoruz.
    decimal temizlikUcreti =
        request.TemizlikUcretiAlinsin
            ? CalculateCleaningFee(emlak, geceSayisi)
            : 0m;

    // Ön ödeme indirimli konaklama
    // bedeli üzerinden hesaplanır.
    decimal onOdemeTutari = RoundMoney(
        netKonaklama * onOdemeOrani / 100m);

    return new RezervasyonFinansSonuc(
        BrutKonaklamaTutari: brut,
        GenelIndirimTutari: genelIndirim,
        EvSahibiIndirimTutari: evSahibiIndirimi,
        AcenteIndirimTutari: acenteIndirimi,
        IndirimTutari: toplamIndirim,
        NetKonaklamaTutari: netKonaklama,
        TemizlikUcreti: temizlikUcreti,
        BazKomisyonTutari: bazKomisyon,
        NetKomisyonTutari: netKomisyon,
        OnOdemeTutari: onOdemeTutari
    );
}


private static void ApplyFinancials(
    Rezervasyon rezervasyon,
    RezervasyonRequest request,
    RezervasyonFinansSonuc finans)
{
    rezervasyon.BrutKonaklamaTutari =
        finans.BrutKonaklamaTutari;

    rezervasyon.EvSahibiIndirimTipi =
        request.EvSahibiIndirimTipi;

    rezervasyon.EvSahibiIndirimDegeri =
        request.EvSahibiIndirimDegeri;

    rezervasyon.EvSahibiIndirimTutari =
        finans.EvSahibiIndirimTutari;

    rezervasyon.AcenteIndirimTipi =
        request.AcenteIndirimTipi;

    rezervasyon.AcenteIndirimDegeri =
        request.AcenteIndirimDegeri;

    rezervasyon.AcenteIndirimTutari =
        finans.AcenteIndirimTutari;

    rezervasyon.IndirimTutari =
        finans.IndirimTutari;

    rezervasyon.BazKomisyonTutari =
        finans.BazKomisyonTutari;

    rezervasyon.KomisyonTutari =
        finans.NetKomisyonTutari;

    rezervasyon.TemizlikUcretiAlinsin =
        request.TemizlikUcretiAlinsin;

    rezervasyon.TemizlikUcreti =
        finans.TemizlikUcreti;

    rezervasyon.ToplamFiyat =
        finans.NetKonaklamaTutari;

    rezervasyon.OnOdemeTutari =
        finans.OnOdemeTutari;
    rezervasyon.GenelIndirimTipi =
        request.GenelIndirimTipi;

    rezervasyon.GenelIndirimDegeri =
        request.GenelIndirimDegeri;

    rezervasyon.GenelIndirimTutari =
        finans.GenelIndirimTutari;
}

}