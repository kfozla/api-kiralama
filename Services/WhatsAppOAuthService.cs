
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace api_kiralama.Services;

public sealed record WhatsAppOAuthToken(string AccessToken);

public sealed record WhatsAppPhoneInfo(
    string PhoneNumberId,
    string? DisplayPhoneNumber
);

public sealed class WhatsAppOAuthService
{
    private readonly HttpClient _http;
    public WhatsAppOAuthService(HttpClient http) => _http = http;

    public async Task<WhatsAppOAuthToken> ExchangeCodeAsync(
        MetaGiris giris,
        string code,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException(
                "Authorization code is required.");

        var url = QueryHelpers.AddQueryString(
            $"{giris.ApiBase}/oauth/access_token",
            new Dictionary<string, string?>
            {
                ["client_id"] = giris.AppId,
                ["client_secret"] = giris.Secret,
                ["code"] = code
            });

        using var response = await _http.GetAsync(url, ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                "WhatsApp OAuth exchange failed. HTTP=" +
                (int)response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        var token = json.RootElement
            .GetProperty("access_token")
            .GetString();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Meta returned an empty access token.");

        return new WhatsAppOAuthToken(token);
    }

    // Verilen WABA'ya ait numaralari Graph API'den cek.
    public async Task<List<WhatsAppPhoneInfo>>
        GetPhoneNumbersAsync(
        MetaGiris giris,
            string wabaId,
            string accessToken,
            CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wabaId) ||
            !wabaId.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Invalid WABA ID.");
        }

        var result = new List<WhatsAppPhoneInfo>();

        string? nextUrl = QueryHelpers.AddQueryString(
            $"{giris.ApiBase}/{wabaId}/phone_numbers",
            new Dictionary<string, string?>
            {
                ["fields"] = "id,display_phone_number",
                ["limit"] = "100"
            });

        // Pagination sinirli, token yalnizca Meta'ya gider.
        for (var page = 0;
             nextUrl != null && page < 20;
             page++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, nextUrl);

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer", accessToken);

            using var response = await _http.SendAsync(
                request, ct);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    "WhatsApp phone lookup failed. HTTP=" +
                    (int)response.StatusCode);

            using var json = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(ct));

            var root = json.RootElement;

            foreach (var phone in root.GetProperty("data")
                         .EnumerateArray())
            {
                var id = phone.GetProperty("id").ToString();

                string? display = null;

                if (phone.TryGetProperty(
                    "display_phone_number",
                    out var displayElement))
                {
                    display = displayElement.GetString();
                }

                result.Add(
                    new WhatsAppPhoneInfo(id, display));
            }

            nextUrl = null;

            if (root.TryGetProperty(
                    "paging", out var paging) &&
                paging.TryGetProperty(
                    "next", out var next))
            {
                var candidate = next.GetString();

                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    var uri = new Uri(candidate);

                    if (uri.Scheme != "https" ||
                        uri.Host != "graph.facebook.com")
                    {
                        throw new InvalidOperationException(
                            "Unexpected Graph API pagination URL.");
                    }

                    nextUrl = candidate;
                }
            }
        }

        return result.DistinctBy(x => x.PhoneNumberId)
            .ToList();
    }

    // Uygulamayi WABA webhook'larina abone et.
    public async Task SubscribeAppAsync(
        MetaGiris giris,
        string wabaId,
        string accessToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wabaId) ||
            !wabaId.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Invalid WABA ID.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{giris.ApiBase}/{wabaId}/subscribed_apps");

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", accessToken);

        using var response = await _http.SendAsync(
            request, ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                "WhatsApp webhook subscription failed. HTTP=" +
                (int)response.StatusCode);
    }
}
