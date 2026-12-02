
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Hubs;
using api_kiralama.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class InstagramWebhookProcessor
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    private readonly IHubContext<OperationsHub> _hub;
    private readonly ILogger<InstagramWebhookProcessor> _logger;

    public InstagramWebhookProcessor(
        AppDbContext db,
        IConfiguration config,
        IHubContext<OperationsHub> hub,
        ILogger<InstagramWebhookProcessor> logger)
    {
        _db = db;
        _config = config;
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

        var configuredAccountId = _config["Instagram:AccountId"];

        if (string.IsNullOrWhiteSpace(configuredAccountId))
        {
            _logger.LogWarning(
                "Instagram:AccountId is not configured");
            return;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            var businessId = ReadString(entry, "id");

            if (businessId != configuredAccountId)
            {
                _logger.LogWarning(
                    "Ignoring webhook for unconfigured Instagram account");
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

                // Echo mesajlarda işletme hesabı gönderen taraftır.
                var direction = isEcho ? "Outbound" : "Inbound";

                var customerId = isEcho ? recipientId : senderId;

                if (customerId == businessId)
                    continue;

                // Yanlış hesaba ait bir eventi işlemeyelim.
                if (isEcho && senderId != businessId)
                    continue;

                if (!isEcho && recipientId != businessId)
                    continue;

                var exists = await _db.InstagramMessages
                    .AnyAsync(
                        x => x.MetaMessageId == metaMessageId,
                        ct);

                if (exists)
                    continue;

                var account = await _db.InstagramAccounts
                    .FirstOrDefaultAsync(
                        x => x.InstagramUserId == businessId &&
                             x.IsActive,
                        ct);

                if (account == null)
                {
                    _logger.LogWarning(
                        "Configured Instagram account is not registered in database");
                    continue;
                }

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
                    type = "text";
                else if (TryProperty(message, "attachments", out var attachments) &&
                         attachments.ValueKind == JsonValueKind.Array &&
                         attachments.GetArrayLength() > 0)
                {
                    type = ReadString(attachments[0], "type") ?? "attachment";

                    if (type.Length > 32)
                        type = "attachment";
                }
                else
                    type = "unknown";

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
                    conversation.LastMessageAtUtc = sentAtUtc;

                await _db.SaveChangesAsync(ct);

                _logger.LogInformation(
                    "Instagram message saved. ConversationId={ConversationId}, MessageId={MessageId}",
                    conversation.Id,
                    newMessage.Id);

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
                    // DB kaydını başarılı kabul ediyoruz.
                    // SignalR hatası webhook'un tekrar işlenmesine
                    // neden olmasın.
                    _logger.LogWarning(
                        ex,
                        "Instagram SignalR notification failed");
                }
            }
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
