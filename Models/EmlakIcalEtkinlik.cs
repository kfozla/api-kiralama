namespace api_kiralama.Models;

public class EmlakIcalEtkinlik
{
    public int Id { get; set; }

    public int IcalBaglantiId { get; set; }

    public string ExternalUid { get; set; } = "";

    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }
}