/*
  prod varlar
  
Netgsm__Sandbox=false
Netgsm__ProductionAllowed=true
Netgsm__Sender=YUSUFGOKDAG
Netgsm__ProductionApiKey=GERCEK_API_ANAHTARI
*/


using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace api_kiralama.Services;

public sealed class NetgsmOptions
{
    public bool Sandbox { get; set; } = true;
    public bool ProductionAllowed { get; set; } = false; // Explicit production kill-switch
    public string Sender { get; set; } = "TESTHEADER";
    public string SandboxUsername { get; set; } = "8500000000";
    public string SandboxPassword { get; set; } = "password001";
    public string ProductionApiKey { get; set; } = ""; // via env / secrets only
}
public sealed record SmsApiResult(bool Accepted, string? JobId, string? Error, bool Ambiguous = false);

public interface INetgsmSmsClient
{
    Task<SmsApiResult> SendAsync(string normalizedNumber, string message, string referenceId, CancellationToken ct);
}

public sealed class NetgsmSmsClient : INetgsmSmsClient
{
    private readonly HttpClient _http;
    private readonly NetgsmOptions _options;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTime _expiresUtc;
    public NetgsmSmsClient(HttpClient http, IOptions<NetgsmOptions> options)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(15);
        _options = options.Value;
    }
    private string Root => _options.Sandbox ? "https://ext-sandbox.netgsm.com.tr" : "https://ext-api.netgsm.com.tr";
    private async Task<string> TokenAsync(CancellationToken ct)
    {
        if (_token is not null && _expiresUtc > DateTime.UtcNow.AddMinutes(2)) return _token;
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is not null && _expiresUtc > DateTime.UtcNow.AddMinutes(2)) return _token;
            var path = _options.Sandbox ? "/auth/v3/token" : "/auth/v3/token/refresh";
            object body = _options.Sandbox
                ? new { username = _options.SandboxUsername, password = _options.SandboxPassword, scope = "sms" }
                : new { refresh_token = _options.ProductionApiKey };
            if (!_options.Sandbox && string.IsNullOrWhiteSpace(_options.ProductionApiKey)) throw new InvalidOperationException("Netgsm API anahtari tanimli degil.");
            using var response = await _http.PostAsJsonAsync(Root + path, body, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Netgsm token hatasi: HTTP {(int)response.StatusCode}");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            _token = doc.RootElement.GetProperty("access_token").GetString();
            var expires = doc.RootElement.TryGetProperty("expires_in", out var ttl) ? ttl.GetInt32() : 3600;
            _expiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expires));
            return _token ?? throw new InvalidOperationException("Netgsm bos token dondurdu.");
        }
        finally { _tokenLock.Release(); }
    }
    public async Task<SmsApiResult> SendAsync(string normalizedNumber, string message, string referenceId, CancellationToken ct)
    {
        if (!_options.Sandbox && !_options.ProductionAllowed) return new(false, null, "Canli SMS gonderimi kapali.");
        if (string.IsNullOrWhiteSpace(_options.Sender)) return new(false, null, "Gonderici basligi tanimli degil.");
        try
        {
            var token = await TokenAsync(ct);
            for (var retryUnauthorized = 0; retryUnauthorized < 2; retryUnauthorized++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, Root + "/sms/v3/send")
                {
                    Content = JsonContent.Create(new { sender = _options.Sender, messages = new[] { new { recipient = normalizedNumber, text = message } }, referenceId })
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await _http.SendAsync(req, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized && retryUnauthorized == 0)
                {
                    await _tokenLock.WaitAsync(ct);
                    try { _token = null; } finally { _tokenLock.Release(); }
                    token = await TokenAsync(ct); continue;
                }
                var json = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    var job = root.TryGetProperty("jobId", out var id) ? id.ToString() : null;
                    var accepted = root.TryGetProperty("accepted", out var ac) && ac.GetInt32() > 0;
                    return new(accepted, job, accepted ? null : "Netgsm aliciyi kabul etmedi.");
                }
                // 5xx and transport failures have an ambiguous delivery state. Do not resend automatically.
                if ((int)response.StatusCode >= 500) return new(false, null, $"Netgsm HTTP {(int)response.StatusCode}", true);
                string error = $"Netgsm HTTP {(int)response.StatusCode}";
                try { using var d = JsonDocument.Parse(json); if (d.RootElement.TryGetProperty("code", out var c)) error += ": " + c.GetString(); } catch { }
                return new(false, null, error);
            }
            return new(false, null, "Netgsm yetki hatasi");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, null, "Netgsm zaman asimi; gonderim belirsiz", true); }
        catch (HttpRequestException) { return new(false, null, "Netgsm ag hatasi; gonderim belirsiz", true); }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException) { return new(false, null, ex.Message); }
    }
}


