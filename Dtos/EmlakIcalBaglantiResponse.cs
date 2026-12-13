namespace api_kiralama.Dtos;

public class EmlakIcalBaglantiResponse
{
    public int Id { get; set; }
    public int EmlakId { get; set; }

    public string Ad { get; set; } = "";

    public bool Aktif { get; set; }

    public DateTime? SonDenemeUtc { get; set; }
    public DateTime? SonBasariliSenkronizasyonUtc { get; set; }

    public string? SonHata { get; set; }
}