using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class InstagramAccountTokenService
{
    private readonly AppDbContext _db;
    private readonly InstagramTokenProtector _protector;

    public InstagramAccountTokenService(
        AppDbContext db,
        InstagramTokenProtector protector)
    {
        _db = db;
        _protector = protector;
    }

    public async Task<string> GetTokenAsync(
        string instagramAccountId,
        CancellationToken ct = default)
    {
        var account = await _db.InstagramAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.InstagramUserId == instagramAccountId &&
                     x.IsActive,
                ct);

        if (account == null)
            throw new InvalidOperationException(
                "Instagram account not found.");

        if (string.IsNullOrWhiteSpace(
                account.AccessTokenEncrypted))
        {
            throw new InvalidOperationException(
                "Instagram account is not connected via OAuth.");
        }

        if (account.TokenExpiresAt.HasValue &&
            account.TokenExpiresAt.Value <= DateTime.UtcNow)
        {
            throw new InvalidOperationException(
                "Instagram access token has expired.");
        }

        return _protector.Decrypt(
            account.AccessTokenEncrypted);
    }
}