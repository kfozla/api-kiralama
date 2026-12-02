namespace api_kiralama.Models;

public class InstagramMessage
{
    public long Id { get; set; }

    public long InstagramConversationId { get; set; }
    public InstagramConversation Conversation { get; set; } = null!;

    public string? MetaMessageId { get; set; }
    public string? EchoMetaMessageId { get; set; }

    // Inbound / Outbound
    public string Direction { get; set; } = "Inbound";

    // text / image / video / audio / attachment
    public string Type { get; set; } = "text";

    public string? Text { get; set; }

    // received / sent / pending / failed
    public string DeliveryStatus { get; set; } = "received";

    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
}