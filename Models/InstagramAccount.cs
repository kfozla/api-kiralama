namespace api_kiralama.Models;

public class InstagramAccount
{
    public long Id { get; set; }

    // Meta Instagram Professional Account ID
    public string InstagramUserId { get; set; } = null!;

    public string? Username { get; set; }
    
    public string? AccessTokenEncrypted { get; set; }

    public DateTime? TokenUpdatedAt { get; set; }

    public DateTime? TokenExpiresAt { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<InstagramConversation> Conversations { get; set; } = new();
}