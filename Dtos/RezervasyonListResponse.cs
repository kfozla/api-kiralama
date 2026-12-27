using api_kiralama.Models;

namespace api_kiralama.Dtos;

public class RezervasyonListResponse
{
    public int Id { get; set; }

    public int EmlakId { get; set; }

    public string EmlakAdi { get; set; } = string.Empty;

    public string? BolgeAdi { get; set; }
    public string? KapakFotografUrl { get; set; }
    public string? KapakOnizlemeUrl { get; set; }

    public string MusteriAd { get; set; } = string.Empty;
    public string MusteriSoyad { get; set; } = string.Empty;

    public string Telefon { get; set; } = string.Empty;
    public string? Email { get; set; }

    public DateOnly GirisTarihi { get; set; }
    public DateOnly CikisTarihi { get; set; }

    public int KisiSayisi { get; set; }

    // Konaklama + temizlik ücreti
    public decimal ToplamFiyat { get; set; }

    // Rezervasyon oluşturulurken uygulanan ücret
    public decimal TemizlikUcreti { get; set; }

    // Girişte nakit alınacak, toplam fiyata dahil değil
    public decimal HasarDepozitosu { get; set; }
    public decimal? OnOdemeTutari { get; set; }
    public decimal? KomisyonTutari { get; set; }

    public int Durum { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? OnayTarihiUtc { get; set; }

    
    public decimal BrutKonaklamaTutari { get; set; }

    public decimal IndirimTutari { get; set; }

    public decimal EvSahibiIndirimTutari { get; set; }

    public decimal AcenteIndirimTutari { get; set; }

    public decimal BazKomisyonTutari { get; set; }

    public bool TemizlikUcretiAlinsin { get; set; }
    public RezervasyonIndirimTipi GenelIndirimTipi { get; set; }

    public decimal GenelIndirimDegeri { get; set; }

    public decimal GenelIndirimTutari { get; set; }
}