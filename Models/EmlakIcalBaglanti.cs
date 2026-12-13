namespace api_kiralama.Models;

public class EmlakIcalBaglanti
{
    public int Id { get; set; }
    public int EmlakId { get; set; }

    public string Ad { get; set; } = "";
    public string IcalUrl { get; set; } = "";

    public bool Aktif { get; set; } = true;

    public DateTime? SonDenemeUtc { get; set; }
    public DateTime? SonBasariliSenkronizasyonUtc { get; set; }

    public string? SonHata { get; set; }

    // Kaynaktan silinen etkinlikleri yanlışlıkla
    // tek seferde kaldırmamak için.
    public string? BekleyenSilmeImzasi { get; set; }
    public int BekleyenSilmeSayisi { get; set; }
}