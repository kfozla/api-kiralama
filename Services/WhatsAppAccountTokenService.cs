using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class WhatsAppAccountTokenService
{
    private readonly AppDbContext _db;
    private readonly WhatsAppTokenProtector _protector;
    private readonly IConfiguration _configuration;

    public WhatsAppAccountTokenService(
        AppDbContext db,
        WhatsAppTokenProtector protector,
        IConfiguration configuration)
    {
        _db = db;
        _protector = protector;
        _configuration = configuration;
    }

   
    public async Task<string> GetTokenAsync(
        string phoneNumberId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(phoneNumberId))
            throw new ArgumentException(
                "PhoneNumberId is required.");

        var account = await _db.WhatsAppAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.PhoneNumberId == phoneNumberId &&
                     x.IsActive,
                ct);

        if (account == null)
            throw new InvalidOperationException(
                "WhatsApp account not found or inactive.");

        // Once OAuth ile baglanan hesabin token'ini kullan.
        if (!string.IsNullOrWhiteSpace(
                account.AccessTokenEncrypted))
        {
            if (account.TokenExpiresAt.HasValue &&
                account.TokenExpiresAt.Value <= DateTime.UtcNow)
            {
                throw new InvalidOperationException(
                    "WhatsApp token has expired.");
            }

            return _protector.Decrypt(
                account.AccessTokenEncrypted);
        }

        // Gecici geriye donuk uyumluluk:
        // yalnizca belirlenmis eski test numarasi.
        var legacyPhoneNumberId =
            _configuration["WhatsApp:LegacyPhoneNumberId"];

        if (!string.IsNullOrWhiteSpace(legacyPhoneNumberId) &&
            phoneNumberId == legacyPhoneNumberId)
        {
            var legacyToken =
                _configuration["WhatsApp:AccessToken"];

            if (!string.IsNullOrWhiteSpace(legacyToken))
                return legacyToken;
        }

        throw new InvalidOperationException(
            "WhatsApp account must be connected via OAuth.");
    }

}