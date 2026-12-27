namespace api_kiralama.Services;

using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

public record MetaTokenResult(string AccessToken);

public record MetaInstagramAccount(
    string Id,
    string? Username
);

public class InstagramOAuthService
{
    private readonly HttpClient _http;
    public InstagramOAuthService(HttpClient http) => _http = http;

    public string GetAuthorizationUrl(MetaGiris giris, string state)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = giris.AppId,
            ["config_id"] = giris.ConfigId,
            ["redirect_uri"] = giris.RedirectUri,
            ["response_type"] = "code",
            ["override_default_response_type"] = "true",
            ["state"] = state
        };

        return QueryHelpers.AddQueryString(
            "https://www.facebook.com/dialog/oauth",
            parameters);
    }

    public async Task<MetaTokenResult> ExchangeCodeAsync(
        MetaGiris giris,
        string code,
        CancellationToken ct = default)
    {
        var url = QueryHelpers.AddQueryString(
            $"{giris.ApiBase}/oauth/access_token",
            new Dictionary<string, string?>
            {
                ["client_id"] = giris.AppId,
                ["client_secret"] = giris.Secret,
                ["redirect_uri"] = giris.RedirectUri,
                ["code"] = code
            });

        using var response =
            await _http.GetAsync(url, ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                "Meta OAuth code exchange failed: " +
                (int)response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        var root = json.RootElement;

        var token = root.GetProperty("access_token")
            .GetString();

        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException(
                "Meta access token bos.");

        return new MetaTokenResult(token);
    }

    public async Task<List<MetaInstagramAccount>>
        GetInstagramAccountsAsync(
        MetaGiris giris,
            string token,
            CancellationToken ct = default)
    {
        var accounts = new List<MetaInstagramAccount>();

        string? next = QueryHelpers.AddQueryString(
            $"{giris.ApiBase}/me/assigned_instagram_accounts",
            new Dictionary<string, string?>
            {
                ["fields"] = "id,username",
                ["limit"] = "100"
            });

        // Sinirsiz pagination veya beklenmeyen
        // API yanitlarinda sonsuz donguyu engelle.
        for (int page = 0; next != null && page < 20; page++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, next);

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer", token);

            using var response =
                await _http.SendAsync(request, ct);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    "Instagram asset discovery failed: " +
                    (int)response.StatusCode);

            using var json = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(ct));

            var root = json.RootElement;

            foreach (var item in root.GetProperty("data")
                         .EnumerateArray())
            {
                var id = item.GetProperty("id").ToString();

                string? username = null;

                if (item.TryGetProperty(
                        "username", out var name))
                {
                    username = name.GetString();
                }

                accounts.Add(
                    new MetaInstagramAccount(id, username));
            }

            next = null;

            if (root.TryGetProperty("paging", out var paging) &&
                paging.TryGetProperty("next", out var nextElement))
            {
                var nextUrl = nextElement.GetString();

                // Meta'nin disinda bir adrese token gonderme.
                if (!string.IsNullOrEmpty(nextUrl))
                {
                    var uri = new Uri(nextUrl);

                    if (uri.Scheme != "https" ||
                        uri.Host != "graph.facebook.com")
                        throw new InvalidOperationException(
                            "Gecersiz Meta pagination URL.");

                    next = nextUrl;
                }
            }
        }

        return accounts
            .DistinctBy(x => x.Id)
            .ToList();
    }
}