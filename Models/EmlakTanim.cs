using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

// İlk dört anahtar önceki OzellikKategori değerleriyle aynıdır.
[Index(nameof(Ad), IsUnique = true)]
public class OzellikGrubu
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)] public int Id { get; set; }
    [MaxLength(80)] public string Ad { get; set; } = "";
}

[Index(nameof(Tur), nameof(Ad), IsUnique = true)]
public class EmlakTanim
{
    public int Id { get; set; }
    [MaxLength(12)] public string Tur { get; set; } = "";
    [MaxLength(100)] public string Ad { get; set; } = "";
    [MaxLength(40)] public string Ikon { get; set; } = "";
    public bool Aktif { get; set; } = true;
    public int Sira { get; set; }
    public int Adet { get; set; } = 1;
    public bool Goster { get; set; }
    [MaxLength(16)] public string Durum { get; set; } = "";
    [MaxLength(400)] public string Aciklama { get; set; } = "";

    public bool Uygun(string? durum) => Tur switch
    {
        "kural" => durum is "yasak" or "izinli" or "kosullu",
        "hizmet" => durum is "dahil" or "ek" or "haric",
        _ => false
    };

    public static void Configure(ModelBuilder model)
    {
        model.Entity<OzellikGrubu>().HasData(
            new OzellikGrubu { Id = 0, Ad = "Genel" }, new OzellikGrubu { Id = 1, Ad = "Mutfak" },
            new OzellikGrubu { Id = 2, Ad = "Salon" }, new OzellikGrubu { Id = 3, Ad = "Havuz ve Bahçe" });
        model.Entity<EmlakOzellik>().HasOne(o => o.Grup).WithMany()
            .HasForeignKey(o => o.Kategori).OnDelete(DeleteBehavior.Restrict);
        model.Entity<CevreYeri>().HasOne<Bolge>().WithMany().HasForeignKey(x => x.BolgeId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<CevreYeri>().HasOne<EmlakTanim>().WithMany().HasForeignKey(x => x.TanimId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<VillaTercih>().HasKey(x => new { x.EmlakId, x.TanimId });
        model.Entity<VillaTercih>().HasOne<EmlakTanim>().WithMany().HasForeignKey(x => x.TanimId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Emlak>().HasMany(x => x.Tercihler).WithOne().HasForeignKey(x => x.EmlakId);

        static EmlakTanim Seed(int id, string tur, string ad, string ikon, string durum = "", bool goster = false, int adet = 1)
            => new() { Id = id, Tur = tur, Ad = ad, Ikon = ikon, Durum = durum, Goster = goster, Adet = adet, Sira = id * 10 };
        model.Entity<EmlakTanim>().HasData(
            Seed(1, "mesafe", "Plaj", "Waves", adet: 3), Seed(2, "mesafe", "Market", "ShoppingCart"),
            Seed(3, "mesafe", "Restoran", "Utensils"), Seed(4, "mesafe", "Havalimanı", "Plane", adet: 2),
            Seed(5, "mesafe", "Hastane", "Hospital"), Seed(6, "mesafe", "Eczane", "Pill"),
            Seed(7, "mesafe", "Şehir merkezi", "Building2"), Seed(8, "mesafe", "Otogar", "Bus"),
            Seed(11, "kural", "Sigara", "CigaretteOff", "yasak", true),
            Seed(12, "kural", "Evcil hayvan", "PawPrint", "yasak", true),
            Seed(13, "kural", "Parti ve etkinlik", "PartyPopper", "yasak", true),
            Seed(14, "kural", "Bebek", "Baby", "izinli", true),
            Seed(15, "kural", "Çocuk", "Users", "izinli", true),
            Seed(16, "kural", "Ekstra misafir", "UserPlus", "kosullu", true),
            Seed(17, "kural", "Yüksek sesli müzik", "Music", "yasak"),
            Seed(21, "hizmet", "Elektrik", "Zap", "dahil", true), Seed(22, "hizmet", "Su", "Droplets", "dahil", true),
            Seed(23, "hizmet", "İnternet", "Wifi", "dahil", true), Seed(24, "hizmet", "Havuz bakımı", "Waves", "dahil", true),
            Seed(25, "hizmet", "Bahçe bakımı", "Trees", "dahil", true), Seed(26, "hizmet", "Nevresim", "BedDouble", "dahil", true),
            Seed(27, "hizmet", "Havlu", "Shirt", "dahil", true), Seed(28, "hizmet", "Havuz ısıtma", "Flame", "ek"),
            Seed(29, "hizmet", "Havalimanı transferi", "Car", "ek"), Seed(30, "hizmet", "Kahvaltı", "Coffee", "haric"));
    }
}

[Index(nameof(TanimId), nameof(BolgeId), nameof(Ad), IsUnique = true)]
public class CevreYeri
{
    public int Id { get; set; }
    [MaxLength(120)] public string Ad { get; set; } = "";
    public int TanimId { get; set; }
    public int BolgeId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool Aktif { get; set; } = true;
}

public class VillaTercih
{
    [JsonIgnore] public int EmlakId { get; set; }
    public int TanimId { get; set; }
    [MaxLength(16)] public string Durum { get; set; } = "";
    [MaxLength(400)] public string Aciklama { get; set; } = "";
}

public record TercihGirdi(int TanimId, string Durum, [MaxLength(400)] string? Aciklama);
