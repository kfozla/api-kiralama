using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;

namespace api_kiralama.Controllers;

using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/instagram/oauth")]
public class InstagramOAuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly InstagramOAuthService _oauth;
    private readonly InstagramTokenProtector _protector;
    private readonly MetaPanel _config;
    private readonly ILogger<InstagramOAuthController> _logger;

    public InstagramOAuthController(
        AppDbContext db,
        InstagramOAuthService oauth,
        InstagramTokenProtector protector,
        MetaPanel config,
        ILogger<InstagramOAuthController> logger)
    {
        _db = db;
        _oauth = oauth;
        _protector = protector;
        _config = config;
        _logger = logger;
    }

    private static string HashState(string value)
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes(value));

        return Convert.ToHexString(bytes);
    }

    [Authorize]
    [HttpGet("start")]
    public async Task<IActionResult> Start()
    {
        var profil = await _config.Oku(HttpContext.RequestAborted);
        var giris = profil.Giris(false);
        if (!giris.Hazir) return Conflict(new { message = "Instagram OAuth ayarlarını tamamlayın." });
        var state = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));

        _db.InstagramOAuthStates.Add(
            new InstagramOAuthState
            {
                StateHash = HashState($"{profil.Surum}:{state}"),
                ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            });

        await _db.SaveChangesAsync();

        return Ok(new
        {
            authorizationUrl =
                _oauth.GetAuthorizationUrl(giris, state)
        });
    }

    [AllowAnonymous]
    [HttpGet("callback")]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        CancellationToken ct)
    {
        var profil = await _config.Oku(ct);
        var giris = profil.Giris(false);
        if (!giris.Hazir) return Conflict("Instagram OAuth ayarlarını kontrol edin.");
        var frontend = profil.FrontendUrl;

        string ResultUrl(string status) =>
            $"{frontend}/ayarlar?tab=entegrasyonlar&instagram={status}";

        if (string.IsNullOrWhiteSpace(state))
            return BadRequest("OAuth state eksik.");

        var now = DateTime.UtcNow;
        var hash = HashState($"{profil.Surum}:{state}");

        // State'i atomik olarak tek kullanimlik tuket.
        var affected = await _db.InstagramOAuthStates
            .Where(x =>
                x.StateHash == hash &&
                x.ConsumedAt == null &&
                x.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ConsumedAt, now), ct);

        if (affected != 1)
            return BadRequest("OAuth state gecersiz.");

        if (!string.IsNullOrEmpty(error) ||
            string.IsNullOrWhiteSpace(code))
        {
            return Redirect(ResultUrl("cancelled"));
        }

        try
        {
            // 1. Authorization code -> SUAT
            var result = await _oauth.ExchangeCodeAsync(
                giris, code.TrimEnd('#'), ct);

            // 2. Yetkili Instagram hesaplarini bul
            var accounts = await _oauth
                .GetInstagramAccountsAsync(
                    giris, result.AccessToken, ct);

            if (accounts.Count == 0)
            {
                _logger.LogWarning(
                    "OAuth token alindi fakat Instagram " +
                    "asset listesi bos.");

                return Redirect(
                    ResultUrl("assets-not-found"));
            }

            // 3. Her Instagram hesabini DB'ye kaydet
            foreach (var item in accounts)
            {
                var account = await _db.InstagramAccounts
                    .FirstOrDefaultAsync(
                        x => x.InstagramUserId == item.Id,
                        ct);

                if (account == null)
                {
                    account = new InstagramAccount
                    {
                        InstagramUserId = item.Id,
                        Username = item.Username,
                        IsActive = true
                    };

                    _db.InstagramAccounts.Add(account);
                }

                account.Username =
                    item.Username ?? account.Username;

                account.IsActive = true;

                account.AccessTokenEncrypted =
                    _protector.Encrypt(result.AccessToken);

                account.TokenUpdatedAt = DateTime.UtcNow;

                // Unified Login: Never-expiring SUAT
                account.TokenExpiresAt = null;
            }

            await _db.SaveChangesAsync(ct);

            return Redirect(ResultUrl("connected"));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Instagram OAuth failed. {ErrorType}", ex.GetType().Name);

            return Redirect(ResultUrl("failed"));
        }
    }
}