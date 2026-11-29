namespace api_kiralama.Models;

public class WhatsAppMessage
{
    public long Id { get; set; }
    public long WhatsAppConversationId { get; set; }
    public WhatsAppConversation Conversation { get; set; } = null!;
    public string? MetaMessageId { get; set; } = string.Empty;
    public string Direction { get; set; } = "Inbound";
    public string Type { get; set; } = "text";
    public string? Text { get; set; }
    public string? MediaId { get; set; }
    public string? DeliveryStatus { get; set; }
    public DateTime SentAtUtc { get; set; }
}
