
using System.Text;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/instagram/conversations")]
public sealed class InstagramConversationsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly InstagramMessagingService _messaging;
    private readonly ILogger<InstagramConversationsController> _logger;

    public InstagramConversationsController(
        AppDbContext db,
        InstagramMessagingService messaging,
        ILogger<InstagramConversationsController> logger)
    {
        _db = db;
        _messaging = messaging;
        _logger = logger;
    }

    // =========================================
    // GET CONVERSATIONS
    // =========================================

    [HttpGet]
    public async Task<IActionResult> GetConversations(
        [FromQuery] int limit = 30,
        [FromQuery] DateTime? beforeAt = null,
        [FromQuery] long? beforeId = null,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);

        if (beforeAt.HasValue != beforeId.HasValue)
            return BadRequest("Invalid pagination cursor.");

        var query = _db.Set<InstagramConversation>()
            .AsNoTracking()
            .AsQueryable();

        if (beforeAt.HasValue && beforeId.HasValue)
        {
            query = query.Where(x =>
                x.LastMessageAtUtc < beforeAt.Value ||
                (
                    x.LastMessageAtUtc == beforeAt.Value &&
                    x.Id < beforeId.Value
                ));
        }

        var rows = await query
            .OrderByDescending(x => x.LastMessageAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(limit + 1)
            .Select(x => new
            {
                x.Id,
                x.InstagramAccountId,
                x.CustomerInstagramId,
                x.CustomerName,
                x.CustomerUsername,
                x.CustomerProfilePictureUrl,
                x.LastMessageAtUtc,

                LastMessage = _db.Set<InstagramMessage>()
                    .Where(m => m.InstagramConversationId == x.Id)
                    .OrderByDescending(m => m.SentAtUtc)
                    .ThenByDescending(m => m.Id)
                    .Select(m => m.Text)
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        bool hasMore = rows.Count > limit;

        var items = rows.Take(limit).ToList();
        var last = items.LastOrDefault();

        return Ok(new
        {
            items,
            hasMore,
            nextCursor = hasMore && last != null
                ? new
                {
                    beforeAt = last.LastMessageAtUtc,
                    beforeId = last.Id
                }
                : null
        });
    }

    // =========================================
    // GET MESSAGES
    // =========================================

    [HttpGet("{id:long}/messages")]
    public async Task<IActionResult> GetMessages(
        long id,
        [FromQuery] int limit = 30,
        [FromQuery] DateTime? beforeAt = null,
        [FromQuery] long? beforeId = null,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);

        if (beforeAt.HasValue != beforeId.HasValue)
            return BadRequest("Invalid pagination cursor.");

        var exists = await _db.Set<InstagramConversation>()
            .AnyAsync(x => x.Id == id, ct);

        if (!exists)
            return NotFound("Conversation not found.");

        var query = _db.Set<InstagramMessage>()
            .AsNoTracking()
            .Where(x => x.InstagramConversationId == id);

        if (beforeAt.HasValue && beforeId.HasValue)
        {
            query = query.Where(x =>
                x.SentAtUtc < beforeAt.Value ||
                (
                    x.SentAtUtc == beforeAt.Value &&
                    x.Id < beforeId.Value
                ));
        }

        var rows = await query
            .OrderByDescending(x => x.SentAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(limit + 1)
            .Select(x => new
            {
                x.Id,
                x.MetaMessageId,
                x.EchoMetaMessageId,
                x.Direction,
                x.Type,
                x.Text,
                x.DeliveryStatus,
                x.SentAtUtc
            })
            .ToListAsync(ct);

        bool hasMore = rows.Count > limit;

        var items = rows.Take(limit).ToList();

        // DESC sonucunun en eski kaydı cursor.
        var oldest = items.LastOrDefault();

        // Frontend'e kronolojik sırayla dön.
        items.Reverse();

        return Ok(new
        {
            items,
            hasMore,
            nextCursor = hasMore && oldest != null
                ? new
                {
                    beforeAt = oldest.SentAtUtc,
                    beforeId = oldest.Id
                }
                : null
        });
    }

    // =========================================
    // SEND MESSAGE
    // =========================================

    public sealed record InstagramSendMessageRequest(string Text);

    [HttpPost("{id:long}/messages")]
    public async Task<IActionResult> SendMessage(
        long id,
        [FromBody] InstagramSendMessageRequest request,
        CancellationToken ct)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.Text))
        {
            return BadRequest("Message cannot be empty.");
        }

        var text = request.Text.Trim();

        if (Encoding.UTF8.GetByteCount(text) > 1000)
        {
            return BadRequest(
                "Instagram message exceeds 1000 UTF-8 bytes.");
        }

        var conversation = await _db.InstagramConversations
            .AsNoTracking()
            .Include(x => x.InstagramAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (conversation == null)
            return NotFound("Conversation not found.");

        if (!conversation.InstagramAccount.IsActive)
            return Conflict("Instagram account is inactive.");

        // Serbest mesajlaşma için 24 saatlik pencere.
        var lastInboundAt = await _db.InstagramMessages
            .Where(x =>
                x.InstagramConversationId == id &&
                x.Direction == "Inbound")
            .MaxAsync(
                x => (DateTime?)x.SentAtUtc,
                ct);

        
// Müşteri hiç mesaj atmadıysa normal DM başlatamayız.
        if (lastInboundAt == null)
        {
            return Conflict(new
            {
                error = "Customer has not initiated a conversation."
            });
        }

        var elapsed = DateTime.UtcNow - lastInboundAt.Value;

        if (elapsed < TimeSpan.Zero)
        {
            return Conflict(new
            {
                error = "Invalid customer messaging timestamp."
            });
        }

        bool useHumanAgent = false;

        if (elapsed < TimeSpan.FromHours(24))
        {
            // Standart mesajlaşma.
            useHumanAgent = false;
        }
        else if (elapsed < TimeSpan.FromDays(7))
        {
            // Meta'da Human Agent erişimi onaylanmış olmalı.
            // Ayrıca mesaj gerçek bir insan tarafından yazılmalı.
            var humanAgentEnabled =
                string.Equals(
                    HttpContext.RequestServices
                        .GetRequiredService<IConfiguration>()
                        ["Instagram:HumanAgentEnabled"],
                    "true",
                    StringComparison.OrdinalIgnoreCase);

            if (!humanAgentEnabled)
            {
                return Conflict(new
                {
                    error = "Human Agent messaging is not enabled.",
                    detail = "Meta Human Agent access must be approved first."
                });
            }

            useHumanAgent = true;
        }
        else
        {
            return Conflict(new
            {
                error = "Customer service window is closed.",
                detail = "Last inbound message is older than 7 days."
            });
        }


        // Meta gönderimi başlamadan önce pending kaydı.
        var message = new InstagramMessage
        {
            InstagramConversationId = conversation.Id,
            MetaMessageId = null,
            EchoMetaMessageId = null,
            Direction = "Outbound",
            Type = "text",
            Text = text,
            SentAtUtc = DateTime.UtcNow,
            DeliveryStatus = "pending"
        };

        _db.InstagramMessages.Add(message);
        await _db.SaveChangesAsync(ct);

        string metaMessageId;

        try
        {
            metaMessageId = await _messaging.SendTextAsync(
                instagramAccountId:
                conversation.InstagramAccount.InstagramUserId,
                recipientInstagramId:
                conversation.CustomerInstagramId,
                messageText: text,
                useHumanAgent: useHumanAgent,
                ct: ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                ex,
                "Instagram send HTTP error for conversation {Id}",
                id);

            // Meta'nın mesajı alıp almadığı her
            // HTTP/ağ hatasında kesin olmayabilir.
            await UpdateFailedSendStatusAsync(
                message.Id,
                "unknown");

            return StatusCode(502, new
            {
                error = "Instagram message send result is uncertain."
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Instagram send result uncertain for conversation {Id}",
                id);

            await UpdateFailedSendStatusAsync(
                message.Id,
                "unknown");

            return StatusCode(502, new
            {
                error = "Instagram send result is uncertain."
            });
        }

        // =========================================
        // META GÖNDERİMİ KABUL ETTİ
        // =========================================

        try
        {
            // Atomik UPDATE:
            // Echo önce gelmiş ve status='sent'
            // olmuşsa bu durum korunuyor.
            //
            // EF ChangeTracker yerine ExecuteUpdate
            // kullanıyoruz; webhook farklı DbContext'te
            // aynı satırı güncellemiş olabilir.
            var updated = await _db.InstagramMessages
                .Where(x => x.Id == message.Id)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            x => x.MetaMessageId,
                            metaMessageId)
                        .SetProperty(
                            x => x.DeliveryStatus,
                            x => x.DeliveryStatus == "sent"
                                ? "sent"
                                : "accepted"),
                    ct);

            if (updated != 1)
            {
                throw new InvalidOperationException(
                    "Pending Instagram message was not found.");
            }

            // Conversation son mesaj zamanını ilerlet.
            await _db.InstagramConversations
                .Where(x =>
                    x.Id == conversation.Id &&
                    x.LastMessageAtUtc < message.SentAtUtc)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        x => x.LastMessageAtUtc,
                        message.SentAtUtc),
                    ct);

            // Güncel durumu DB'den oku.
            var savedMessage = await _db.InstagramMessages
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.Id == message.Id,
                    ct);

            if (savedMessage == null)
            {
                throw new InvalidOperationException(
                    "Instagram message was not found after update.");
            }

            return Ok(ToMessageResponse(savedMessage));
        }
        catch (Exception ex)
        {
            // Meta mesajı kabul etti. Gönderimi
            // tekrar denemek duplicate oluşturabilir.
            _logger.LogError(
                ex,
                "Instagram message accepted, but DB update failed. ConversationId={Id}",
                id);

            return StatusCode(500, new
            {
                error = "Instagram message accepted but synchronization failed.",
                retrySend = false
            });
        }
    }
    
