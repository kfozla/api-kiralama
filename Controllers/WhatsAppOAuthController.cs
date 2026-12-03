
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
[Route("api/whatsapp/oauth")]
public sealed class WhatsAppOAuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly WhatsAppOAuthService _oauth;
    private readonly WhatsAppTokenProtector _protector;
    private readonly ILogger<WhatsAppOAuthController> _logger;

    public WhatsAppOAuthController(
        AppDbContext db,
        WhatsAppOAuthService oauth,
        WhatsAppTokenProtector protector,
        ILogger<WhatsAppOAuthController> logger)
    {
        _db = db;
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
        var state = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));

        _db.WhatsAppOAuthStates.Add(
            new WhatsAppOAuthState
            {
                StateHash = HashState(state),
                ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            });

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            state,
            appId = _oauth.GetAppId(),
            configId = _oauth.GetConfigId()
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

        // Tek kullanimlik state dogrulamasi
        var affected = await _db.WhatsAppOAuthStates
            .Where(x =>
                x.StateHash == HashState(request.State) &&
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
                request.Code, ct);

            // 2. Token ile WABA'nin telefonlarini getir
            var phones = await _oauth.GetPhoneNumbersAsync(
                request.WabaId,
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
                request.WabaId,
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
                ex,
                "WhatsApp Embedded Signup Graph API failed.");

            return StatusCode(502, new
            {
                error =
                    "WhatsApp authorization could not be completed."
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "WhatsApp Embedded Signup failed.");

            return StatusCode(500, new
            {
                error = "WhatsApp connection failed."
            });
        }
    }
}
