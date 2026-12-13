using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

public class Rezervasyon
{
    public int Id { get; set; }
    public int EmlakId { get; set; }

    public string MusteriAd { get; set; } = string.Empty;
    public string MusteriSoyad { get; set; } = string.Empty;
    public string Telefon { get; set; } = string.Empty;
    public string? Email { get; set; }

    public DateOnly GirisTarihi { get; set; }
    public DateOnly CikisTarihi { get; set; }

    public int KisiSayisi { get; set; }

    // Konaklama + uygulanan temizlik ücreti
    public decimal ToplamFiyat { get; set; }

    // Rezervasyon oluşturulurken uygulanan temizlik ücreti
    public decimal TemizlikUcreti { get; set; } = 0;

    // Girişte nakit alınacak, toplam fiyata dahil değil
    public decimal HasarDepozitosu { get; set; } = 0;
    public decimal OnOdemeTutari { get; set; }

    public decimal KomisyonTutari { get; set; }

    public RezervasyonDurumu Durum { get; set; }
        = RezervasyonDurumu.Beklemede;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? OnayTarihiUtc { get; set; }
    
    
    // İndirim öncesi konaklama bedeli
    public decimal BrutKonaklamaTutari { get; set; }

// Ev sahibi indirimi
    public RezervasyonIndirimTipi EvSahibiIndirimTipi { get; set; }
        = RezervasyonIndirimTipi.Yok;

    public decimal EvSahibiIndirimDegeri { get; set; } = 0m;

    public decimal EvSahibiIndirimTutari { get; set; } = 0m;

// Acente indirimi
    public RezervasyonIndirimTipi AcenteIndirimTipi { get; set; }
        = RezervasyonIndirimTipi.Yok;

    public decimal AcenteIndirimDegeri { get; set; } = 0m;

    public decimal AcenteIndirimTutari { get; set; } = 0m;

// Toplam indirim
    public decimal IndirimTutari { get; set; } = 0m;

// İndirim öncesi komisyon
    public decimal BazKomisyonTutari { get; set; } = 0m;

// Temizlik ücreti tercihi
    public bool TemizlikUcretiAlinsin { get; set; } = true;
    
    public RezervasyonIndirimTipi GenelIndirimTipi { get; set; }
        = RezervasyonIndirimTipi.Yok;

    [Precision(18, 2)]
    public decimal GenelIndirimDegeri { get; set; } = 0m;

    [Precision(18, 2)]
    public decimal GenelIndirimTutari { get; set; } = 0m;
}