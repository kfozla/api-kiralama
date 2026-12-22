using System.ComponentModel.DataAnnotations;
using api_kiralama.Models;

namespace api_kiralama.Dtos;

public class VillaWebAnalizRequest
{
    [Required, MaxLength(2048)]
    public string Url { get; set; } = "";
    public bool BilgileriCek { get; set; } = true;
    public bool FiyatlariCek { get; set; } = true;
    public bool TakvimiCek { get; set; }
}

public class VillaWebBilgileri
{
    public string? EmlakAdi { get; set; }
    public EmlakTipi? EmlakTipi { get; set; }
    public string? BolgeAdi { get; set; }
    public string? Aciklama { get; set; }
    public string? GenelBilgiler { get; set; }
    public int? Kapasite { get; set; }
    public int? YatakOdasiSayisi { get; set; }
    public int? BanyoSayisi { get; set; }
    public List<string> Ozellikler { get; set; } = new();
    public List<VillaHavuzOnerisi> Havuzlar { get; set; } = new();
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? GirisSaati { get; set; }
    public string? CikisSaati { get; set; }
    public decimal? HasarDepozitosu { get; set; }
    public decimal? TemizlikUcreti { get; set; }
    public int? MinimumKonaklamaSuresi { get; set; }
    public int? MinimumKonaklamaTemizlik { get; set; }
    public int? OtoparkSayisi { get; set; }
    public string? BelgeNo { get; set; }
}

public class VillaHavuzOnerisi
{
    public string? HavuzTipi { get; set; }
    public decimal? En { get; set; }
    public decimal? Boy { get; set; }
    public decimal? Derinlik { get; set; }
    public HavuzKorunakTipi? HavuzKorunakTipi { get; set; }
}

public class VillaFiyatDonemi
{
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }
    public decimal GecelikFiyat { get; set; }
    public string ParaBirimi { get; set; } = "TRY";
    public string? Kanit { get; set; }
}

public class VillaBlokeDonemi
{
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }
    public string? Kanit { get; set; }
}

public class VillaWebAnalizResponse
{
    public string KaynakUrl { get; set; } = "";
    public VillaWebBilgileri Bilgiler { get; set; } = new();
    public int? BolgeId { get; set; }
    public List<int> OzellikIds { get; set; } = new();
    public List<string> EslesmeyenOzellikler { get; set; } = new();
    public List<VillaFiyatDonemi> Fiyatlar { get; set; } = new();
    public List<VillaBlokeDonemi> Blokeler { get; set; } = new();
    public List<string> Uyarilar { get; set; } = new();
    public DateTime AnalizUtc { get; set; }
}

public class VillaOtomasyonOlusturRequest
{
    [Required]
    public EmlakRequest Emlak { get; set; } = new();
    [Required, MaxLength(2048)]
    public string KaynakUrl { get; set; } = "";
}

public class VillaFiyatAktarRequest
{
    [MaxLength(200)]
    public List<VillaFiyatDonemi> Fiyatlar { get; set; } = new();
    public bool MevcutFiyatlariDegistir { get; set; }
    [MaxLength(2048)]
    public string? KaynakUrl { get; set; }
    public string? OnizlemeToken { get; set; }
}

public class VillaBlokeAktarRequest
{
    [MaxLength(200)]
    public List<VillaBlokeDonemi> Blokeler { get; set; } = new();
    [Required, MaxLength(2048)]
    public string KaynakUrl { get; set; } = "";
    public string? OnizlemeToken { get; set; }
}

public class VillaDriveRequest
{
    [Required, MaxLength(2048)]
    public string DriveUrl { get; set; } = "";
}

public class VillaDriveAktarRequest : VillaDriveRequest
{
    [MaxLength(99)]
    public List<string> DosyaIds { get; set; } = new();
}

public record VillaDriveDosya(
    string Id,
    string Ad,
    string MimeType,
    long Boyut,
    string? Md5)
{
    public string? KlasorYolu { get; init; }
}
