
using api_kiralama.Data;
using api_kiralama.Models;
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

    public WhatsAppAccountsController(AppDbContext db)
    {
        _db = db;
    }

    // GET /api/whatsapp/accounts
    [HttpGet]
    public async Task<IActionResult> GetAccounts(
        CancellationToken ct)
    {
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
                IsConnected =
                    x.IsActive &&
                    x.AccessTokenEncrypted != null &&
                    x.AccessTokenEncrypted != "",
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
