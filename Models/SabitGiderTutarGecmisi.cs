namespace api_kiralama.Models;

public class SabitGiderTutarGecmisi
{
    public int Id { get; set; }

    public int SabitGiderId { get; set; }

    public SabitGider SabitGider { get; set; } = null!;

    public decimal Tutar { get; set; }

    // Yeni tutarin basladigi ay
    public DateOnly GecerlilikAyi { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}