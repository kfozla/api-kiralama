
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Hubs;
using api_kiralama.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace api_kiralama.Services;

public sealed class InstagramWebhookProcessor
{
    private readonly AppDbContext _db;
    private readonly IHubContext<OperationsHub> _hub;
    private readonly ILogger<InstagramWebhookProcessor> _logger;
    private readonly InstagramProfileService _profiles;

    public InstagramWebhookProcessor(
        AppDbContext db,
        IHubContext<OperationsHub> hub,
        InstagramProfileService profiles,
        ILogger<InstagramWebhookProcessor> logger)
    {
        _db = db;
        _hub = hub;
        _profiles = profiles;
        _logger = logger;
    }

    public async Task ProcessAsync(
        byte[] payload,
        CancellationToken ct)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;

        if (ReadString(root, "object") != "instagram")
            return;

        if (!TryProperty(root, "entry", out var entries) ||
            entries.ValueKind != JsonValueKind.Array)
            return;

        foreach (var entry in entries.EnumerateArray())
        {
            var businessId = ReadString(entry, "id");

            if (string.IsNullOrWhiteSpace(businessId))
                continue;

            // Instagram hesabını DB'den bul.
            var account = await _db.InstagramAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.InstagramUserId == businessId &&
                         x.IsActive,
                    ct);

            if (account == null)
            {
                _logger.LogWarning(
                    "Unknown or inactive Instagram account: {AccountId}",
                    businessId);

                continue;
            }

            if (!TryProperty(entry, "messaging", out var events) ||
                events.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var ev in events.EnumerateArray())
            {
                if (!TryProperty(ev, "message", out var message) ||
                    message.ValueKind != JsonValueKind.Object)
                    continue;

                var senderId = ReadNestedId(ev, "sender");
                var recipientId = ReadNestedId(ev, "recipient");
                var webhookMessageId = ReadString(message, "mid");

                if (string.IsNullOrWhiteSpace(senderId) ||
                    string.IsNullOrWhiteSpace(recipientId) ||
                    string.IsNullOrWhiteSpace(webhookMessageId))
                    continue;

                var isEcho = ReadBool(message, "is_echo");

                var direction = isEcho
                    ? "Outbound"
                    : "Inbound";

                var customerId = isEcho
                    ? recipientId
                    : senderId;

                if (customerId == businessId)
                    continue;

                if (isEcho && senderId != businessId)
                    continue;

                if (!isEcho && recipientId != businessId)
                    continue;

                // Meta aynı webhook event'ini tekrar gönderebilir.
                // API ID ve Echo ID ayrı kontrol ediliyor.
                var alreadyProcessed = await _db.InstagramMessages
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.MetaMessageId == webhookMessageId ||
                             x.EchoMetaMessageId == webhookMessageId,
                        ct);

                if (alreadyProcessed)
                    continue;

                var conversation = await _db.InstagramConversations
                    .FirstOrDefaultAsync(
                        x => x.InstagramAccountId == account.Id &&
                             x.CustomerInstagramId == customerId,
                        ct);

                var timestamp = ReadInt64(ev, "timestamp");
                var sentAtUtc = ParseTimestamp(timestamp);

                if (conversation == null)
                {
                    conversation = new InstagramConversation
                    {
                        InstagramAccountId = account.Id,
                        CustomerInstagramId = customerId,
                        LastMessageAtUtc = sentAtUtc
                    };

                    _db.InstagramConversations.Add(conversation);
                }

                var text = ReadString(message, "text");

                string type;

                if (!string.IsNullOrEmpty(text))
                {
                    type = "text";
                }
                else if (
                    TryProperty(message, "attachments", out var attachments) &&
                    attachments.ValueKind == JsonValueKind.Array &&
                    attachments.GetArrayLength() > 0)
                {
                    type = ReadString(attachments[0], "type")
                           ?? "attachment";

                    if (type.Length > 32)
                        type = "attachment";
                }
                else
                {
                    type = "unknown";
                }

                // =========================================
                // OUTBOUND ECHO EŞLEŞTİRME
                // =========================================

