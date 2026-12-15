using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Models;

public sealed class SmsAyarlari
{
    public int Id { get; set; } = 1; // Her acente DB'sinde tek satir.
    public bool Aktif { get; set; } = false;
    public bool OnayOtomatikGonder { get; set; } = false;
    public string OnayMesajSablonu { get; set; } = "Sayin {Musteri}, {Villa} rezervasyonunuz onaylanmistir. Giris: {Giris}, Cikis: {Cikis}. Rezervasyon: {RezervasyonNo}.";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SmsGonderim
{
    public long Id { get; set; }
    public int RezervasyonId { get; set; }
    [MaxLength(60)] public string OlayAnahtari { get; set; } = ""; // e.g. ONAY:v1 or manuel one-time
    [MaxLength(25)] public string Telefon { get; set; } = "";
    [MaxLength(2500)] public string Mesaj { get; set; } = "";
    [MaxLength(24)] public string Durum { get; set; } = "Pending"; // Pending,Processing,Accepted,Failed,Uncertain
    [MaxLength(100)] public string? JobId { get; set; }
    [MaxLength(500)] public string? Hata { get; set; }
    public int DenemeSayisi { get; set; }
    public DateTime OlusturulmaUtc { get; set; } = DateTime.UtcNow;
    public DateTime? IslemeAlinmaUtc { get; set; }
    public DateTime? TamamlanmaUtc { get; set; }
}