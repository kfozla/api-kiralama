
using System.Security.Cryptography;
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
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/whatsapp/oauth")]
public sealed class WhatsAppOAuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly MetaPanel _panel;
    private readonly WhatsAppOAuthService _oauth;
    private readonly WhatsAppTokenProtector _protector;
    private readonly ILogger<WhatsAppOAuthController> _logger;

    public WhatsAppOAuthController(
        AppDbContext db, MetaPanel panel,
        WhatsAppOAuthService oauth,
        WhatsAppTokenProtector protector,
        ILogger<WhatsAppOAuthController> logger)
    {
        _db = db;
        _panel = panel;
        _oauth = oauth;
        _protector = protector;
        _logger = logger;
    }

    private static string HashState(string state)
    {
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(state));

        return Convert.ToHexString(hash);
    }

    public sealed record CompleteSignupRequest(
        string State,
        string Code,
        string WabaId,
        string PhoneNumberId
    );

    // GET /api/whatsapp/oauth/start
    [HttpGet("start")]
    public async Task<IActionResult> Start(
        CancellationToken ct)
    {
        var profil = await _panel.Oku(ct);
        var giris = profil.Giris(true);
        if (!giris.Hazir) return Ok(new { enabled = false });
        var state = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));

        _db.WhatsAppOAuthStates.Add(
            new WhatsAppOAuthState
            {
                StateHash = HashState($"{profil.Surum}:{state}"),
                ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            });

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            state,
            enabled = true, appId = giris.AppId,
            configId = giris.ConfigId, graphVersion = giris.Version
        });
    }

    // POST /api/whatsapp/oauth/complete
    [HttpPost("complete")]
    public async Task<IActionResult> Complete(
        [FromBody] CompleteSignupRequest request,
        CancellationToken ct)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.State) ||
            string.IsNullOrWhiteSpace(request.Code) ||
            string.IsNullOrWhiteSpace(request.WabaId) ||
            string.IsNullOrWhiteSpace(request.PhoneNumberId))
        {
            return BadRequest(new
            {
                error = "Missing signup information."
            });
        }

        if (!request.WabaId.All(char.IsAsciiDigit) ||
            !request.PhoneNumberId.All(char.IsAsciiDigit))
        {
            return BadRequest(new
            {
                error = "Invalid WhatsApp asset IDs."
            });
        }

        var profil = await _panel.Oku(ct);
        var giris = profil.Giris(true);
        if (!giris.Hazir) return Conflict(new { error = "WhatsApp OAuth girişi kapalı." });
        var hash = HashState($"{profil.Surum}:{request.State}");

        // Tek kullanimlik state dogrulamasi
        var affected = await _db.WhatsAppOAuthStates
            .Where(x =>
                x.StateHash == hash &&
                x.ConsumedAt == null &&
                x.ExpiresAt > DateTime.UtcNow)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    x => x.ConsumedAt,
                    DateTime.UtcNow),
                ct);

        if (affected != 1)
        {
            return BadRequest(new
            {
                error = "Invalid or expired OAuth state."
            });
        }

        try
        {
            // 1. Code -> SUAT
            var token = await _oauth.ExchangeCodeAsync(
                giris, request.Code, ct);

            // 2. Token ile WABA'nin telefonlarini getir
            var phones = await _oauth.GetPhoneNumbersAsync(
                giris, request.WabaId,
                token.AccessToken,
                ct);

            // 3. Istekle gelen PhoneNumberId gercekten
            // bu WABA'ya mi ait?
            var phone = phones.FirstOrDefault(
                x => x.PhoneNumberId == request.PhoneNumberId);

            if (phone == null)
            {
                return BadRequest(new
                {
                    error =
                        "Phone number does not belong to the authorized WABA."
                });
            }

            // 4. WABA webhook aboneligi
            await _oauth.SubscribeAppAsync(
                giris, request.WabaId,
                token.AccessToken,
                ct);

            // 5. Mevcut kaydi bul, yoksa olustur
            var account = await _db.WhatsAppAccounts
                .FirstOrDefaultAsync(
                    x => x.PhoneNumberId == request.PhoneNumberId,
                    ct);

            if (account == null)
            {
                account = new WhatsAppAccount
                {
                    PhoneNumberId = phone.PhoneNumberId
                };

                _db.WhatsAppAccounts.Add(account);
            }

            account.WabaId = request.WabaId;
            account.DisplayPhoneNumber =
                phone.DisplayPhoneNumber;

            account.IsActive = true;

            account.AccessTokenEncrypted =
                _protector.Encrypt(token.AccessToken);

            account.TokenUpdatedAt = DateTime.UtcNow;

            // Config'de Never-expiring SUAT secili.
            account.TokenExpiresAt = null;

            await _db.SaveChangesAsync(ct);

            _logger.LogInformation(
                "WhatsApp account connected. AccountId={AccountId}",
                account.Id);

            return Ok(new
            {
                connected = true,
                accountId = account.Id,
                account.PhoneNumberId,
                account.WabaId,
                account.DisplayPhoneNumber,
                requiresRegistrationCheck = true
            });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                "WhatsApp Embedded Signup Graph API failed. {Status}", ex.StatusCode);

            return StatusCode(502, new
            {
                error =
                    "WhatsApp authorization could not be completed."
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "WhatsApp Embedded Signup failed. {ErrorType}", ex.GetType().Name);

            return StatusCode(500, new
            {
                error = "WhatsApp connection failed."
            });
        }
    }
}
