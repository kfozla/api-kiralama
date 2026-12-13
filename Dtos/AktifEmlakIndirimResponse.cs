namespace api_kiralama.Dtos;

public class AktifEmlakIndirimResponse
{
    public int Id { get; set; }

    public int EmlakId { get; set; }
    public string EmlakAdi { get; set; } = "";

    public int BolgeId { get; set; }

    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }

    public decimal IndirimYuzdesi { get; set; }

    public int KalanGun { get; set; }

    public bool SuAnAktif { get; set; }
}