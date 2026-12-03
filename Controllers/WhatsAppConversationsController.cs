
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;



namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/whatsapp/conversations")]
public sealed class WhatsAppConversationsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly WhatsAppMessagingService _messaging;
    private readonly ILogger<WhatsAppConversationsController> _logger;
    private readonly IConfiguration _configuration;

    public WhatsAppConversationsController(
        AppDbContext db,
        WhatsAppMessagingService messaging,
        ILogger<WhatsAppConversationsController> logger,
        IConfiguration configuration)
    {
        _db = db;
        _messaging = messaging;
        _logger = logger;
        _configuration = configuration;
    }

    // GET /api/whatsapp/conversations
   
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

        var query = _db.Set<WhatsAppConversation>()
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
                x.WhatsAppAccountId,
                x.CustomerWaId,
                x.CustomerName,
                x.LastMessageAtUtc,

                LastMessage = _db.Set<WhatsAppMessage>()
                    .Where(m => m.WhatsAppConversationId == x.Id)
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

        var exists = await _db
            .Set<WhatsAppConversation>()
            .AnyAsync(x => x.Id == id, ct);

        if (!exists)
            return NotFound("Conversation not found.");

        var query = _db.Set<WhatsAppMessage>()
            .AsNoTracking()
            .Where(x => x.WhatsAppConversationId == id);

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

        // DESC sonucunun en eski kaydı cursor olacak.
        var oldest = items.LastOrDefault();

        // Frontend'e kronolojik sırayla gönder.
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


    public sealed record SendMessageRequest(string Text);

    // POST /api/whatsapp/conversations/1/messages
    [HttpPost("{id:long}/messages")]
    public async Task<IActionResult> SendMessage(
        long id,
        [FromBody] SendMessageRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
            return BadRequest("Message cannot be empty.");

        var text = request.Text.Trim();

        if (text.Length > 4096)
            return BadRequest("Message is too long.");

        var conversation = await _db
            .Set<WhatsAppConversation>()
            .Include(x => x.WhatsAppAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (conversation == null)
            return NotFound("Conversation not found.");

        if (!conversation.WhatsAppAccount.IsActive)
            return Conflict("WhatsApp account is inactive.");
        
        var account = conversation.WhatsAppAccount;

        var hasOAuthToken =
            !string.IsNullOrWhiteSpace(
                account.AccessTokenEncrypted);

        var isLegacyAccount =
            account.PhoneNumberId ==
            _configuration["WhatsApp:LegacyPhoneNumberId"];

        if (!hasOAuthToken && !isLegacyAccount)
        {
            return Conflict(new
            {
                error = "WhatsApp account is not connected.",
                detail = "Connect your WhatsApp account in Settings."
            });
        }

        // Serbest metin için son gelen müşteri mesajı
        // üzerinden 24 saatlik pencereyi kontrol ediyoruz.
        var lastInboundAt = await _db
            .Set<WhatsAppMessage>()
            .Where(x =>
                x.WhatsAppConversationId == id &&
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
                detail = "Use an approved WhatsApp template."
            });
        }

        // Mesajı göndermeden önce pending olarak kaydediyoruz.
        var message = new WhatsAppMessage
        {
            WhatsAppConversationId = conversation.Id,
            MetaMessageId = null, // YENİ
            Direction = "Outbound",
            Type = "text",
            Text = text,
            SentAtUtc = DateTime.UtcNow,
            DeliveryStatus = "pending"
        };

        _db.Set<WhatsAppMessage>().Add(message);
        await _db.SaveChangesAsync(ct);

        try
        {
            var metaMessageId = await _messaging.SendTextAsync(
                phoneNumberId: conversation.WhatsAppAccount.PhoneNumberId,
                recipientWaId: conversation.CustomerWaId,
                messageText: text,
                ct: ct);

            message.MetaMessageId = metaMessageId;
            message.DeliveryStatus = "accepted";

            await _db.SaveChangesAsync(ct);

            return Ok(new
            {
                message.Id,
                message.MetaMessageId,
                message.Direction,
                message.Text,
                message.DeliveryStatus,
                message.SentAtUtc
            });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                ex,
                "WhatsApp send API failed for conversation {Id}",
                id);

            message.DeliveryStatus = "failed";
            await _db.SaveChangesAsync(CancellationToken.None);

            return StatusCode(502, new
            {
                error = "WhatsApp message could not be sent."
            });
        }
        catch (Exception ex)
        {
            // Timeout veya belirsiz bir ağ hatasında Meta
            // mesajı almış olabilir. Otomatik tekrar gönderme.
            _logger.LogError(
                ex,
                "WhatsApp send result is uncertain for conversation {Id}",
                id);

            message.DeliveryStatus = "unknown";
            await _db.SaveChangesAsync(CancellationToken.None);

            return StatusCode(502, new
            {
                error = "WhatsApp send result is uncertain."
            });
        }
    }
}
