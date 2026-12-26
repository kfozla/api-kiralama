using api_kiralama.Services.YapayZeka;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Dtos;
using Microsoft.AspNetCore.WebUtilities;

namespace api_kiralama.Services.VillaOtomasyon;

public class VillaDriveService
{
    private const string BaseUrl = "https://www.googleapis.com/drive/v3/files";
    private readonly AiPanel _panel;
    private readonly IConfiguration _configuration;
    private readonly HttpClient _http;
    private static readonly Regex IdPattern = new("^[a-zA-Z0-9_-]{1,200}$");
    private string? _token;

    public VillaDriveService(IConfiguration configuration, AiPanel panel, IHttpClientFactory factory)
    {
        _configuration = configuration;
        _panel = panel;
        _http = factory.CreateClient("VillaDrive");
    }

    public static (string Id, string? ResourceKey) Folder(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.Host != "drive.google.com" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Geçerli Google Drive klasör linki giriniz.");

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var index = Array.IndexOf(parts, "folders");
        if (index < 0 || index + 1 >= parts.Length || !IdPattern.IsMatch(parts[index + 1]))
            throw new ArgumentException("Drive klasör ID'si bulunamadı.");

        var parameters = QueryHelpers.ParseQuery(uri.Query);
        var key = parameters.TryGetValue("resourcekey", out var value)
            ? value.ToString()
            : "";
        if (key.Length > 0 && !IdPattern.IsMatch(key))
            throw new ArgumentException("Drive resource key geçersiz.");
        return (parts[index + 1], key.Length == 0 ? null : key);
    }

