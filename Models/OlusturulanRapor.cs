namespace api_kiralama.Models;

public sealed class OlusturulanRapor
{
    public int Id { get; set; }
    public string RaporAdi { get; set; } = string.Empty;
    public string RaporTipi { get; set; } = "Kapsamli";
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; } // exclusive
    public DateTime OlusturulmaTarihiUtc { get; set; } = DateTime.UtcNow;
    public string FiltrelerJson { get; set; } = "{}";
    public string RaporVerisiJson { get; set; } = "{}";
}