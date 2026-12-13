using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace api_kiralama.Services;

public class EmlakIcalService
{
    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpFactory;
    private readonly EmlakTakvimLock _takvimLock;
    private readonly IConfiguration _configuration;

    public EmlakIcalService(
        AppDbContext db,
        IHttpClientFactory httpFactory,
        EmlakTakvimLock takvimLock,
        IConfiguration configuration)
    {
        _db = db;
        _httpFactory = httpFactory;
        _takvimLock = takvimLock;
        _configuration = configuration;
    }

    private void ValidateUrl(string url)
    {
        if (!Uri.TryCreate(
                url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException(
                "Geçerli bir iCal URL giriniz.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException(
                "Yalnızca standart HTTPS URL kabul edilir.");
        }

        var allowedHosts = _configuration
            .GetSection("Ical:AllowedHosts")
            .Get<string[]>() ?? Array.Empty<string>();

        if (!allowedHosts.Any(host =>
                string.Equals(
                    host,
                    uri.Host,
                    StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                "Bu iCal sağlayıcısına izin verilmemiş.");
        }
    }

    private static EmlakIcalBaglantiResponse ToResponse(
        EmlakIcalBaglanti x)
    {
        return new EmlakIcalBaglantiResponse
        {
            Id = x.Id,
            EmlakId = x.EmlakId,
            Ad = x.Ad,
            Aktif = x.Aktif,
            SonDenemeUtc = x.SonDenemeUtc,
            SonBasariliSenkronizasyonUtc =
                x.SonBasariliSenkronizasyonUtc,
            SonHata = x.SonHata
        };
    }

    public async Task<EmlakIcalBaglantiResponse> AddAsync(
        EmlakIcalBaglantiRequest request,
        CancellationToken ct = default)
    {
        var url = request.IcalUrl.Trim();
        var ad = request.Ad.Trim();

        ValidateUrl(url);

        var emlakExists = await _db.Emlaklar
            .AnyAsync(x =>
                x.Id == request.EmlakId &&
                !x.IsDeleted, ct);

        if (!emlakExists)
            throw new ArgumentException(
                "Emlak bulunamadı.");

        var duplicate = await _db.EmlakIcalBaglantilar
            .AnyAsync(x =>
                x.EmlakId == request.EmlakId &&
                x.IcalUrl == url, ct);

        if (duplicate)
            throw new InvalidOperationException(
                "Bu bağlantı zaten ekli.");

        var baglanti = new EmlakIcalBaglanti
        {
            EmlakId = request.EmlakId,
            Ad = ad,
            IcalUrl = url,
            Aktif = true
        };

        _db.EmlakIcalBaglantilar.Add(baglanti);
        await _db.SaveChangesAsync(ct);

        return ToResponse(baglanti);
    }

    public async Task<List<EmlakIcalBaglantiResponse>>
        GetByEmlakIdAsync(
            int emlakId,
            CancellationToken ct = default)
    {
        var list = await _db.EmlakIcalBaglantilar
            .AsNoTracking()
            .Where(x => x.EmlakId == emlakId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        return list.Select(ToResponse).ToList();
    }

    private async Task<List<IcalKayit>> DownloadAsync(
        string url,
        CancellationToken ct)
    {
        ValidateUrl(url);

        var client = _httpFactory.CreateClient("ical");

        using var response = await client.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            ct);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException(
                $"iCal HTTP durumu: {(int)response.StatusCode}");
        }

        const int maxBytes = 2_000_000;

        if (response.Content.Headers.ContentLength
            is long length && length > maxBytes)
        {
            throw new InvalidOperationException(
                "iCal dosyası 2 MB sınırını aşıyor.");
        }

        await using var stream =
            await response.Content.ReadAsStreamAsync(ct);

        using var memory = new MemoryStream();

        var buffer = new byte[8192];
        int read;

        while ((read = await stream.ReadAsync(
                   buffer.AsMemory(), ct)) > 0)
        {
            if (memory.Length + read > maxBytes)
            {
                throw new InvalidOperationException(
                    "iCal dosyası çok büyük.");
            }

            memory.Write(buffer, 0, read);
        }

        var text = Encoding.UTF8.GetString(
            memory.ToArray());

        return IcalParser.Parse(text);
    }

    private static string HashMissing(
        IEnumerable<string> missingUids)
    {
        var ordered = missingUids
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        // Belirsiz string birleştirmelerinden kaçın.
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(
            memory, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var uid in ordered)
                writer.Write(uid);
        }

        var hash = SHA256.HashData(memory.ToArray());

        return Convert.ToHexString(hash);
    }

