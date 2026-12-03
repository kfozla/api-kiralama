namespace api_kiralama.Models;

public class WhatsAppAccount
{
    public long Id { get; set; }

    public string PhoneNumberId { get; set; } = string.Empty;

    public string? WabaId { get; set; }

    public string? DisplayPhoneNumber { get; set; }

    public bool IsActive { get; set; } = true;

    // Embedded Signup ile alinan SUAT
    public string? AccessTokenEncrypted { get; set; }

    public DateTime? TokenUpdatedAt { get; set; }

    public DateTime? TokenExpiresAt { get; set; }
}