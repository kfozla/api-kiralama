
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace api_kiralama.Services;

public sealed class WhatsAppMessagingService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public WhatsAppMessagingService(
        HttpClient http,
        IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    public async Task<string> SendTextAsync(
        string phoneNumberId,
        string recipientWaId,
        string messageText,
        CancellationToken ct = default)
    {
        var accessToken =
            _configuration["WhatsApp:AccessToken"];

        var version =
            _configuration["WhatsApp:GraphVersion"] ?? "v27.0";

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException(
                "WhatsApp AccessToken is not configured.");

        if (string.IsNullOrWhiteSpace(phoneNumberId))
            throw new ArgumentException(
                "Phone Number ID is required.");

        if (string.IsNullOrWhiteSpace(recipientWaId))
            throw new ArgumentException(
                "Recipient WhatsApp ID is required.");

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

        using var response =
            await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            // Meta'nın hata gövdesini istemciye dökmüyoruz.
            // Hataların detaylı, güvenli loglamasını
            // sonraki aşamada ekleyebiliriz.
            throw new HttpRequestException(
                $"WhatsApp API returned HTTP {(int)response.StatusCode}");
        }

        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct),
            cancellationToken: ct);

        var root = json.RootElement;

        if (!root.TryGetProperty("messages", out var messages)
            || messages.ValueKind != JsonValueKind.Array
            || messages.GetArrayLength() == 0)
        {
            throw new InvalidOperationException(
                "Meta response has no messages.");
        }

        var messageId =
            messages[0].GetProperty("id").GetString();

        if (string.IsNullOrWhiteSpace(messageId))
            throw new InvalidOperationException(
                "Meta response has no message ID.");

        return messageId;
    }
}
