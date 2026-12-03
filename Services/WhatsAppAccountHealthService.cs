
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class WhatsAppAccountHealthService
{
    private readonly HttpClient _http;
    private readonly AppDbContext _db;
    private readonly WhatsAppAccountTokenService _tokens;
    private readonly IConfiguration _config;

    public WhatsAppAccountHealthService(
        HttpClient http,
        AppDbContext db,
        WhatsAppAccountTokenService tokens,
        IConfiguration config)
    {
        _http = http;
        _db = db;
        _tokens = tokens;
        _config = config;
    }

    public async Task<object?> CheckAsync(
        long accountId,
        CancellationToken ct = default)
    {
        var account = await _db.WhatsAppAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == accountId, ct);

        if (account == null)
            return null;

        if (!account.IsActive)
        {
            return new
            {
                account.Id,
                isConnected = false,
                status = "inactive"
            };
        }

        if (string.IsNullOrWhiteSpace(
            account.AccessTokenEncrypted) &&
            _config["WhatsApp:LegacyPhoneNumberId"] !=
                account.PhoneNumberId)
        {
            return new
            {
                account.Id,
                isConnected = false,
                status = "not_connected"
            };
        }

        var version =
            _config["WhatsApp:GraphVersion"] ?? "v27.0";

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
            throw new InvalidOperationException(
                "Invalid Graph API version.");

        var token = await _tokens.GetTokenAsync(
            account.PhoneNumberId, ct);

        var url =
            $"https://graph.facebook.com/{version}/" +
            $"{account.PhoneNumberId}" +
            "?fields=id,display_phone_number,verified_name," +
            "code_verification_status,platform_type";

        using var request = new HttpRequestMessage(
            HttpMethod.Get, url);

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", token);

        using var response = await _http.SendAsync(
            request, ct);

        if (!response.IsSuccessStatusCode)
        {
            return new
            {
                account.Id,
                isConnected = false,
                status = "api_error",
                httpStatus = (int)response.StatusCode
            };
        }

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        var root = json.RootElement;

        string? Read(string field)
        {
            if (!root.TryGetProperty(
                    field, out var value))
                return null;

            return value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : value.ToString();
        }

        var returnedId = Read("id");

        if (returnedId != account.PhoneNumberId)
            throw new InvalidOperationException(
                "WhatsApp PhoneNumberId mismatch.");

        return new
        {
            account.Id,
            account.PhoneNumberId,
            account.WabaId,
            isConnected = true,
            status = "api_accessible",
            displayPhoneNumber = Read("display_phone_number"),
            verifiedName = Read("verified_name"),
            codeVerificationStatus =
                Read("code_verification_status"),
            platformType = Read("platform_type")
        };
    }
}
