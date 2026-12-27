namespace api_kiralama.Dtos;

public class KisaKonaklamaBoslukResponse
{
    public AramaFiyat? Fiyat { get; set; }
    public DateOnly Giris { get; set; }

    public DateOnly Cikis { get; set; }

    public int GeceSayisi { get; set; }

    public int NormalMinimumGece { get; set; }

    public bool MinimumSureAltinda { get; set; }
}