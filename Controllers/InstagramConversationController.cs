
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

    // GET /api/instagram/conversations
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

    // GET /api/instagram/conversations/{id}/messages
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
                x.Direction,
                x.Type,
                x.Text,
                x.DeliveryStatus,
                x.SentAtUtc
            })
            .ToListAsync(ct);

        bool hasMore = rows.Count > limit;

        var items = rows.Take(limit).ToList();

        // DESC listesindeki en eski kayıt cursor olacak.
        var oldest = items.LastOrDefault();

        // Frontend'e kronolojik sırada gönder.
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

    public sealed record InstagramSendMessageRequest(string Text);
    
    // POST /api/instagram/conversations/{id}/messages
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

        var conversation = await _db
            .Set<InstagramConversation>()
            .Include(x => x.InstagramAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (conversation == null)
            return NotFound("Conversation not found.");

        if (!conversation.InstagramAccount.IsActive)
            return Conflict("Instagram account is inactive.");

        // Standart serbest mesajlaşma penceresi:
        // Son gelen müşteri mesajından itibaren 24 saat.
        var lastInboundAt = await _db
            .Set<InstagramMessage>()
            .Where(x =>
                x.InstagramConversationId == id &&
                x.Direction == "Inbound")
            .MaxAsync(
                x => (DateTime?)x.SentAtUtc,
                ct);

        if (lastInboundAt == null ||
            lastInboundAt.Value <= DateTime.UtcNow.AddHours(-24))
        {
            return Conflict(new
            {
                error = "Customer service window is closed.",
                detail =
                    "Instagram standard messaging window is 24 hours."
            });
        }

        // Meta'ya göndermeden önce pending kaydı oluştur.
        var message = new InstagramMessage
        {
            InstagramConversationId = conversation.Id,
            MetaMessageId = null,
            Direction = "Outbound",
            Type = "text",
            Text = text,
            SentAtUtc = DateTime.UtcNow,
            DeliveryStatus = "pending"
        };

        _db.Set<InstagramMessage>().Add(message);
        await _db.SaveChangesAsync(ct);

        try
        {
            var metaMessageId = await _messaging.SendTextAsync(
                instagramAccountId:
                    conversation.InstagramAccount.InstagramUserId,
                recipientInstagramId:
                    conversation.CustomerInstagramId,
                messageText: text,
                ct: ct);

            message.MetaMessageId = metaMessageId;
            message.DeliveryStatus = "accepted";

            if (conversation.LastMessageAtUtc < message.SentAtUtc)
            {
                conversation.LastMessageAtUtc = message.SentAtUtc;
            }

            await _db.SaveChangesAsync(ct);

            return Ok(new
            {
                message.Id,
                message.MetaMessageId,
                message.Direction,
                message.Type,
                message.Text,
                message.DeliveryStatus,
                message.SentAtUtc
            });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                ex,
                "Instagram send API failed for conversation {Id}",
                id);

            message.DeliveryStatus = "failed";

            await SaveFailureStatusAsync();

            return StatusCode(502, new
            {
                error = "Instagram message could not be sent."
            });
        }
        catch (Exception ex)
        {
            // Meta mesajı almış olabilir.
            // Otomatik tekrar gönderme yapmıyoruz.
            _logger.LogError(
                ex,
                "Instagram send result is uncertain for conversation {Id}",
                id);

            message.DeliveryStatus = "unknown";

            await SaveFailureStatusAsync();

            return StatusCode(502, new
            {
                error = "Instagram send result is uncertain."
            });
        }

        async Task SaveFailureStatusAsync()
        {
            try
            {
                await _db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception saveEx)
            {
                _logger.LogError(
                    saveEx,
                    "Could not persist Instagram message status for conversation {Id}",
                    id);
            }
        }
    }
}
