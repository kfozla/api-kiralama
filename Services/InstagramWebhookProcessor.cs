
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

    public InstagramWebhookProcessor(
        AppDbContext db,
        IHubContext<OperationsHub> hub,
        ILogger<InstagramWebhookProcessor> logger)
    {
        _db = db;
        _hub = hub;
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

            // Hesabı doğrudan MySQL'den bul.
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
                var metaMessageId = ReadString(message, "mid");

                if (string.IsNullOrWhiteSpace(senderId) ||
                    string.IsNullOrWhiteSpace(recipientId) ||
                    string.IsNullOrWhiteSpace(metaMessageId))
                    continue;

                bool isEcho = ReadBool(message, "is_echo");

                var direction = isEcho
                    ? "Outbound"
                    : "Inbound";

                var customerId = isEcho
                    ? recipientId
                    : senderId;

                if (customerId == businessId)
                    continue;

                // Event'in doğru hesaba ait olduğunu doğrula.
                if (isEcho && senderId != businessId)
                    continue;

                if (!isEcho && recipientId != businessId)
                    continue;

                // İlk duplicate kontrolü.
                var exists = await _db.InstagramMessages
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.MetaMessageId == metaMessageId,
                        ct);

                if (exists)
                    continue;

                // Konuşmayı bul.
                var conversation = await _db.InstagramConversations
                    .FirstOrDefaultAsync(
                        x => x.InstagramAccountId == account.Id &&
                             x.CustomerInstagramId == customerId,
                        ct);

                if (conversation == null)
                {
                    conversation = new InstagramConversation
                    {
                        InstagramAccountId = account.Id,
                        CustomerInstagramId = customerId,
                        LastMessageAtUtc = DateTime.UtcNow
                    };

                    _db.InstagramConversations.Add(conversation);
                }

                // Meta timestamp Unix milliseconds.
                var timestamp = ReadInt64(ev, "timestamp");

                DateTime sentAtUtc;

                try
                {
                    sentAtUtc = timestamp.HasValue
                        ? DateTimeOffset
                            .FromUnixTimeMilliseconds(timestamp.Value)
                            .UtcDateTime
                        : DateTime.UtcNow;
                }
                catch (ArgumentOutOfRangeException)
                {
                    sentAtUtc = DateTime.UtcNow;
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

                var newMessage = new InstagramMessage
                {
                    Conversation = conversation,
                    MetaMessageId = metaMessageId,
                    Direction = direction,
                    Type = type,
                    Text = text,
                    DeliveryStatus = isEcho ? "sent" : "received",
                    SentAtUtc = sentAtUtc
                };

                _db.InstagramMessages.Add(newMessage);

                if (conversation.LastMessageAtUtc < sentAtUtc)
                {
                    conversation.LastMessageAtUtc = sentAtUtc;
                }

                try
                {
                    // Önce MySQL'e kaydet.
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex)
                    when (IsDuplicateKey(ex))
                {
                    // Aynı MetaMessageId başka bir işlem tarafından
                    // kaydedilmiş olabilir.
                    //
                    // Başarısız SaveChanges sonrasında tracked
                    // entity'leri temizliyoruz.
                    _db.ChangeTracker.Clear();

                    var alreadySaved = await _db.InstagramMessages
                        .AsNoTracking()
                        .AnyAsync(
                            x => x.MetaMessageId == metaMessageId,
                            ct);

                    if (alreadySaved)
                    {
                        _logger.LogInformation(
                            "Duplicate Instagram message ignored. MetaMessageId={MetaMessageId}",
                            metaMessageId);

                        continue;
                    }

                    // UNIQUE hatası başka bir index'ten gelmişse
                    // gerçek hatayı gizleme.
                    throw;
                }

                _logger.LogInformation(
                    "Instagram message saved. ConversationId={ConversationId}, MessageId={MessageId}",
                    conversation.Id,
                    newMessage.Id);

                // DB kaydından sonra SignalR bildirimi.
                try
                {
                    await _hub.Clients.All.SendAsync(
                        "InstagramChanged",
                        new
                        {
                            conversationId = conversation.Id,
                            messageId = newMessage.Id
                        },
                        cancellationToken: ct);
                }
                catch (Exception ex)
                {
                    // SignalR başarısız olsa da mesaj DB'ye
                    // kaydedildi. Webhook'u yeniden işlettirmiyoruz.
                    _logger.LogWarning(
                        ex,
                        "Instagram SignalR notification failed");
                }
            }
        }
    }

    private static bool IsDuplicateKey(DbUpdateException ex)
    {
        return ex.InnerException is MySqlException
        {
            Number: 1062
        };
    }

    private static bool TryProperty(
        JsonElement element,
        string name,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out value))
        {
            return true;
        }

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
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
