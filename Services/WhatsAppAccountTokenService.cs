using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class WhatsAppAccountTokenService
{
    private readonly AppDbContext _db;
    private readonly WhatsAppTokenProtector _protector;
    private readonly MetaPanel _configuration;

    public WhatsAppAccountTokenService(
        AppDbContext db,
        WhatsAppTokenProtector protector,
        MetaPanel configuration)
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

        // Sadece etkin ve numarası birebir eşleşen, OAuth tokenı olmayan hesap.
        var profil = await _configuration.Oku(ct);
        if (profil.Manuel(phoneNumberId)) return profil.ManuelToken;

        throw new InvalidOperationException(
            "WhatsApp account must be connected via OAuth.");
    }

}