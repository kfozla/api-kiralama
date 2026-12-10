namespace api_kiralama.Models;

public class SabitGider
{
    public int Id { get; set; }

    public string Ad { get; set; } = string.Empty;

    public string Kategori { get; set; } = string.Empty;

    public string? Aciklama { get; set; }

    // Ayin ilk gunu: 2026-12-01
    public DateOnly BaslangicAyi { get; set; }

    // Exclusive: Bu aydan itibaren hesaplanmaz.
    public DateOnly? BitisAyi { get; set; }

    public ICollection<SabitGiderTutarGecmisi> TutarGecmisi
    { get; set; } = new List<SabitGiderTutarGecmisi>();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}