using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace api_kiralama.Models;

// Sadece izin verilen alanlar formdan alınır. Adres geçmişi ve emlak kimliği sunucuda yönetilir.
public class SeoForm
{
    [MaxLength(160)] public string Slug { get; set; } = "";
    [MaxLength(200)] public string Baslik { get; set; } = "";
    [MaxLength(500)] public string Aciklama { get; set; } = "";
    [MaxLength(200)] public string H1 { get; set; } = "";
    [MaxLength(100)] public string Odak { get; set; } = "";
    [MaxLength(1200)] public string Kelimeler { get; set; } = "";
    [MaxLength(700)] public string Ozet { get; set; } = "";
    [MaxLength(100000)] public string Icerik { get; set; } = "";
    [MaxLength(200)] public string OgBaslik { get; set; } = "";
    [MaxLength(500)] public string OgAciklama { get; set; } = "";
    public int? OgFotografId { get; set; }
    [MaxLength(32)] public string TwitterCard { get; set; } = "summary_large_image";
    public bool Indeks { get; set; } = true;
    public bool Takip { get; set; } = true;
    public bool Sitemap { get; set; } = true;
    public bool GorselIndeks { get; set; } = true;
    public bool BuyukOnizleme { get; set; } = true;
    [MaxLength(1024)] public string Canonical { get; set; } = "";
    [ConcurrencyCheck] public Guid Surum { get; set; }
}

public sealed class EmlakSeo : SeoForm
{
    [Key] public int EmlakId { get; set; }
    [JsonIgnore] public List<SeoAdres> Adresler { get; set; } = [];
}

// Güncel ve eski adresler AYNI benzersiz anahtarı kullanır.
// Eski adres doğrudan villanın son slug'ına çözülür (yönlendirme zinciri yok).
public sealed class SeoAdres
{
    [Key, MaxLength(160)] public string Slug { get; set; } = "";
    public int? EmlakId { get; set; }
    public int? WebId { get; set; }
    [ConcurrencyCheck] public bool Elle { get; set; }
}