// POST /api/instagram/conversations/sync-profiles
    [HttpPost("sync-profiles")]
    public async Task<IActionResult> SyncProfiles(
        [FromServices] InstagramProfileService profiles,
        [FromQuery] int limit = 20,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 20);

        var ids = await _db.InstagramConversations
            .AsNoTracking()
            .Where(x =>
                x.ProfileLastSyncedAtUtc == null ||
                x.ProfileLastSyncedAtUtc < DateTime.UtcNow.AddHours(-24))
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .Take(limit)
            .ToListAsync(ct);

        var success = 0;
        var failed = 0;

        foreach (var conversationId in ids)
        {
            var synced = await profiles.SyncAsync(
                conversationId,
                ct: ct);

            if (synced)
                success++;
            else
                failed++;
        }

        return Ok(new
        {
            processed = ids.Count,
            success,
            failed
        });
    }


    private async Task UpdateFailedSendStatusAsync(
        long messageId,
        string status)
    {
        try
        {
            // Webhook çoktan 'sent' yapmışsa
            // durumu geriye düşürmüyoruz.
            await _db.InstagramMessages
                .Where(x =>
                    x.Id == messageId &&
                    x.DeliveryStatus == "pending")
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        x => x.DeliveryStatus,
                        status),
                    CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Could not update Instagram message status. MessageId={Id}",
                messageId);
        }
    }

    private static object ToMessageResponse(
        InstagramMessage message)
    {
        return new
        {
            message.Id,
            message.MetaMessageId,
            message.EchoMetaMessageId,
            message.Direction,
            message.Type,
            message.Text,
            message.DeliveryStatus,
            message.SentAtUtc
        };
    }
}
