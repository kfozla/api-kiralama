using Microsoft.Extensions.Caching.Memory;

using Amazon.S3;
using Amazon.S3.Model;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using api_kiralama.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class EmlakFotografS3Service
{
    private const long MaxFileSize = 10 * 1024 * 1024;
    private const int MaxFileCount = 99;

    private readonly EmlakFotografRepository _repository;
    private readonly AppDbContext _context;
    private readonly IAmazonS3 _s3;
    private readonly string _bucketName;
    private readonly ILogger<EmlakFotografS3Service> _logger;

    public EmlakFotografS3Service(
        EmlakFotografRepository repository,
        AppDbContext context,
        IAmazonS3 s3,
        IConfiguration configuration,
        ILogger<EmlakFotografS3Service> logger)
    {
        _repository = repository;
        _context = context;
        _s3 = s3;
        _logger = logger;

        _bucketName = configuration["AWS:S3:BucketName"]
            ?? throw new InvalidOperationException(
                "AWS:S3:BucketName tanımlanmamış.");
    }

    // Keep the existing DB column. Only v1 keys have siblings, legacy objects stay untouched.
    private static readonly MemoryCache Links = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private static string? Variant(string? key, string file)
    {
        if (key == null || !key.EndsWith("/large.webp", StringComparison.Ordinal))
            return key;
        var parts = key.Split('/');
        return parts.Length == 5 && parts[0] == "emlaklar" && parts[2] == "v1"
            ? key[..^"large.webp".Length] + file : key;
    }

    public string? GetThumbUrl(string? key) => GetPhotoUrl(Variant(key, "thumb.webp"));
    public string? GetMediumUrl(string? key) => GetPhotoUrl(Variant(key, "medium.webp"));

    public string? GetPhotoUrl(string? objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
            return null;

        if (!objectKey.StartsWith(
                "emlaklar/",
                StringComparison.Ordinal))
            return null;

        var cacheKey = (_bucketName, objectKey);
        if (Links.TryGetValue(cacheKey, out string? cached)) return cached;
        var url = _s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucketName,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(15)
        });
        Links.Set(cacheKey, url, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
        });
        return url;
    }

    private EmlakFotografResponse ToResponse(EmlakFotograf fotograf)
    {
        return new EmlakFotografResponse
        {
            Id = fotograf.Id,
            EmlakId = fotograf.EmlakId,
            DosyaYolu = GetPhotoUrl(fotograf.DosyaYolu) ?? "",
            OrtaUrl = GetMediumUrl(fotograf.DosyaYolu),
            Sira = fotograf.Sira,
            KapakMi = fotograf.KapakMi,
            CreatedAt = fotograf.CreatedAt
        };
    }

    private async Task EnsureEmlakExistsAsync(int emlakId)
    {
        if (!await _repository.EmlakExistsAsync(emlakId))
        {
            throw new KeyNotFoundException("Emlak bulunamadı.");
        }
    }

    private static async Task<string> DetectExtensionAsync(IFormFile file)
    {
        if (file.Length <= 0 || file.Length > MaxFileSize)
        {
            throw new ArgumentException(
                "Fotoğraf boyutu 0 ile 10 MB arasında olmalıdır.");
        }

        byte[] header = new byte[12];

        await using var stream = file.OpenReadStream();

        var count = await stream.ReadAsync(
            header.AsMemory(0, header.Length));

        if (count >= 3 &&
            header[0] == 0xFF &&
            header[1] == 0xD8 &&
            header[2] == 0xFF)
        {
            return ".jpg";
        }

        if (count >= 8 &&
            header.AsSpan(0, 8).SequenceEqual(
                new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return ".png";
        }

        if (count >= 12 &&
            System.Text.Encoding.ASCII.GetString(
                header, 0, 4) == "RIFF" &&
            System.Text.Encoding.ASCII.GetString(
                header, 8, 4) == "WEBP")
        {
            return ".webp";
        }

        throw new ArgumentException(
            "Yalnızca PNG, JPEG ve WebP fotoğrafları yüklenebilir.");
    }

    private async Task PutWebpAsync(string key, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _bucketName,
            Key = key,
            InputStream = stream,
            ContentType = "image/webp",
            AutoCloseStream = false
        };
        request.Headers.CacheControl = "private, max-age=300";
        await _s3.PutObjectAsync(request);
    }

    private async Task RemoveObjectsAsync(IEnumerable<string> keys)
    {
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
        {
            Links.Remove((_bucketName, key));
            try
            {
                await _s3.DeleteObjectAsync(_bucketName, key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "S3 fotoğrafı silinemedi: {ObjectKey}", key);
            }
        }
    }

    public async Task<List<EmlakFotografResponse>> GetAsync(int emlakId)
    {
        await EnsureEmlakExistsAsync(emlakId);

        var fotograflar = await _repository.GetByEmlakIdAsync(emlakId);

        return fotograflar.Select(ToResponse).ToList();
    }

    public async Task<List<EmlakFotografResponse>> UploadAsync(
        int emlakId,
        List<IFormFile> files,
        string? aktarimHash = null)
    {
        await EnsureEmlakExistsAsync(emlakId);

        if (aktarimHash != null &&
            (files == null || files.Count != 1 || aktarimHash.Length != 64 ||
             !aktarimHash.All(Uri.IsHexDigit)))
        {
            throw new ArgumentException("Fotoğraf aktarım anahtarı geçersiz.");
        }

        if (files == null ||
            files.Count == 0 ||
            files.Count > MaxFileCount)
        {
            throw new ArgumentException(
                "Tek seferde 1-99 fotoğraf yükleyebilirsiniz.");
        }

        var validated = new List<(IFormFile File, string Extension)>();

        foreach (var file in files)
        {
            var extension = await DetectExtensionAsync(file);
            validated.Add((file, extension));
        }

        var existing = await _repository.GetTrackedAsync(emlakId);

        var nextOrder = existing.Count == 0
            ? 0
            : existing.Max(f => f.Sira) + 1;

        var hasCover = existing.Any(f => f.KapakMi);

        var uploadedKeys = new List<string>();
        var newPhotos = new List<EmlakFotograf>();

        try
        {
            foreach (var (file, extension) in validated)
            {
                var prefix = $"emlaklar/{emlakId}/v1/";
                if (aktarimHash != null)
                {
                    var stem = "drive-" + aktarimHash.ToLowerInvariant();
                    var legacy = $"emlaklar/{emlakId}/{stem}{extension}";
                    prefix += stem + "-";
                    if (existing.Any(f => f.DosyaYolu == legacy ||
                        f.DosyaYolu.StartsWith(prefix, StringComparison.Ordinal)))
                        continue;
                }

                // A unique directory keeps a failed attempt from deleting another upload.
                var folder = $"{prefix}{Guid.NewGuid():N}/";
                var objectKey = folder + "large.webp";
                var mediumKey = folder + "medium.webp";
                var thumbKey = folder + "thumb.webp";
                var webp = await EmlakFotografOptimizer.CreateAsync(file);
                uploadedKeys.AddRange(new[] { objectKey, mediumKey, thumbKey });
                await Task.WhenAll(
                    PutWebpAsync(objectKey, webp.Large),
                    PutWebpAsync(mediumKey, webp.Medium),
                    PutWebpAsync(thumbKey, webp.Thumb));

                newPhotos.Add(new EmlakFotograf
                {
                    EmlakId = emlakId,
                    DosyaYolu = objectKey,
                    Sira = nextOrder++,
                    KapakMi = !hasCover && newPhotos.Count == 0,
                    CreatedAt = DateTime.UtcNow
                });
            }

            _repository.AddRange(newPhotos);
            await _repository.SaveChangesAsync();
        }
        catch
        {
            // S3 upload veya SQL kaydı başarısızsa
            // bu istekte yüklenen yeni dosyaları temizle.
            await RemoveObjectsAsync(uploadedKeys);
            throw;
        }

        // SQL kaydından sonra ID değerleri oluşmuş olur.
        // URL üretimini cleanup bloğu dışında tutuyoruz.
        return newPhotos.Select(ToResponse).ToList();
    }

    public async Task DeleteAsync(int emlakId, int fotografId)
    {
        await EnsureEmlakExistsAsync(emlakId);

        string objectKey;

        await using (var transaction =
            await _context.Database.BeginTransactionAsync())
        {
            var allPhotos =
                await _repository.GetTrackedAsync(emlakId);

            var photo = allPhotos.FirstOrDefault(
                f => f.Id == fotografId);

            if (photo == null)
            {
                throw new KeyNotFoundException(
                    "Fotoğraf bulunamadı.");
            }

            objectKey = photo.DosyaYolu;

            var wasCover = photo.KapakMi;

            _repository.Delete(photo);

            await _repository.SaveChangesAsync();

            if (wasCover)
            {
                var replacement = allPhotos
                    .Where(f => f.Id != fotografId)
                    .OrderBy(f => f.Sira)
                    .ThenBy(f => f.Id)
                    .FirstOrDefault();

                if (replacement != null)
                {
                    replacement.KapakMi = true;
                }
            }

            var order = 0;

            foreach (var item in allPhotos
                .Where(f => f.Id != fotografId)
                .OrderBy(f => f.Sira)
                .ThenBy(f => f.Id))
            {
                item.Sira = order++;
            }

            await _repository.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        // Old photos resolve to a single distinct key.
        await RemoveObjectsAsync(new[] { objectKey, Variant(objectKey, "medium.webp")!,
            Variant(objectKey, "thumb.webp")! });
    }

    public async Task SetCoverAsync(int emlakId, int fotografId)
    {
        await EnsureEmlakExistsAsync(emlakId);

        await using var transaction =
            await _context.Database.BeginTransactionAsync();

        var photos = await _repository.GetTrackedAsync(emlakId);

        var selected = photos.FirstOrDefault(
            f => f.Id == fotografId);

        if (selected == null)
        {
            throw new KeyNotFoundException(
                "Fotoğraf bulunamadı.");
        }

        if (selected.KapakMi)
            return;

        // Tek kapak fotoğrafı index'i için önce
        // eski kapak kaldırılır ve kaydedilir.
        foreach (var photo in photos.Where(f => f.KapakMi))
        {
            photo.KapakMi = false;
        }

        await _repository.SaveChangesAsync();

        selected.KapakMi = true;

        await _repository.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task ReorderAsync(
        int emlakId,
        List<int> fotografIds)
    {
        await EnsureEmlakExistsAsync(emlakId);

        var photos = await _repository.GetTrackedAsync(emlakId);

        if (fotografIds == null ||
            fotografIds.Count != photos.Count ||
            fotografIds.Distinct().Count() != photos.Count ||
            !fotografIds.OrderBy(x => x)
                .SequenceEqual(
                    photos.Select(p => p.Id).OrderBy(x => x)))
        {
            throw new ArgumentException(
                "Fotoğraf listesi eksik veya geçersiz.");
        }

        var positions = fotografIds
            .Select((id, index) => new { id, index })
            .ToDictionary(x => x.id, x => x.index);

        foreach (var photo in photos)
        {
            photo.Sira = positions[photo.Id];
        }

        await _repository.SaveChangesAsync();
    }
}
