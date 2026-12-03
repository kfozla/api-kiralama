using Microsoft.AspNetCore.DataProtection;

namespace api_kiralama.Services;

public sealed class WhatsAppTokenProtector
{
    private readonly IDataProtector _protector;

    public WhatsAppTokenProtector(
        IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector(
            "Goksoft.WhatsApp.SUAT.v1");
    }

    public string Encrypt(string token)
    {
        return _protector.Protect(token);
    }

    public string Decrypt(string encryptedToken)
    {
        return _protector.Unprotect(encryptedToken);
    }
}