using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

// Yalnızca panelde düzenlenen belgeler. Üyelik, kimlik, sürüm ve adresler ilişkisel tutulur.
[Index(nameof(Tur)), Index(nameof(Tekil), IsUnique = true)]
public sealed class WebKayit
{
    public int Id { get; set; }
    [MaxLength(20)] public string Tur { get; set; } = "";
    [MaxLength(190)] public string? Tekil { get; set; }
    public int? BolgeId { get; set; }
    [ConcurrencyCheck] public Guid Surum { get; set; }
    public DateTime GuncellemeUtc { get; set; }
    public string Veri { get; set; } = "";
    public List<WebUyelik> Uyeler { get; set; } = [];
    public List<SeoAdres> Adresler { get; set; } = [];

    public WebForm Oku()
    {
        var f = JsonSerializer.Deserialize<WebForm>(Veri)!;
        f.Id = Id;
        f.Surum = Surum;
        f.Uyeler = Uyeler.Select(x => new WebSecim(x.EmlakId, x.Durum, x.Sira, x.Vitrin)).ToList();
        return f;
    }
}

[PrimaryKey(nameof(WebId), nameof(EmlakId))]
public sealed class WebUyelik
{
    public int WebId { get; set; }
    public int EmlakId { get; set; }
    [MaxLength(10)] public string Durum { get; set; } = "oto";
    public int Sira { get; set; }
    public bool Vitrin { get; set; }
}
public record WebSecim(int Id, string Durum, int Sira = 0, bool Vitrin = false);
public record KategoriKarar(int Id, string Durum, Guid Surum);
public record WebSoru([MaxLength(250)] string Soru, [MaxLength(4000)] string Cevap);

public sealed class WebFiltre
{
    public string Mod { get; set; } = "karma";
    public int[] Bolgeler { get; set; } = [];
    public bool AltBolgeler { get; set; } = true;
    public int[] Kategoriler { get; set; } = [];
    public int[] Ozellikler { get; set; } = [];
    public bool Tumu { get; set; }
    [Range(0, 1)] public int? Tip { get; set; }
    [Range(1, 999)] public int? Min { get; set; }
    [Range(1, 999)] public int? Max { get; set; }
    [Range(1, 999)] public int? Oda { get; set; }
    [Range(0, 2)] public int? Korunak { get; set; }
    [MaxLength(80)] public string Havuz { get; set; } = "";
    public int? Kural { get; set; }
    public string Durum { get; set; } = "izinli";
    public int? Mesafe { get; set; }
    [Range(1, 1000000)] public int? Metre { get; set; }
    public bool KriterVar() => Bolgeler.Length + Kategoriler.Length + Ozellikler.Length > 0 ||
        Tip != null || Min != null || Max != null || Oda != null || Korunak != null || Havuz != "" || Kural != null || Mesafe != null;
}

public sealed class WebParca
{
    [MaxLength(48)] public string Kod { get; set; } = "";
    [MaxLength(48)] public string Ust { get; set; } = "";
    public string Konum { get; set; } = "ust";
    public string Tip { get; set; } = "son";
    [MaxLength(180)] public string Baslik { get; set; } = "";
    [MaxLength(500)] public string Alt { get; set; } = "";
    [MaxLength(100000)] public string Icerik { get; set; } = "";
    public int? Hedef { get; set; }
    public int[] Villalar { get; set; } = [];
    [MaxLength(1024)] public string Url { get; set; } = "";
    [MaxLength(80)] public string Buton { get; set; } = "";
    public string Resim { get; set; } = "";
    [MaxLength(1024)] public string Video { get; set; } = "";
    public bool Arama { get; set; } = true;
    public bool YeniSekme { get; set; }
    public bool Aktif { get; set; } = true;
    public bool Mobil { get; set; } = true;
    public bool Masaustu { get; set; } = true;
    public string Renk { get; set; } = "#ffffff";
    public string Duzen { get; set; } = "grid";
    [Range(1, 100)] public int Adet { get; set; } = 8;
}

public sealed class WebForm
{
    public int Id { get; set; }
    public Guid Surum { get; set; }
    public int? BolgeId { get; set; }
    public string Sabit { get; set; } = "";
    [MaxLength(180)] public string Ad { get; set; } = "";
    public int Sira { get; set; }
    public bool Aktif { get; set; }
    public bool Menu { get; set; }
    public bool Anasayfa { get; set; }
    [MaxLength(50)] public string Ikon { get; set; } = "";
    public string Kapak { get; set; } = "";
    public string Paylasim { get; set; } = "";
    [MaxLength(40)] public List<string> Galeri { get; set; } = [];
    [MaxLength(700)] public string Ozet { get; set; } = "";
    [MaxLength(100000)] public string Icerik { get; set; } = "";
    [MaxLength(4000)] public string Ulasim { get; set; } = "";
    [MaxLength(4000)] public string Plaj { get; set; } = "";
    [MaxLength(4000)] public string Gezi { get; set; } = "";
    [Range(-90, 90)] public double? Lat { get; set; }
    [Range(-180, 180)] public double? Lng { get; set; }
    [Range(1, 19)] public int Zoom { get; set; } = 12;
    [MaxLength(50)] public List<WebSoru> Sorular { get; set; } = [];
    public SeoForm Seo { get; set; } = new();
    public WebFiltre Filtre { get; set; } = new();
    public List<WebSecim> Uyeler { get; set; } = [];
    [MaxLength(120)] public List<WebParca> Parcalar { get; set; } = [];
    public Dictionary<string, string> Ayar { get; set; } = [];
    public int? Villa { get; set; }
    [Range(1, 5)] public int Puan { get; set; } = 5;
    public DateOnly? Tarih { get; set; }
    public string Durum { get; set; } = "yeni";
    [MaxLength(80)] public string Telefon { get; set; } = "";
    [MaxLength(254)] public string Email { get; set; } = "";
    [MaxLength(4000)] public string Not { get; set; } = "";
}
