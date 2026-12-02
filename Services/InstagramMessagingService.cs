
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
    private readonly InstagramAccountTokenService _tokenService;
    private readonly ILogger<InstagramMessagingService> _logger;

    public InstagramMessagingService(
        HttpClient http,
        IConfiguration configuration,
        InstagramAccountTokenService tokenService,
        ILogger<InstagramMessagingService> logger)
    {
        _http = http;
        _configuration = configuration;
        _tokenService = tokenService;
        _logger = logger;
    }

    public async Task<string> SendTextAsync(
        string instagramAccountId,
        string recipientInstagramId,
        string messageText,
        bool useHumanAgent = false,
        CancellationToken ct = default)
    {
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

        var version =
            _configuration["Instagram:GraphVersion"] ?? "v27.0";

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
            throw new InvalidOperationException(
                "Invalid Instagram GraphVersion.");

        // OAuth ile kaydedilen hesaba ozel SUAT
        var accessToken = await _tokenService.GetTokenAsync(
            instagramAccountId,
            ct);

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
            // Yalnizca yetkili insan temsilcisinin
            // uygun destek yanitlari icin.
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
            // Normal mesajlasma penceresi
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
                "Instagram send failed. AccountId={AccountId}, HTTP={Status}, HumanAgent={HumanAgent}",
                instagramAccountId,
                (int)response.StatusCode,
                useHumanAgent);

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
