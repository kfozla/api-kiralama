using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

[Table("RezervasyonTalepleri")]
[Index(nameof(IstekId), IsUnique = true)]
[Index(nameof(Kod), IsUnique = true)]
[Index(nameof(RezervasyonId), IsUnique = true)]
[Index(nameof(Durum), nameof(Id))]
public sealed class RezervasyonTalebi
{
    public const string Yeni = "yeni", Islendi = "islendi", Iptal = "iptal";
    public int Id { get; set; }
    public Guid IstekId { get; set; }
    [ConcurrencyCheck, MaxLength(10)] public string Durum { get; set; } = Yeni;
    public int? RezervasyonId { get; set; }
    public DateTime OlusturmaUtc { get; set; }
    public DateTime? IslemUtc { get; set; }
    public int EmlakId { get; set; }
    [MaxLength(300)] public string Villa { get; set; } = "";
    public DateOnly Giris { get; set; }
    public DateOnly Cikis { get; set; }
    public int Kisi { get; set; }
    [Precision(18, 2)] public decimal Konaklama { get; set; }
    [Precision(18, 2)] public decimal Temizlik { get; set; }
    [Precision(18, 2)] public decimal Depozito { get; set; }
    [MaxLength(80)] public string Ad { get; set; } = "";
    [MaxLength(80)] public string Soyad { get; set; } = "";
    [MaxLength(18)] public string Telefon { get; set; } = "";
    [MaxLength(254)] public string? Email { get; set; }
    [MaxLength(1000)] public string? Not { get; set; }
    public DateTime AydinlatmaOkunduUtc { get; set; }
    [MaxLength(15)] public string Kod { get; set; } = $"NS-{Guid.NewGuid():N}"[..15].ToUpperInvariant();
}
