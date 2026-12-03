
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace api_kiralama.Services;

public sealed class WhatsAppMessagingService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;
    private readonly WhatsAppAccountTokenService _tokenService;
    private readonly ILogger<WhatsAppMessagingService> _logger;

    public WhatsAppMessagingService(
        HttpClient http,
        IConfiguration configuration,
        WhatsAppAccountTokenService tokenService,
        ILogger<WhatsAppMessagingService> logger)
    {
        _http = http;
        _configuration = configuration;
        _tokenService = tokenService;
        _logger = logger;
    }

    public async Task<string> SendTextAsync(
        string phoneNumberId,
        string recipientWaId,
        string messageText,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(phoneNumberId) ||
            !phoneNumberId.All(char.IsAsciiDigit))
        {
            throw new ArgumentException(
                "Valid Phone Number ID is required.");
        }

        if (string.IsNullOrWhiteSpace(recipientWaId))
        {
            throw new ArgumentException(
                "Recipient WhatsApp ID is required.");
        }

        if (string.IsNullOrWhiteSpace(messageText))
        {
            throw new ArgumentException(
                "Message cannot be empty.");
        }

        if (messageText.Length > 4096)
        {
            throw new ArgumentException(
                "WhatsApp message exceeds 4096 characters.");
        }

        var version =
            _configuration["WhatsApp:GraphVersion"] ?? "v27.0";

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
        {
            throw new InvalidOperationException(
                "Invalid WhatsApp GraphVersion.");
        }

        // Her telefon numarasi kendi OAuth token'ini kullanir.
        var accessToken = await _tokenService.GetTokenAsync(
            phoneNumberId,
            ct);

        var url =
            $"https://graph.facebook.com/{version}/{phoneNumberId}/messages";

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            url);

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer",
                accessToken);

        request.Content = JsonContent.Create(new
        {
            messaging_product = "whatsapp",
            recipient_type = "individual",
            to = recipientWaId,
            type = "text",
            text = new
            {
                preview_url = false,
                body = messageText
            }
        });

        using var response = await _http.SendAsync(
            request,
            ct);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "WhatsApp send failed. PhoneNumberId={PhoneNumberId}, HTTP={Status}",
                phoneNumberId,
                (int)response.StatusCode);

            // Token, Authorization header veya Meta'nin
            // ham hata govdesini istemciye aktarma.
            throw new HttpRequestException(
                $"WhatsApp API returned HTTP {(int)response.StatusCode}",
                null,
                response.StatusCode);
        }

        await using var stream =
            await response.Content.ReadAsStreamAsync(ct);

        using var json = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: ct);

        var root = json.RootElement;

        if (!root.TryGetProperty(
                "messages",
                out var messages) ||
            messages.ValueKind != JsonValueKind.Array ||
            messages.GetArrayLength() == 0)
        {
            throw new InvalidOperationException(
                "Meta response has no messages.");
        }

        var firstMessage = messages[0];

        if (!firstMessage.TryGetProperty(
                "id",
                out var idElement) ||
            idElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                "Meta response has no message ID.");
        }

        var messageId = idElement.GetString();

        if (string.IsNullOrWhiteSpace(messageId))
        {
            throw new InvalidOperationException(
                "Meta response has an empty message ID.");
        }

        return messageId;
    }
}
