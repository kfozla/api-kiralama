using api_kiralama.Models;

namespace api_kiralama.Dtos;

public sealed record AramaFiyat(int GeceSayisi, decimal MinGecelik, decimal MaxGecelik,
    decimal Konaklama, decimal Temizlik)
{
    public decimal Toplam => Konaklama + Temizlik;
}

public class EmlakListResponse
{
    public AramaFiyat? Fiyat { get; set; }
    public int Id { get; set; }

    public string EmlakAdı { get; set; } = "";

    public int BolgeId { get; set; }

    public int EmlakTipi { get; set; }

    public int Kapasite { get; set; }

    public int YatakOdasıSayısı { get; set; }

    public int BanyoSayısı { get; set; }

    public string? KapakOnizlemeUrl { get; set; }
    public string? KapakFotografUrl { get; set; }
    
    public bool Yayinda { get; set; } 

    
    public int OtoparkSayisi { get; set; }

    
    public string? BelgeNo { get; set; }
    public List<KisaKonaklamaBoslukResponse> Bosluklar { get; set; } = new();
}