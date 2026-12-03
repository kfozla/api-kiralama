namespace api_kiralama.Models;

public class WhatsAppOAuthState
{
    public long Id { get; set; }

    public string StateHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    public DateTime? ConsumedAt { get; set; }
}