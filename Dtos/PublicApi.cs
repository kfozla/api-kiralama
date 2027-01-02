using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace api_kiralama.Dtos;

public sealed class VillaSorgu
{
    public DateOnly? Giris { get; set; }
    public DateOnly? Cikis { get; set; }
    [Range(1, 999)] public int? Kisi { get; set; }
    [Range(1, 999)] public int? Oda { get; set; }
    [Range(1, 999)] public int? Banyo { get; set; }
    [Range(0, 1)] public int? Tip { get; set; }
    [Range(0, 2)] public int? Korunak { get; set; }
    [MaxLength(80)] public string? Havuz { get; set; }
    [MaxLength(100)] public string? Ara { get; set; }
    [MaxLength(160)] public string? Bolge { get; set; }
    [MaxLength(160)] public string? Kategori { get; set; }
    [MaxLength(160)] public string? Liste { get; set; }
    [MaxLength(30)] public int[] Ozellik { get; set; } = [];
    [MaxLength(50)] public int[] Id { get; set; } = [];
    public decimal? MaxFiyat { get; set; }
    public string FiyatTuru { get; set; } = "toplam";
    public string Sirala { get; set; } = "onerilen";
    public bool Indirimli { get; set; }
    public bool KisaTatil { get; set; }
    [Range(1, 100000)] public int Sayfa { get; set; } = 1;
    [Range(1, 48)] public int Adet { get; set; } = 12;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class KonaklamaSorgu
{
    [Range(1, int.MaxValue)] public int VillaId { get; set; }
    public DateOnly Giris { get; set; }
    public DateOnly Cikis { get; set; }
    [Range(1, 999)] public int Kisi { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TalepGirdi : KonaklamaSorgu
{
    public Guid IstekId { get; set; }
    [Required, MaxLength(80)] public string Ad { get; set; } = "";
    [Required, MaxLength(80)] public string Soyad { get; set; } = "";
    [Required, MaxLength(40)] public string Telefon { get; set; } = "";
    [EmailAddress, MaxLength(254)] public string? Email { get; set; }
    [MaxLength(1000)] public string? Not { get; set; }
    public bool AydinlatmaOkundu { get; set; }
    [Required] public decimal? Toplam { get; set; }
    [Required] public decimal? Depozito { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class IletisimGirdi
{
    [Required, MaxLength(160)] public string AdSoyad { get; set; } = "";
    [Required, MaxLength(40)] public string Telefon { get; set; } = "";
    [EmailAddress, MaxLength(254)] public string? Email { get; set; }
    [Required, MaxLength(700)] public string Mesaj { get; set; } = "";
    public bool AydinlatmaOkundu { get; set; }
    [Range(1, int.MaxValue)] public int? VillaId { get; set; }
}

public record MusteriFiyati(int VillaId, string Villa, DateOnly Giris, DateOnly Cikis,
    int Kisi, AramaFiyat Fiyat, decimal Depozito, decimal OnOdeme)
{
    public decimal Toplam => Fiyat.Toplam;
    public decimal Kalan => Toplam - OnOdeme;
    public string ParaBirimi => "TRY";
}

public record Gorsel(string? Kucuk, string? Orta, string? Buyuk);
