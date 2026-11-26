namespace api_kiralama.Models;

public class WhatsAppAccount
{
    public long Id { get; set; }
    public string PhoneNumberId { get; set; } = string.Empty;
    public string? WabaId { get; set; }
    public string? DisplayPhoneNumber { get; set; }
    public bool IsActive { get; set; } = true;
    // Do not store plaintext access tokens here. Use a secrets store / encrypted credentials.
}