                if (isEcho &&
                    type == "text" &&
                    !string.IsNullOrEmpty(text) &&
                    conversation.Id != 0)
                {
                    var fromTime = sentAtUtc.AddSeconds(-60);
                    var toTime = sentAtUtc.AddSeconds(60);

                    // Yalnızca panelden gönderilmiş,
                    // henüz echo ile eşleşmemiş kayıtları ara.
                    var candidates = await _db.InstagramMessages
                        .AsNoTracking()
                        .Where(x =>
                            x.InstagramConversationId == conversation.Id &&
                            x.Direction == "Outbound" &&
                            x.Type == "text" &&
                            x.Text == text &&
                            x.EchoMetaMessageId == null &&
                            (x.DeliveryStatus == "pending" ||
                             x.DeliveryStatus == "accepted") &&
                            x.SentAtUtc >= fromTime &&
                            x.SentAtUtc <= toTime)
                        .OrderByDescending(x => x.SentAtUtc)
                        .Take(2)
                        .Select(x => x.Id)
                        .ToListAsync(ct);

                    // Birden fazla olası kayıt varsa
                    // yanlış mesajı birleştirmiyoruz.
                    if (candidates.Count == 1)
                    {
                        var existingId = candidates[0];

                        try
                        {
                            // Atomik güncelleme:
                            // Başka webhook aynı kaydı eşleştirmişse
                            // ikinci güncelleme yapılmaz.
                            var updated = await _db.InstagramMessages
                                .Where(x =>
                                    x.Id == existingId &&
                                    x.EchoMetaMessageId == null &&
                                    (x.DeliveryStatus == "pending" ||
                                     x.DeliveryStatus == "accepted"))
                                .ExecuteUpdateAsync(setters => setters
                                    .SetProperty(
                                        x => x.EchoMetaMessageId,
                                        webhookMessageId)
                                    .SetProperty(
                                        x => x.DeliveryStatus,
                                        "sent"),
                                    ct);

                            if (updated == 1)
                            {
                                // Conversation zamanı DB'de
                                // atomik olarak güncelleniyor.
                                await _db.InstagramConversations
                                    .Where(x =>
                                        x.Id == conversation.Id &&
                                        x.LastMessageAtUtc < sentAtUtc)
                                    .ExecuteUpdateAsync(
                                        setters => setters.SetProperty(
                                            x => x.LastMessageAtUtc,
                                            sentAtUtc),
                                        ct);

                                _logger.LogInformation(
                                    "Instagram echo matched existing outbound. MessageId={MessageId}",
                                    existingId);

                                await NotifyAsync(
                                    conversation.Id,
                                    existingId,
                                    ct);

                                continue;
                            }
                        }
                        catch (MySqlException ex)
                            when (ex.Number == 1062)
                        {
                            // Echo ID başka bir işlemde
                            // zaten kullanılmış olabilir.
                            var duplicate = await _db.InstagramMessages
                                .AsNoTracking()
                                .AnyAsync(
                                    x => x.EchoMetaMessageId ==
                                         webhookMessageId,
                                    ct);

                            if (duplicate)
                                continue;

                            throw;
                        }
                    }
                }

                // =========================================
                // YENİ MESAJ
                // =========================================

                // Outbound echo için webhook ID'sini ayrı
                // alanda saklıyoruz.
                // Inbound için MetaMessageId kullanılıyor.
                var newMessage = new InstagramMessage
                {
                    Conversation = conversation,

                    MetaMessageId = isEcho
                        ? null
                        : webhookMessageId,

                    EchoMetaMessageId = isEcho
                        ? webhookMessageId
                        : null,

                    Direction = direction,
                    Type = type,
                    Text = text,

                    DeliveryStatus = isEcho
                        ? "sent"
                        : "received",

                    SentAtUtc = sentAtUtc
                };

                _db.InstagramMessages.Add(newMessage);

                if (conversation.LastMessageAtUtc < sentAtUtc)
                    conversation.LastMessageAtUtc = sentAtUtc;

                try
                {
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex)
                    when (IsDuplicateKey(ex))
                {
                    // Retry / eşzamanlı webhook teslimi.
                    _db.ChangeTracker.Clear();

                    var duplicate = await _db.InstagramMessages
                        .AsNoTracking()
                        .AnyAsync(
                            x => x.MetaMessageId == webhookMessageId ||
                                 x.EchoMetaMessageId == webhookMessageId,
                            ct);

                    if (duplicate)
                    {
                        _logger.LogInformation(
                            "Duplicate Instagram message ignored.");
                        continue;
                    }

                    // Farklı bir UNIQUE index çakışması:
                    // Örn. aynı müşteri için conversation
                    // eşzamanlı oluşturulmuş olabilir.
                    throw;
                }

                _logger.LogInformation(
                    "Instagram message saved. ConversationId={ConversationId}, MessageId={MessageId}",
                    conversation.Id,
                    newMessage.Id);

// Profil sorgusu, mesaj DB'ye kaydedildikten sonra.
                if (!isEcho)
                {
                    await _profiles.SyncAsync(
                        conversation.Id,
                        ct: ct);
                }

                await NotifyAsync(
                    conversation.Id,
                    newMessage.Id,
                    ct);
            }
        }
    }

    private async Task NotifyAsync(
        long conversationId,
        long messageId,
        CancellationToken ct)
    {
        try
        {
            await _hub.Clients.All.SendAsync(
                "InstagramChanged",
                new
                {
                    conversationId,
                    messageId
                },
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            // Mesaj DB'de kayıtlı.
            // SignalR hatası webhook'u başarısız yapmamalı.
            _logger.LogWarning(
                ex,
                "Instagram SignalR notification failed");
        }
    }

    private static bool IsDuplicateKey(DbUpdateException ex)
    {
        return ex.InnerException is MySqlException
        {
            Number: 1062
        };
    }

    private static DateTime ParseTimestamp(long? timestamp)
    {
        if (!timestamp.HasValue)
            return DateTime.UtcNow;

        try
        {
            return DateTimeOffset
                .FromUnixTimeMilliseconds(timestamp.Value)
                .UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.UtcNow;
        }
    }

    private static bool TryProperty(
        JsonElement element,
        string name,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out value))
            return true;

        value = default;
        return false;
    }

    private static string? ReadString(
        JsonElement element,
        string name)
    {
        if (!TryProperty(element, name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static string? ReadNestedId(
        JsonElement element,
        string property)
    {
        return TryProperty(element, property, out var obj)
            ? ReadString(obj, "id")
            : null;
    }

    private static bool ReadBool(
        JsonElement element,
        string name)
    {
        return TryProperty(element, name, out var value) &&
               value.ValueKind == JsonValueKind.True;
    }

    private static long? ReadInt64(
        JsonElement element,
        string name)
    {
        if (!TryProperty(element, name, out var value))
            return null;

        if (value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number))
            return number;

        if (value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), out var parsed))
            return parsed;

        return null;
    }
}
