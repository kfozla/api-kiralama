
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class InstagramProfileService
{
    private readonly HttpClient _http;
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    private readonly InstagramAccountTokenService _tokenService;
    private readonly ILogger<InstagramProfileService> _logger;

    public InstagramProfileService(
        HttpClient http,
        AppDbContext db,
        IConfiguration config,
        InstagramAccountTokenService tokenService,
        ILogger<InstagramProfileService> logger)
    {
        _http = http;
        _db = db;
        _config = config;
        _tokenService = tokenService;
        _logger = logger;
    }

    public async Task<bool> SyncAsync(
        long conversationId,
        bool force = false,
        CancellationToken ct = default)
    {
        var conversation = await _db.InstagramConversations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == conversationId,
                ct);

        if (conversation == null)
            return false;

        var now = DateTime.UtcNow;

        // Profil zaten guncelse tekrar Meta'ya gitme.
        if (!force &&
            conversation.ProfileLastSyncedAtUtc.HasValue &&
            conversation.ProfileLastSyncedAtUtc.Value >
                now.AddHours(-24) &&
            !string.IsNullOrWhiteSpace(
                conversation.CustomerUsername))
        {
            return true;
        }

        var version =
            _config["Instagram:GraphVersion"] ?? "v27.0";

        if (!Regex.IsMatch(version, @"^v\d+\.\d+$"))
        {
            _logger.LogError(
                "Invalid Instagram GraphVersion.");
            return false;
        }

        var customerId = conversation.CustomerInstagramId;

        if (string.IsNullOrWhiteSpace(customerId) ||
            !customerId.All(char.IsAsciiDigit))
        {
            _logger.LogWarning(
                "Invalid Instagram customer ID. ConversationId={Id}",
                conversationId);
            return false;
        }

        // Conversation.InstagramAccountId'in
        // InstagramAccounts.Id FK'si oldugu varsayiliyor.
        var businessInstagramId = await _db.InstagramAccounts
            .AsNoTracking()
            .Where(x => x.Id == conversation.InstagramAccountId)
            .Select(x => x.InstagramUserId)
            .FirstOrDefaultAsync(ct);

        if (string.IsNullOrWhiteSpace(businessInstagramId))
        {
            _logger.LogWarning(
                "Instagram business account not found. ConversationId={Id}",
                conversationId);
            return false;
        }

        var url =
            $"https://graph.facebook.com/{version}/{customerId}" +
            "?fields=id,username,name,profile_pic";

        // Profil istegi webhook'u uzun sure bekletmesin.
        using var timeoutCts =
            CancellationTokenSource.CreateLinkedTokenSource(ct);

        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            // OAuth ile kaydedilen business SUAT token'i.
            var accessToken = await _tokenService.GetTokenAsync(
                businessInstagramId,
                timeoutCts.Token);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                url);

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    accessToken);

            using var response = await _http.SendAsync(
                request,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Instagram profile request failed. HTTP={Status}, ConversationId={Id}",
                    (int)response.StatusCode,
                    conversationId);
                return false;
            }

            await using var stream =
                await response.Content.ReadAsStreamAsync(
                    timeoutCts.Token);

            using var json = await JsonDocument.ParseAsync(
                stream,
                cancellationToken: timeoutCts.Token);

            var root = json.RootElement;

            var returnedId = ReadString(root, "id");

            // Yanlis kullanicinin profilini kaydetme.
            if (returnedId != customerId)
            {
                _logger.LogWarning(
                    "Instagram profile ID mismatch. ConversationId={Id}",
                    conversationId);
                return false;
            }

            var username = ReadString(root, "username");
            var name = ReadString(root, "name");
            var profilePic = ReadString(root, "profile_pic");

            if (string.IsNullOrWhiteSpace(username) &&
                string.IsNullOrWhiteSpace(name))
            {
                _logger.LogWarning(
                    "Instagram profile has no username or name. ConversationId={Id}",
                    conversationId);
                return false;
            }

            username = Limit(username, 150);
            name = Limit(name, 200);
            profilePic = Limit(profilePic, 2048);

            // Profil fotografi yalnizca HTTPS olmali.
            if (!string.IsNullOrWhiteSpace(profilePic) &&
                (!Uri.TryCreate(
                    profilePic,
                    UriKind.Absolute,
                    out var photoUri) ||
                 photoUri.Scheme != Uri.UriSchemeHttps))
            {
                profilePic = null;
            }

            await _db.InstagramConversations
                .Where(x => x.Id == conversationId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            x => x.CustomerName,
                            name ?? username)
                        .SetProperty(
                            x => x.CustomerUsername,
                            username)
                        .SetProperty(
                            x => x.CustomerProfilePictureUrl,
                            profilePic)
                        .SetProperty(
                            x => x.ProfileLastSyncedAtUtc,
                            now),
                    ct);

            _logger.LogInformation(
                "Instagram profile synced. ConversationId={Id}",
                conversationId);

            return true;
        }
        catch (OperationCanceledException)
            when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Instagram profile request timed out. ConversationId={Id}",
                conversationId);
            return false;
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Profil hatasi webhook mesaj kaydini bozmasin.
            _logger.LogWarning(
                ex,
                "Instagram profile sync failed. ConversationId={Id}",
                conversationId);
            return false;
        }
    }

    private static string? ReadString(
        JsonElement element,
        string key)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(key, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static string? Limit(
        string? value,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.Trim();

        return value.Length > maxLength
            ? value[..maxLength]
            : value;
    }
}
