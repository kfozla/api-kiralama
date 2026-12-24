using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using api_kiralama.Models;
using Microsoft.AspNetCore.SignalR;
using api_kiralama.Hubs;

namespace api_kiralama.Services;

public sealed class WhatsAppWebhookProcessor<TDbContext>(
    TDbContext db,
    ILogger<WhatsAppWebhookProcessor<TDbContext>> logger,
    IHubContext<OperationsHub> hubContext)
    where TDbContext : DbContext
{
    public async Task ProcessAsync(string rawBody, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(rawBody);
        bool hasChanges = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var root = document.RootElement;
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array) return;

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) continue;
            foreach (var change in changes.EnumerateArray())
            {
                if (!change.TryGetProperty("value", out var value)) continue;
                var phoneNumberId = StringAt(value, "metadata", "phone_number_id");
                if (string.IsNullOrWhiteSpace(phoneNumberId)) continue;
                var account = await db.Set<WhatsAppAccount>().SingleOrDefaultAsync(x => x.PhoneNumberId == phoneNumberId && x.IsActive, ct);
                if (account is null)
                {
                    logger.LogWarning("Unknown WhatsApp phone number id {PhoneNumberId}", phoneNumberId);
                    continue;
                }

                if (value.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                {
                    foreach (var message in messages.EnumerateArray())
                    {
                        var externalId = StringAt(message, "id");
                        var waId = StringAt(message, "from");
                        if (string.IsNullOrEmpty(externalId) || string.IsNullOrEmpty(waId)) continue;
                        if (!seen.Add(externalId)) continue;
                        if (await db.Set<WhatsAppMessage>().AnyAsync(x => x.MetaMessageId == externalId, ct)) continue;

                        var customerName = FindContactName(value, waId);
                        var conversation = db.Set<WhatsAppConversation>().Local.FirstOrDefault(x =>
                            x.WhatsAppAccountId == account.Id && x.CustomerWaId == waId)
                            ?? await db.Set<WhatsAppConversation>()
                            .SingleOrDefaultAsync(x => x.WhatsAppAccountId == account.Id && x.CustomerWaId == waId, ct);
                        if (conversation is null)
                        {
                            conversation = new WhatsAppConversation { WhatsAppAccountId = account.Id, CustomerWaId = waId };
                            db.Set<WhatsAppConversation>().Add(conversation);
                        }

                        var eventTime = ParseUnixTimestamp(StringAt(message, "timestamp"));
                        conversation.CustomerName = customerName ?? conversation.CustomerName;
                        if (eventTime > conversation.LastMessageAtUtc) conversation.LastMessageAtUtc = eventTime;
                        var type = StringAt(message, "type") ?? "unknown";
                        db.Set<WhatsAppMessage>().Add(new WhatsAppMessage
                        {
                            Conversation = conversation,
                            MetaMessageId = externalId,
                            Direction = "Inbound",
                            Type = type,
                            Text = type == "text" ? StringAt(message, "text", "body") : null,
                            MediaId = type switch
                            {
                                "image" or "video" or "audio" or "document" or "sticker" => StringAt(message, type, "id"),
                                _ => null
                            },
                            SentAtUtc = eventTime
                        });
                        hasChanges = true;
                    }
                }

                if (value.TryGetProperty("statuses", out var statuses) && statuses.ValueKind == JsonValueKind.Array)
                {
                    foreach (var status in statuses.EnumerateArray())
                    {
                        var externalId = StringAt(status, "id");
                        var deliveryStatus = StringAt(status, "status");
                        if (externalId is null || deliveryStatus is null) continue;
                        var stored = await db.Set<WhatsAppMessage>().SingleOrDefaultAsync(x => x.MetaMessageId == externalId, ct);
                        if (stored is not null &&
                            stored.DeliveryStatus != deliveryStatus)
                        {
                            stored.DeliveryStatus = deliveryStatus;
                            hasChanges = true;
                        }
                    }
                }
            }
        }
        // Unique indexes also protect against duplicate inserts from concurrent webhook deliveries.
        // For scale, use a durable queue + individual event transactions + retry logic.
        
        if (hasChanges)
        {
            // Önce MySQL transaction'ı tamamlanıyor.
            await db.SaveChangesAsync(ct);

            try
            {
                // MVP: Bu API kurulumundaki yetkili panel bağlantılarına
                // yalnızca yenileme sinyali gönderiyoruz.
                await hubContext.Clients.All.SendAsync(
                    "WhatsAppChanged",
                    cancellationToken: ct);

                logger.LogInformation(
                    "WhatsApp change notification sent via SignalR");
            }
            catch (Exception ex)
            {
                // SignalR bildirimi başarısız olsa bile
                // MySQL'e kaydedilmiş mesajı yeniden işlemiyoruz.
                logger.LogWarning(
                    ex,
                    "WhatsApp was saved, but SignalR notification failed");
            }
        }

    }

    private static string? FindContactName(JsonElement value, string waId)
    {
        if (!value.TryGetProperty("contacts", out var contacts) || contacts.ValueKind != JsonValueKind.Array) return null;
        foreach (var contact in contacts.EnumerateArray())
            if (StringAt(contact, "wa_id") == waId) return StringAt(contact, "profile", "name");
        return null;
    }

    private static string? StringAt(JsonElement element, params string[] path)
    {
        foreach (var field in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(field, out element)) return null;
        }
        return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
    }

    private static DateTime ParseUnixTimestamp(string? value) =>
        long.TryParse(value, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
            : DateTime.UtcNow;
}
