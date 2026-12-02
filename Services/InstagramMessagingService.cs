
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace api_kiralama.Services;

public sealed class InstagramMessagingService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public InstagramMessagingService(
        HttpClient http,
        IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    public async Task<string> SendTextAsync(
        string instagramAccountId,
        string recipientInstagramId,
        string messageText,
        CancellationToken ct = default)
    {
        var accessToken =
            _configuration["Instagram:AccessToken"];

        var version =
            _configuration["Instagram:GraphVersion"] ?? "v27.0";

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException(
                "Instagram AccessToken is not configured.");

        if (string.IsNullOrWhiteSpace(instagramAccountId))
            throw new ArgumentException(
                "Instagram Account ID is required.");

        if (string.IsNullOrWhiteSpace(recipientInstagramId))
            throw new ArgumentException(
                "Recipient Instagram ID is required.");

        if (string.IsNullOrWhiteSpace(messageText))
            throw new ArgumentException(
                "Message cannot be empty.");

        if (System.Text.Encoding.UTF8.GetByteCount(messageText) > 1000)
            throw new ArgumentException(
                "Instagram message exceeds 1000 UTF-8 bytes.");

        var url =
            $"https://graph.facebook.com/{version}/{instagramAccountId}/messages";

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            url);

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer",
                accessToken);

        request.Content = JsonContent.Create(new
        {
            recipient = new
            {
                id = recipientInstagramId
            },
            message = new
            {
                text = messageText
            }
        });

        using var response =
            await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            // API hata gövdesinde hassas bilgiler olabileceği için
            // istemciye dökmüyoruz.
            throw new HttpRequestException(
                $"Instagram API returned HTTP {(int)response.StatusCode}");
        }

        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct),
            cancellationToken: ct);

        var root = json.RootElement;

        if (!root.TryGetProperty("message_id", out var idElement) ||
            idElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                "Meta response has no message_id.");
        }

        var messageId = idElement.GetString();

        if (string.IsNullOrWhiteSpace(messageId))
            throw new InvalidOperationException(
                "Meta response has an empty message_id.");

        return messageId;
    }
}
