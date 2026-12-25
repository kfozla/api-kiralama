using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.Fatura;

public static class Durum
{
    public const string Taslak = "Taslak", Hazir = "Onizlendi", Gonderiliyor = "Gonderiliyor",
        Belirsiz = "SonucBelirsiz", Kontrol = "NesKontrol", Hata = "HataliTaslak",
        Bekliyor = "Isleniyor", Imzali = "Imzalandi", Iletildi = "Iletildi",
        Raporlandi = "Raporlandi", Reddedildi = "Reddedildi", Iptal = "IptalEdildi",
        IptalBekliyor = "IptalBekliyor", Vazgecildi = "Vazgecildi";
    public static bool Degisebilir(string d) => d is Taslak or Hazir or Hata;
}

public sealed class FaturaKaydi
{
    public long Id { get; set; }
    [MaxLength(10)] public string Ortam { get; set; } = "";
    [MaxLength(11)] public string SaticiNo { get; set; } = "";
    public int? RezervasyonId { get; set; }
    // Nullable unique key releases the slot only on confirmed cancellation or discarded draft.
    public int? AktifRezervasyonId { get; set; }
    public Guid ETTN { get; set; } = Guid.NewGuid();
    public Guid IstekId { get; set; }
    [MaxLength(40)] public string? Numara { get; set; }
    [MaxLength(20)] public string Belge { get; set; } = "";
    [MaxLength(30)] public string Asama { get; set; } = Durum.Taslak;
    [MaxLength(200)] public string AliciAdi { get; set; } = "";
    public DateOnly Tarih { get; set; }
    [Precision(18,2)] public decimal Matrah { get; set; }
    [Precision(18,2)] public decimal Kdv { get; set; }
    [Precision(18,2)] public decimal Toplam { get; set; }
    public int KdvOrani { get; set; }
    [JsonIgnore] public string Veri { get; set; } = "";
    [JsonIgnore] public string Ubl { get; set; } = "";
    [MaxLength(100)] public string? NesDurumu { get; set; }
    [MaxLength(50)] public string? RaporDurumu { get; set; }
    [MaxLength(50)] public string? Yanit { get; set; }
    [MaxLength(64)] public string? HataKodu { get; set; }
    public DateTime OlusturmaUtc { get; set; } = DateTime.UtcNow;
    public DateTime DegisimUtc { get; set; }
    public DateTime? SorguUtc { get; set; }
    public bool IptalTalebi { get; set; }
    [ConcurrencyCheck] public int Surum { get; set; }
}

public sealed class FaturaIslem
{
    public long Id { get; set; }
    public long FaturaId { get; set; }
    [MaxLength(64)] public string Islem { get; set; } = "";
    [MaxLength(30)] public string Asama { get; set; } = "";
    [MaxLength(100)] public string Kullanici { get; set; } = "";
    public DateTime TarihUtc { get; set; } = DateTime.UtcNow;
    [JsonIgnore] public FaturaKaydi Fatura { get; set; } = null!;
}

public static class FaturaModel
{
    public static void Kur(ModelBuilder model)
    {
        var f = model.Entity<FaturaKaydi>();
        f.ToTable("NesFaturalar");
        f.HasIndex(x => x.ETTN).IsUnique();
        f.HasIndex(x => new { x.Ortam, x.IstekId }).IsUnique();
        f.HasIndex(x => new { x.Ortam, x.AktifRezervasyonId }).IsUnique();
        f.HasIndex(x => new { x.Ortam, x.Tarih });
        f.HasIndex(x => new { x.Ortam, x.SorguUtc });
        f.HasOne<Rezervasyon>().WithMany().HasForeignKey(x => x.RezervasyonId)
            .OnDelete(DeleteBehavior.Restrict);
        var log = model.Entity<FaturaIslem>();
        log.ToTable("NesFaturaIslemleri");
        log.HasOne(x => x.Fatura).WithMany().HasForeignKey(x => x.FaturaId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
