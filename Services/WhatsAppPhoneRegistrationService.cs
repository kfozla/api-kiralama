
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace api_kiralama.Services;

public sealed class WhatsAppPhoneRegistrationService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly WhatsAppAccountTokenService _tokens;

    public WhatsAppPhoneRegistrationService(
        HttpClient http,
        IConfiguration config,
        WhatsAppAccountTokenService tokens)
    {
        _http = http;
        _config = config;
        _tokens = tokens;
    }

    public async Task<bool> RegisterAsync(
        string phoneNumberId,
        string pin,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(phoneNumberId) ||
            !phoneNumberId.All(char.IsAsciiDigit))
        {
            throw new ArgumentException(
                "Invalid PhoneNumberId.");
        }

        if (!Regex.IsMatch(pin, @"^\d{6}$"))
        {
            throw new ArgumentException(
                "PIN must contain exactly 6 digits.");
        }

        var version =
            _config["WhatsApp:GraphVersion"] ?? "v27.0";

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
        {
            throw new InvalidOperationException(
                "Invalid Graph API version.");
        }

        var token = await _tokens.GetTokenAsync(
            phoneNumberId, ct);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://graph.facebook.com/{version}/" +
            $"{phoneNumberId}/register");

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", token);

        request.Content = JsonContent.Create(new
        {
            messaging_product = "whatsapp",
            pin
        });

        using var response =
            await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "WhatsApp phone registration failed. HTTP=" +
                (int)response.StatusCode,
                null,
                response.StatusCode);
        }

        return true;
    }
}
