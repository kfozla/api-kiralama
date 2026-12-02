namespace api_kiralama.Models;

public class InstagramConversation
{
    public long Id { get; set; }

    public long InstagramAccountId { get; set; }
    public InstagramAccount InstagramAccount { get; set; } = null!;

    // Instagram-scoped müşteri ID
    public string CustomerInstagramId { get; set; } = null!;

    public string? CustomerName { get; set; }

    public DateTime LastMessageAtUtc { get; set; }

    public List<InstagramMessage> Messages { get; set; } = new();
}