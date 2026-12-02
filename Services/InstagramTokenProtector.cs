namespace api_kiralama.Services;

using Microsoft.AspNetCore.DataProtection;

public class InstagramTokenProtector
{
    private readonly IDataProtector _protector;

    public InstagramTokenProtector(
        IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector(
            "Goksoft.Instagram.SUAT.v1");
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