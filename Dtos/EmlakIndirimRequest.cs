namespace api_kiralama.Dtos;

public class EmlakIndirimRequest
{
    public int EmlakId { get; set; }
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }
    public decimal IndirimYuzdesi { get; set; }
}