    public async Task<IcalSyncResult> SyncAsync(
        int baglantiId,
        CancellationToken ct = default)
    {
        var baglanti = await _db.EmlakIcalBaglantilar
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == baglantiId && x.Aktif,
                ct);

        if (baglanti == null)
            throw new ArgumentException(
                "Aktif iCal bağlantısı bulunamadı.");

        // Ağ çağrısını transaction dışında yapıyoruz.
        var downloadStartedAt = DateTime.UtcNow;

        List<IcalKayit> gelen;

        try
        {
            gelen = await DownloadAsync(
                baglanti.IcalUrl, ct);
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException)
        {
            await SaveFailureAsync(
                baglantiId, ex.Message);

            throw;
        }

        try
        {
            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, ct);

            await _takvimLock.LockAsync(
                baglanti.EmlakId, ct);

            // Kilitten sonra bağlantıyı yeniden oku.
            var current = await _db.EmlakIcalBaglantilar
                .FirstOrDefaultAsync(x =>
                    x.Id == baglantiId && x.Aktif, ct);

            if (current == null)
                throw new InvalidOperationException(
                    "iCal bağlantısı kapatılmış veya silinmiş.");

            // Aynı bağlantı eşzamanlı iki kez indirilmişse
            // eski indirme yeni sonucu ezmesin.
            if (current.SonBasariliSenkronizasyonUtc
                is DateTime lastSuccess &&
                lastSuccess > downloadStartedAt)
            {
                await transaction.CommitAsync(ct);

                return new IcalSyncResult
                {
                    Atlandi = true
                };
            }

            var existing = await _db.EmlakIcalEtkinlikler
                .Where(x =>
                    x.IcalBaglantiId == baglantiId)
                .ToListAsync(ct);

            var existingIds = existing
                .Select(x => x.Id)
                .ToList();

            var blokeler = await _db.EmlakBlokeTarihler
                .Where(x =>
                    x.IcalEtkinlikId.HasValue &&
                    existingIds.Contains(
                        x.IcalEtkinlikId.Value))
                .ToListAsync(ct);

            var blokeByEvent = blokeler.ToDictionary(
                x => x.IcalEtkinlikId!.Value);

            var existingByUid = existing.ToDictionary(
                x => x.ExternalUid,
                StringComparer.Ordinal);

            var gelenByUid = gelen.ToDictionary(
                x => x.Uid,
                StringComparer.Ordinal);

            var result = new IcalSyncResult();

            // 1. Yeni ve değişen etkinlikler.
            foreach (var item in gelen)
            {
                if (existingByUid.TryGetValue(
                        item.Uid, out var eventRow))
                {
                    if (!blokeByEvent.TryGetValue(
                            eventRow.Id, out var bloke))
                    {
                        throw new InvalidOperationException(
                            "iCal etkinliğine ait bloke bulunamadı.");
                    }

                    if (eventRow.BaslangicTarihi ==
                            item.Baslangic &&
                        eventRow.BitisTarihi == item.Bitis)
                    {
                        continue;
                    }

                    eventRow.BaslangicTarihi =
                        item.Baslangic;

                    eventRow.BitisTarihi =
                        item.Bitis;

                    bloke.BaslangicTarihi =
                        item.Baslangic;

                    bloke.BitisTarihi =
                        item.Bitis;

                    result.Guncellenen++;
                }
                else
                {
                    var yeniEtkinlik = new EmlakIcalEtkinlik
                    {
                        IcalBaglantiId = baglantiId,
                        ExternalUid = item.Uid,
                        BaslangicTarihi = item.Baslangic,
                        BitisTarihi = item.Bitis
                    };

                    _db.EmlakIcalEtkinlikler.Add(
                        yeniEtkinlik);

                    // ID oluşturulur; transaction henüz
                    // commit edilmez.
                    await _db.SaveChangesAsync(ct);

                    var yeniBloke = new EmlakBlokeTarih
                    {
                        EmlakId = current.EmlakId,
                        RezervasyonId = null,
                        IcalEtkinlikId = yeniEtkinlik.Id,
                        BaslangicTarihi = item.Baslangic,
                        BitisTarihi = item.Bitis,
                        Aciklama = $"iCal: {current.Ad}"
                    };

                    _db.EmlakBlokeTarihler.Add(
                        yeniBloke);

                    result.Eklenen++;
                }
            }

