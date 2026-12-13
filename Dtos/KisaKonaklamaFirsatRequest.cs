namespace api_kiralama.Dtos;

public class KisaKonaklamaFirsatRequest
{
    public int? Yil { get; set; }
    public int? Ay { get; set; }

    public int? BolgeId { get; set; }

    public List<int>? GeceSayilari { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? VillaAdi { get; set; }
}