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
    private readonly IConfiguration _configuration;
    private readonly HttpClient _http;
    private static readonly Regex IdPattern = new("^[a-zA-Z0-9_-]{1,200}$");
    private string? _token;

    public VillaDriveService(IConfiguration configuration, IHttpClientFactory factory)
    {
        _configuration = configuration;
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

        var key = QueryHelpers.ParseQuery(uri.Query)["resourcekey"].ToString();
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
        _token = json.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Google Drive erişim anahtarı alınamadı.");
        return _token;
    }

    private async Task<HttpRequestMessage> RequestAsync(string url, string? resourceKeys, CancellationToken ct)
    {
        var token = await TokenAsync(ct);
        var apiKey = _configuration["VillaOtomasyon:Drive:ApiKey"];
        if (token == null && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Drive API anahtarı veya servis hesabı tanımlanmalı.");

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        else
            request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", apiKey);
        if (!string.IsNullOrWhiteSpace(resourceKeys))
            request.Headers.TryAddWithoutValidation("X-Goog-Drive-Resource-Keys", resourceKeys);
        return request;
    }

    public record DriveItem(VillaDriveDosya File, string? ResourceKey);

    public async Task<List<DriveItem>> ListAsync(string url, CancellationToken ct)
    {
        var folder = Folder(url);
        var files = new List<DriveItem>();
        string? pageToken = null;
        string? resourceKeys = folder.ResourceKey == null ? null : folder.Id + "/" + folder.ResourceKey;

        // Sadece doğrudan klasörün altındaki desteklenen fotoğraflar.
        var query = $"'{folder.Id}' in parents and trashed = false and " +
                    "(mimeType = 'image/jpeg' or mimeType = 'image/png' or mimeType = 'image/webp')";

        for (int page = 0; page < 20; page++)
        {
            var parameters = new Dictionary<string, string?>
            {
                ["q"] = query,
                ["fields"] = "nextPageToken,files(id,name,mimeType,size,md5Checksum,resourceKey)",
                ["pageSize"] = "100",
                ["orderBy"] = "name",
                ["supportsAllDrives"] = "true",
                ["includeItemsFromAllDrives"] = "true",
                ["pageToken"] = pageToken
            };
            using var request = await RequestAsync(QueryHelpers.AddQueryString(BaseUrl, parameters), resourceKeys, ct);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Drive klasörü okunamadı. Paylaşım/servis hesabı yetkisini kontrol edin.");

            using var json = JsonDocument.Parse(await VillaGuvenliWebService.ReadLimitedAsync(response.Content, 512 * 1024, ct));
            foreach (var item in json.RootElement.GetProperty("files").EnumerateArray())
            {
                var id = item.GetProperty("id").GetString() ?? "";
                if (!IdPattern.IsMatch(id))
                    continue;
                if (!item.TryGetProperty("size", out var size) || !long.TryParse(size.GetString(), out var length) ||
                    length <= 0 || length > 10 * 1024 * 1024)
                    continue;

                var key = item.TryGetProperty("resourceKey", out var k) ? k.GetString() : null;
                if (key != null && !IdPattern.IsMatch(key))
                    continue;

                files.Add(new(new VillaDriveDosya(id,
                    item.GetProperty("name").GetString() ?? id,
                    item.GetProperty("mimeType").GetString() ?? "",
                    length,
                    item.TryGetProperty("md5Checksum", out var md5) ? md5.GetString() : null), key));
                if (files.Count > 500)
                    throw new ArgumentException("Klasörde 500'den fazla uygun fotoğraf var; daha küçük klasör kullanın.");
            }

            pageToken = json.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
            if (string.IsNullOrEmpty(pageToken))
                return files;
        }

        throw new ArgumentException("Drive klasör listeleme sınırı aşıldı.");
    }

    public async Task<byte[]> DownloadAsync(string folderUrl, DriveItem item, CancellationToken ct)
    {
        var folder = Folder(folderUrl);
        if (!IdPattern.IsMatch(item.File.Id))
            throw new ArgumentException("Drive dosya ID'si geçersiz.");

        var keys = new List<string>();
        if (folder.ResourceKey != null) keys.Add(folder.Id + "/" + folder.ResourceKey);
        if (item.ResourceKey != null) keys.Add(item.File.Id + "/" + item.ResourceKey);

        var url = BaseUrl + "/" + item.File.Id + "?alt=media&supportsAllDrives=true";
        using var request = await RequestAsync(url, string.Join(",", keys), ct);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Drive fotoğrafı indirilemedi.");

        var data = await VillaGuvenliWebService.ReadLimitedAsync(response.Content, 10 * 1024 * 1024, ct);

        if (data.LongLength != item.File.Boyut ||
            (item.File.Md5 != null && !Convert.ToHexString(MD5.HashData(data))
                .Equals(item.File.Md5, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Drive dosyası listelendikten sonra değişmiş.");

        return data;
    }
}
