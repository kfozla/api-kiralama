
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace api_kiralama.Services;

public sealed class InstagramMessagingService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;
    private readonly ILogger<InstagramMessagingService> _logger;

    public InstagramMessagingService(
        HttpClient http,
        IConfiguration configuration,
        ILogger<InstagramMessagingService> logger)
    {
        _http = http;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<string> SendTextAsync(
        string instagramAccountId,
        string recipientInstagramId,
        string messageText,
        bool useHumanAgent = false,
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

        if (Encoding.UTF8.GetByteCount(messageText) > 1000)
            throw new ArgumentException(
                "Instagram message exceeds 1000 UTF-8 bytes.");

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
            throw new InvalidOperationException(
                "Invalid Instagram GraphVersion.");

        var url =
            $"https://graph.facebook.com/{version}/{instagramAccountId}/messages";

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            url);

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer",
                accessToken);

        if (useHumanAgent)
        {
            // Yalnızca yetkili insan temsilcisinin
            // 24 saat dışındaki destek yanıtları için.
            request.Content = JsonContent.Create(new
            {
                recipient = new
                {
                    id = recipientInstagramId
                },
                messaging_type = "MESSAGE_TAG",
                tag = "HUMAN_AGENT",
                message = new
                {
                    text = messageText
                }
            });
        }
        else
        {
            // Normal 24 saatlik mesajlaşma.
            request.Content = JsonContent.Create(new
            {
                recipient = new
                {
                    id = recipientInstagramId
                },
                messaging_type = "RESPONSE",
                message = new
                {
                    text = messageText
                }
            });
        }

        using var response =
            await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Instagram send failed. HTTP={Status}, HumanAgent={HumanAgent}",
                (int)response.StatusCode,
                useHumanAgent);

            // Meta hata gövdesini veya token'ı
            // doğrudan frontend'e aktarmıyoruz.
            throw new HttpRequestException(
                $"Instagram API returned HTTP {(int)response.StatusCode}",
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
                "message_id",
                out var idElement) ||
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
