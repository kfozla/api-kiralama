using api_kiralama.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/instagram/accounts")]
public class InstagramAccountsController : ControllerBase
{
    private readonly AppDbContext _db;

    public InstagramAccountsController(AppDbContext db)
    {
        _db = db;
    }

    // GET /api/instagram/accounts
    [HttpGet]
    public async Task<IActionResult> GetAccounts(
        CancellationToken ct)
    {
        var accounts = await _db.InstagramAccounts
            .AsNoTracking()
            .OrderByDescending(x => x.Id)
            .Select(x => new
            {
                x.Id,
                x.InstagramUserId,
                x.Username,
                x.IsActive,
                IsConnected = x.IsActive &&
                              x.AccessTokenEncrypted != null &&
                              x.AccessTokenEncrypted != "",
                x.TokenUpdatedAt,
                x.TokenExpiresAt
            })
            .ToListAsync(ct);

        return Ok(accounts);
    }

    // DELETE /api/instagram/accounts/{id}
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Disconnect(
        long id,
        CancellationToken ct)
    {
        var account = await _db.InstagramAccounts
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (account == null)
            return NotFound(new
            {
                message = "Instagram hesabı bulunamadı."
            });

        // Konusma ve mesaj gecmisini koruyoruz.
        // Yalnizca panelin erisimini kapatiyoruz.
        account.IsActive = false;
        account.AccessTokenEncrypted = null;
        account.TokenExpiresAt = null;
        account.TokenUpdatedAt = null;

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            message = "Instagram bağlantısı kesildi."
        });
    }
}