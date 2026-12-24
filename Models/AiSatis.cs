using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

public sealed class AiSatisAyar
{
    public int Id { get; set; }
    public string Ayarlar { get; set; } = "{}";
    public DateTime DegisimUtc { get; set; }
}

[Index(nameof(Durum), nameof(OlusturmaUtc))]
[Index(nameof(WhatsAppMessageId), IsUnique = true)]
[Index(nameof(InstagramMessageId), IsUnique = true)]
public sealed class AiGorev
{
    public long Id { get; set; }
    public long? WhatsAppMessageId { get; set; }
    public WhatsAppMessage? WhatsAppMessage { get; set; }
    public long? InstagramMessageId { get; set; }
    public InstagramMessage? InstagramMessage { get; set; }
    public DateTime OlusturmaUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(30)] public string Durum { get; set; } = "Yeni";
    public long? CevapId { get; set; }
    public int? TeklifId { get; set; }
    public int? RezervasyonId { get; set; }
    [MaxLength(60)] public string? Hata { get; set; }
    public int Token { get; set; }
}

public sealed class AiSohbet
{
    [Key, MaxLength(50)] public string Anahtar { get; set; } = "";
    public string Bellek { get; set; } = "{}";
    public bool Manuel { get; set; }
    [MaxLength(60)] public string? Sebep { get; set; }
    public string? Oneri { get; set; }
    public DateTime GuncellemeUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DevirUtc { get; set; }
    [ConcurrencyCheck] public Guid Surum { get; set; } = Guid.NewGuid();
}
