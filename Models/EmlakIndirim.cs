using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

public class EmlakIndirim
{
    public int Id { get; set; }
    public int EmlakId { get; set; }
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; } // HARİÇ: [başlangıç, bitiş)
    [Precision(5, 2)]
    public decimal IndirimYuzdesi { get; set; }
}