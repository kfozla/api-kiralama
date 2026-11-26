namespace api_kiralama.Models;

public class WhatsAppConversation
{
    public long Id { get; set; }
    public long WhatsAppAccountId { get; set; }
    public WhatsAppAccount WhatsAppAccount { get; set; } = null!;
    public string CustomerWaId { get; set; } = string.Empty;
    public string? CustomerName { get; set; }
    public DateTime LastMessageAtUtc { get; set; }
    public List<WhatsAppMessage> Messages { get; set; } = new();
}
