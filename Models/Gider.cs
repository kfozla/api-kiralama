namespace api_kiralama.Models;

public class Gider
{
    public int Id { get; set; }

    public string Ad { get; set; } = string.Empty;

    public decimal Tutar { get; set; }

    public DateOnly Tarih { get; set; }

    public string Kategori { get; set; } = string.Empty;

    public string? Aciklama { get; set; }

    // Bir villaya ozel giderse secilir.
    public int? EmlakId { get; set; }

    public Emlak? Emlak { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
}