            // 2. Kaynaktan kaybolmuş etkinlikler.
            var today = DateOnly.FromDateTime(
                DateTime.UtcNow);

            var missing = existing
                .Where(x =>
                    x.BitisTarihi > today &&
                    !gelenByUid.ContainsKey(
                        x.ExternalUid))
                .ToList();

            if (missing.Count > 0)
            {
                var signature = HashMissing(
                    missing.Select(x => x.ExternalUid));

                if (current.BekleyenSilmeImzasi ==
                    signature)
                {
                    current.BekleyenSilmeSayisi++;
                }
                else
                {
                    current.BekleyenSilmeImzasi =
                        signature;

                    current.BekleyenSilmeSayisi = 1;
                }

                // Aynı silinme iki başarılı senkronizasyonda
                // görülmeden blokeleri kaldırmıyoruz.
                if (current.BekleyenSilmeSayisi >= 2)
                {
                    foreach (var eventRow in missing)
                    {
                        if (!blokeByEvent.TryGetValue(
                                eventRow.Id, out var bloke))
                        {
                            throw new InvalidOperationException(
                                "Silinecek iCal blokesi eksik.");
                        }

                        _db.EmlakBlokeTarihler.Remove(
                            bloke);

                        _db.EmlakIcalEtkinlikler.Remove(
                            eventRow);

                        result.Silinen++;
                    }

                    current.BekleyenSilmeImzasi = null;
                    current.BekleyenSilmeSayisi = 0;
                }
                else
                {
                    result.SilmeDogrulamasiBekleniyor = true;
                }
            }
            else
            {
                current.BekleyenSilmeImzasi = null;
                current.BekleyenSilmeSayisi = 0;
            }

            var now = DateTime.UtcNow;

            current.SonDenemeUtc = now;
            current.SonBasariliSenkronizasyonUtc = now;
            current.SonHata = null;

            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return result;
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException)
        {
            // Transaction başarısız olduysa
            // aynı DbContext'teki kirli tracked entity'leri
            // kullanmayacağız.
            _db.ChangeTracker.Clear();

            await SaveFailureAsync(
                baglantiId, ex.Message);

            throw;
        }
    }

    private async Task SaveFailureAsync(
        int baglantiId,
        string message)
    {
        // Hata kaydını bağımsız bir DB işlemiyle yaz.
        _db.ChangeTracker.Clear();

        var row = await _db.EmlakIcalBaglantilar
            .FirstOrDefaultAsync(
                x => x.Id == baglantiId);

        if (row == null)
            return;

        row.SonDenemeUtc = DateTime.UtcNow;
        row.SonHata = message.Length > 1000
            ? message[..1000]
            : message;

        await _db.SaveChangesAsync();
    }

    public async Task<bool> DeleteAsync(
        int baglantiId,
        CancellationToken ct = default)
    {
        var snapshot = await _db.EmlakIcalBaglantilar
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == baglantiId, ct);

        if (snapshot == null)
            return false;

        await using var transaction =
            await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

        await _takvimLock.LockAsync(
            snapshot.EmlakId, ct);

        var current = await _db.EmlakIcalBaglantilar
            .FirstOrDefaultAsync(
                x => x.Id == baglantiId, ct);

        if (current == null)
            return false;

        var events = await _db.EmlakIcalEtkinlikler
            .Where(x =>
                x.IcalBaglantiId == baglantiId)
            .ToListAsync(ct);

        var ids = events.Select(x => x.Id).ToList();

        var blocks = await _db.EmlakBlokeTarihler
            .Where(x =>
                x.IcalEtkinlikId.HasValue &&
                ids.Contains(x.IcalEtkinlikId.Value))
            .ToListAsync(ct);

        _db.EmlakBlokeTarihler.RemoveRange(blocks);

        // FK sırası: önce blokeler, sonra etkinlikler,
        // en son bağlantı.
        await _db.SaveChangesAsync(ct);

        _db.EmlakIcalEtkinlikler.RemoveRange(events);
        await _db.SaveChangesAsync(ct);

        _db.EmlakIcalBaglantilar.Remove(current);
        await _db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);

        return true;
    }
}

public class IcalSyncResult
{
    public int Eklenen { get; set; }
    public int Guncellenen { get; set; }
    public int Silinen { get; set; }

    public bool SilmeDogrulamasiBekleniyor { get; set; }
    public bool Atlandi { get; set; }
}