    private async Task<string?> TokenAsync(CancellationToken ct)
    {
        if (_token != null)
            return _token;

        var email = _configuration["VillaOtomasyon:Drive:ServiceAccountEmail"];
        var pem = _configuration["VillaOtomasyon:Drive:PrivateKey"];
        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(pem))
            return null;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(pem))
            throw new InvalidOperationException("Google Drive servis hesabı ayarları eksik.");

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = email, scope = "https://www.googleapis.com/auth/drive.readonly",
            aud = "https://oauth2.googleapis.com/token", iat = now, exp = now + 3600
        }));
        var unsigned = header + "." + claims;
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem.Replace("\\n", "\n"));
        var signature = rsa.SignData(Encoding.UTF8.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var assertion = unsigned + "." + WebEncoders.Base64UrlEncode(signature);

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = assertion
        });
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Google Drive servis hesabı doğrulanamadı.");

        using var json = JsonDocument.Parse(await VillaGuvenliWebService.ReadLimitedAsync(response.Content, 64 * 1024, ct));
        _token = ReadString(json.RootElement, "access_token");
        if (string.IsNullOrWhiteSpace(_token))
            throw new InvalidOperationException("Google Drive erişim anahtarı alınamadı.");
        return _token;
    }

    private async Task<HttpRequestMessage> RequestAsync(string url, string? resourceKeys, CancellationToken ct)
    {
        // Herkese açık klasörler için API key önceliklidir.
        // API key yoksa mevcut servis hesabı yöntemi kullanılır.
        var apiKey = _panel.DriveKey;
        var token = string.IsNullOrWhiteSpace(apiKey)
            ? await TokenAsync(ct)
            : null;

        if (token == null && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(
                "Drive API anahtarı veya servis hesabı tanımlanmalı.");

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", apiKey);
        else
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(resourceKeys))
            request.Headers.TryAddWithoutValidation("X-Goog-Drive-Resource-Keys", resourceKeys);
        return request;
    }

    private const int MaxFolders = 100;
    private const int MaxDepth = 10;
    private const int MaxPages = 200;
    private const int MaxPhotos = 500;
    private const int MaxPhotoBytes = 10 * 1024 * 1024;

    private const string FolderMime = "application/vnd.google-apps.folder";

    public record DriveItem(VillaDriveDosya File, string? ResourceKey)
    {
        // Sadece backend içi: alt klasörlerde gereken resource key zinciri.
        public string[] ParentResourceKeys { get; init; } = Array.Empty<string>();
    }

    private record FolderNode(
        string Id,
        string Path,
        int Depth,
        string[] ResourceKeys);

    private static string? ReadString(JsonElement item, string property)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty(property, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static string[] AddResourceKey(
        string[] existing, string id, string? key)
    {
        if (string.IsNullOrEmpty(key))
            return existing;

        if (!IdPattern.IsMatch(key))
            throw new InvalidOperationException(
                "Google Drive geçersiz resource key döndürdü.");

        return existing
            .Append(id + "/" + key)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static long ReadSize(JsonElement item)
    {
        if (!item.TryGetProperty("size", out var value))
            return 0;

        if (value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number))
            return number;

        if (value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), out var length))
            return length;

        return 0;
    }

    public async Task<List<DriveItem>> ListAsync(
        string url, CancellationToken ct)
    {
        var root = Folder(url);
        var queue = new Queue<FolderNode>();
        var visitedFolders = new HashSet<string>(StringComparer.Ordinal);
        var visitedFiles = new HashSet<string>(StringComparer.Ordinal);
        var photos = new List<DriveItem>();
        var pages = 0;

        var rootKeys = AddResourceKey(
            Array.Empty<string>(), root.Id, root.ResourceKey);

        queue.Enqueue(new FolderNode(
            root.Id, "Ana klasör", 0, rootKeys));
        visitedFolders.Add(root.Id);

        // BFS: ana klasör ve bütün erişilebilir gerçek alt klasörler.
        // Drive shortcut dosyaları takip edilmez.
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var folder = queue.Dequeue();
            string? pageToken = null;

            do
            {
                if (++pages > MaxPages)
                    throw new ArgumentException(
                        "Drive listeleme sayfa sınırı aşıldı.");

                // MIME filtresini burada uygulamıyoruz:
                // fotoğrafların yanı sıra alt klasörleri de keşfetmek gerekiyor.
                var parameters = new Dictionary<string, string?>
                {
                    ["q"] = $"'{folder.Id}' in parents and trashed = false",
                    ["fields"] =
                        "nextPageToken,files(id,name,mimeType,size,md5Checksum,resourceKey)",
                    ["pageSize"] = "100",
                    ["orderBy"] = "name",
                    ["supportsAllDrives"] = "true",
                    ["includeItemsFromAllDrives"] = "true"
                };

                if (!string.IsNullOrEmpty(pageToken))
                    parameters["pageToken"] = pageToken;

                using var request = await RequestAsync(
                    QueryHelpers.AddQueryString(BaseUrl, parameters),
                    string.Join(",", folder.ResourceKeys),
                    ct);

                using var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, ct);

                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"Drive klasörü okunamadı (HTTP {(int)response.StatusCode}). " +
                        "Klasör ve alt klasörlerin paylaşım/indirme yetkisini kontrol edin.");
                }

                using var json = JsonDocument.Parse(
                    await VillaGuvenliWebService.ReadLimitedAsync(
                        response.Content, 512 * 1024, ct));

                var result = json.RootElement;
                if (result.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException(
                        "Google Drive beklenmeyen bir yanıt döndürdü.");

                if (result.TryGetProperty("files", out var items))
                {
                    if (items.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException(
                            "Google Drive dosya listesi geçersiz.");

                    foreach (var item in items.EnumerateArray())
                    {
                        var id = ReadString(item, "id");
                        var mime = ReadString(item, "mimeType");

                        if (string.IsNullOrEmpty(id) ||
                            !IdPattern.IsMatch(id) ||
                            string.IsNullOrEmpty(mime))
                            continue;

                        var name = ReadString(item, "name") ?? id;
                        var key = ReadString(item, "resourceKey");

                        if (mime == FolderMime)
                        {
                            if (!visitedFolders.Add(id))
                                continue;

                            if (folder.Depth >= MaxDepth ||
                                visitedFolders.Count > MaxFolders)
                            {
                                throw new ArgumentException(
                                    "Drive alt klasör sınırı aşıldı. " +
                                    "Daha küçük bir klasör seçin.");
                            }

                            queue.Enqueue(new FolderNode(
                                id,
                                folder.Path + "/" + name,
                                folder.Depth + 1,
                                AddResourceKey(folder.ResourceKeys, id, key)));

                            continue;
                        }

                        // Video, ZIP, PDF, shortcut ve diğer türleri atla.
                        if (mime is not ("image/jpeg" or "image/png" or "image/webp"))
                            continue;

                        var length = ReadSize(item);

                        if (length <= 0 || length > MaxPhotoBytes)
                            continue;

                        if (!string.IsNullOrEmpty(key) &&
                            !IdPattern.IsMatch(key))
                            throw new InvalidOperationException(
                                "Google Drive geçersiz fotoğraf resource key değeri döndürdü.");

                        if (!visitedFiles.Add(id))
                            continue;

                        if (photos.Count >= MaxPhotos)
                            throw new ArgumentException(
                                "Klasörde 500'den fazla uygun fotoğraf var. " +
                                "Daha küçük bir klasör seçin.");

                        var file = new VillaDriveDosya(
                            id,
                            name,
                            mime,
                            length,
                            ReadString(item, "md5Checksum"))
                        {
                            KlasorYolu = folder.Path
                        };

                        photos.Add(new DriveItem(file, key)
                        {
                            ParentResourceKeys = folder.ResourceKeys
                        });
                    }
                }

                // files alanı yoksa bu sayfa boş kabul edilir.
                // nextPageToken varsa diğer sayfaları yine kontrol et.
                pageToken = ReadString(result, "nextPageToken");
            }
            while (!string.IsNullOrEmpty(pageToken));
        }

        return photos;
    }

    public async Task<byte[]> DownloadAsync(string folderUrl, DriveItem item, CancellationToken ct)
    {
        var folder = Folder(folderUrl);
        if (!IdPattern.IsMatch(item.File.Id))
            throw new ArgumentException("Drive dosya ID'si geçersiz.");

        var keys = AddResourceKey(
            item.ParentResourceKeys, folder.Id, folder.ResourceKey);
        keys = AddResourceKey(keys, item.File.Id, item.ResourceKey);

        var url = BaseUrl + "/" + item.File.Id + "?alt=media&supportsAllDrives=true";
        using var request = await RequestAsync(url, string.Join(",", keys), ct);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Drive fotoğrafı indirilemedi (HTTP {(int)response.StatusCode}).");

        var data = await VillaGuvenliWebService.ReadLimitedAsync(response.Content, MaxPhotoBytes, ct);

        if (data.LongLength != item.File.Boyut ||
            (item.File.Md5 != null && !Convert.ToHexString(MD5.HashData(data))
                .Equals(item.File.Md5, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Drive dosyası listelendikten sonra değişmiş.");

        return data;
    }
}