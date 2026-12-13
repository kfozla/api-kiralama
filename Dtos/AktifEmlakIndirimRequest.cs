namespace api_kiralama.Dtos;

public class AktifEmlakIndirimRequest
{
    public int? Yil { get; set; }
    public int? Ay { get; set; }

    public int? EmlakId { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}