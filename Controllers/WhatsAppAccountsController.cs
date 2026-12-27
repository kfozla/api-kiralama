
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/whatsapp/accounts")]
public sealed class WhatsAppAccountsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly MetaPanel _panel;
    private readonly WhatsAppAccountHealthService _health;
    private readonly WhatsAppPhoneRegistrationService _registration;

    public WhatsAppAccountsController(
        AppDbContext db,
        WhatsAppAccountHealthService health,
        WhatsAppPhoneRegistrationService registration, MetaPanel panel)
    {
        _db = db;
        _health = health;
        _registration = registration;
        _panel = panel;
    }
    // GET /api/whatsapp/accounts/1/health
    [HttpGet("{id:long}/health")]
    public async Task<IActionResult> Health(
        long id,
        CancellationToken ct)
    {
        var result = await _health.CheckAsync(id, ct);

        if (result == null)
            return NotFound();

        return Ok(result);
    }
    public sealed record RegisterPhoneRequest(string Pin);

// POST /api/whatsapp/accounts/1/register
    [HttpPost("{id:long}/register")]
    public async Task<IActionResult> RegisterPhone(
        long id,
        [FromBody] RegisterPhoneRequest request,
        CancellationToken ct)
    {
        if (!User.IsInRole("Admin"))
            return Forbid();

        if (request == null ||
            !System.Text.RegularExpressions.Regex.IsMatch(
                request.Pin ?? "", @"^\d{6}$"))
        {
            return BadRequest(new
            {
                error = "Valid 6-digit PIN is required."
            });
        }

        var account = await _db.WhatsAppAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == id && x.IsActive, ct);

        if (account == null)
            return NotFound();

        if (string.IsNullOrWhiteSpace(
                account.AccessTokenEncrypted))
        {
            return Conflict(new
            {
                error = "OAuth connection required."
            });
        }

        try
        {
            await _registration.RegisterAsync(
                account.PhoneNumberId,
                request.Pin!,
                ct);

            return Ok(new
            {
                registered = true,
                message = "Phone registration accepted."
            });
        }
        catch (HttpRequestException)
        {
            return StatusCode(502, new
            {
                error = "Meta phone registration failed."
            });
        }
    }

    // GET /api/whatsapp/accounts
    [HttpGet]
    public async Task<IActionResult> GetAccounts(
        CancellationToken ct)
    {
        var profil = await _panel.Oku(ct);
        var manuelId = profil.Manuel(profil.PhoneNumberId) ? profil.PhoneNumberId : null;
        var accounts = await _db.WhatsAppAccounts
            .AsNoTracking()
            .OrderByDescending(x => x.Id)
            .Select(x => new
            {
                x.Id,
                x.PhoneNumberId,
                x.WabaId,
                x.DisplayPhoneNumber,
                x.IsActive,
                IsConnected = x.IsActive && (x.AccessTokenEncrypted != null && x.AccessTokenEncrypted != ""
                    ? x.TokenExpiresAt == null || x.TokenExpiresAt > DateTime.UtcNow
                    : x.PhoneNumberId == manuelId),
                IsManual = x.IsActive && x.PhoneNumberId == manuelId &&
                    (x.AccessTokenEncrypted == null || x.AccessTokenEncrypted == ""),
                x.TokenUpdatedAt,
                x.TokenExpiresAt
            })
            .ToListAsync(ct);

        return Ok(accounts);
    }

    // DELETE /api/whatsapp/accounts/{id}
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Disconnect(
        long id,
        CancellationToken ct)
    {
        var account = await _db.WhatsAppAccounts
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (account == null)
        {
            return NotFound(new
            {
                error = "WhatsApp account not found."
            });
        }

        if (string.IsNullOrEmpty(account.AccessTokenEncrypted) &&
            (await _panel.Oku(ct)).Manuel(account.PhoneNumberId))
            return Conflict(new { error = "Manuel bağlantıyı Meta ayarlarından kaldırın." });

        // Konusma ve mesajlari silmiyoruz.
        account.IsActive = false;
        account.AccessTokenEncrypted = null;
        account.TokenUpdatedAt = null;
        account.TokenExpiresAt = null;

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            message = "WhatsApp connection disconnected."
        });
    }
}
