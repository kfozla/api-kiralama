using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace api_kiralama.Services;

public sealed record SmsApiResult(bool Accepted, string? JobId, string? Error, bool Ambiguous = false, bool Blocked = false)
{
    public static readonly SmsApiResult Kilit = new(false, null,
        "Ortam, bağlantı sürümü veya gönderim izni değişti. SMS gönderilmedi.", Blocked:true);
}
public sealed record NetgsmBaslik(string Ad, bool Uygun, string? Neden);
public sealed record NetgsmBakiye(string Tur, string Miktar);

public sealed class NetgsmSmsClient(HttpClient http, bool sandbox, string username, string secret,
    string sender, bool canliIzin)
{
    private string? token;
    private DateTime expiresUtc;
    private string Root => sandbox ? "https://ext-sandbox.netgsm.com.tr" : "https://ext-api.netgsm.com.tr";

    private async Task<string> Token(CancellationToken ct)
    {
        if (token != null && DateTime.UtcNow < expiresUtc) return token;
        var path = sandbox ? "/auth/v3/token" : "/auth/v3/token/refresh";
        object body = sandbox ? new { username, password = secret, scope = "sms" } : new { refresh_token = secret };
        using var response = await http.PostAsJsonAsync(Root + path, body, ct);
        if (!response.IsSuccessStatusCode)
            throw new NetgsmHata($"Netgsm kimlik doğrulaması başarısız (HTTP {(int)response.StatusCode}). Hesap bilgilerini kontrol edin.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("access_token", out var item) || string.IsNullOrWhiteSpace(item.GetString()))
            throw new NetgsmHata("Netgsm erişim bilgisi alınamadı.");
        var seconds = root.TryGetProperty("expires_in",out var ttl) && int.TryParse(ttl.ToString(),out var n)
            ? Math.Clamp(n,1,86400) : 3600;
        expiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(0,seconds-30));
        return token = item.GetString()!;
    }

    private async Task<JsonDocument> Get(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Root + "/sms/v3/" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer",await Token(ct));
        using var response = await http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
            throw new NetgsmHata($"Netgsm hesap bilgileri okunamadı (HTTP {(int)response.StatusCode}).");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<List<NetgsmBaslik>> Basliklar(CancellationToken ct)
    {
        using var doc = await Get("senders",ct);
        if (!doc.RootElement.TryGetProperty("senders",out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new NetgsmHata("Başlık listesi doğrulanamadı.");
        var list = new List<NetgsmBaslik>();
        foreach (var item in rows.EnumerateArray())
        {
            if (!item.TryGetProperty("name",out var name) || string.IsNullOrWhiteSpace(name.GetString())) continue;
            list.Add(new(name.GetString()!,item.TryGetProperty("usable",out var u) && u.ValueKind==JsonValueKind.True,
                item.TryGetProperty("reason",out var reason) ? reason.GetString() : null));
        }
        return list;
    }

    public async Task<List<NetgsmBakiye>> Bakiye(CancellationToken ct)
    {
        using var doc = await Get("balance?stip=3",ct);
        if (!doc.RootElement.TryGetProperty("balance",out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new NetgsmHata("Bakiye bilgisi alınamadı.");
        var list = new List<NetgsmBakiye>();
        foreach (var item in rows.EnumerateArray())
            if (item.TryGetProperty("balance_name",out var name) && item.TryGetProperty("amount",out var amount))
                list.Add(new(name.ToString(),amount.ToString()));
        return list;
    }

    public async Task<SmsApiResult> TestSms(CancellationToken ct)
    {
        if (!sandbox) throw new NetgsmHata("Deneme SMS'i yalnızca Sandbox ortamında kullanılabilir.");
        return await SendAsync("905000000000", "Nastaria Netgsm baglanti testi.", "test-" + Guid.NewGuid().ToString("N"),
            _ => Task.FromResult(true), ct);
    }

    public async Task<SmsApiResult> SendAsync(string normalizedNumber, string message, string referenceId,
        Func<CancellationToken,Task<bool>> check, CancellationToken ct)
    {
        if ((!sandbox && !canliIzin) || string.IsNullOrWhiteSpace(sender)) return SmsApiResult.Kilit;
        var started = false;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, Root + "/sms/v3/send")
                {
                    Content = JsonContent.Create(new { sender, messages = new[] { new { recipient = normalizedNumber, text = message } }, referenceId })
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Token(ct));
                if (!await check(ct)) return SmsApiResult.Kilit;
                started = true;
                using var response = await http.SendAsync(req,ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    token = null;
                    started = false;
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    var root = doc.RootElement;
                    var job = root.TryGetProperty("jobId",out var j) ? j.ToString() : null;
                    if (!root.TryGetProperty("accepted",out var accepted) || !accepted.TryGetInt32(out var count) ||
                        string.IsNullOrWhiteSpace(job) || job.Length > 100)
                        return new(false,null,"Netgsm kabul yanıtı doğrulanamadı. Manuel kontrol gerekli.",true);
                    return new(count==1,job,count==1 ? null : "Netgsm alıcıyı kabul etmedi.");
                }
                return new(false,null,$"Netgsm HTTP {(int)response.StatusCode}",
                    (int)response.StatusCode>=500 || response.IsSuccessStatusCode || response.StatusCode==HttpStatusCode.RequestTimeout);
            }
            return new(false,null,"Yetkilendirme başarısız.");
        }
        catch (NetgsmHata e) { return new(false,null,e.Message); }
        catch (Exception e) when (!ct.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException or FormatException)
        {
            return new(false,null,started ? "Gönderim sonucu belirsiz. Manuel kontrol gerekli." :
                "Netgsm bağlantısı kurulamadı. SMS gönderilmedi.", started);
        }
    }
}
