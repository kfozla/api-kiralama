using api_kiralama.Models;
using System.ComponentModel.DataAnnotations;
namespace api_kiralama.Dtos;
public class TopluSecim { public List<int> EmlakIds {get;set;} = new(); public string? OnizlemeToken {get;set;} }
public class TopluFiyatRequest : TopluSecim {
 public DateOnly BaslangicTarihi {get;set;} public DateOnly BitisTarihi {get;set;}
 public string Mod {get;set;} = "sabit"; public decimal Deger {get;set;}
}
public class TopluTakvimRequest : TopluSecim
{
 public DateOnly BaslangicTarihi { get; set; }
 public DateOnly BitisTarihi { get; set; }
 [MaxLength(1000)]
 public string? Aciklama { get; set; }
 public string Islem { get; set; } = "bloke";
 public decimal? IndirimYuzdesi { get; set; }
 public bool CakisanlariAtla { get; set; }
}

public class TopluDuzenlemeRequest : TopluSecim {
 [Range(1,int.MaxValue)] public int? EmlakSahibiId {get;set;}
 [Range(1,int.MaxValue)] public int? BolgeId {get;set;}
 public EmlakTipi? EmlakTipi {get;set;}
 public string? Açıklama {get;set;} public string? GenelBilgiler {get;set;}
 [Range(1,int.MaxValue)] public int? Kapasite {get;set;}
 [Range(0,int.MaxValue)] public int? YatakOdasıSayısı {get;set;}
 [Range(0,int.MaxValue)] public int? BanyoSayısı {get;set;}
 [Range(0,100)] public decimal? KomisyonOrani {get;set;}
 [Range(-90,90)] public double? Latitude {get;set;}
 [Range(-180,180)] public double? Longitude {get;set;}
 public TimeOnly? GirisSaati {get;set;} public TimeOnly? CikisSaati {get;set;}
 [Range(typeof(decimal),"0","999999999")] public decimal? HasarDepozitosu {get;set;}
 [Range(typeof(decimal),"0","999999999")] public decimal? TemizlikUcreti {get;set;}
 [Range(1,365)] public int? MinimumKonaklamaSuresi {get;set;}
 [Range(0,365)] public int? MinimumKonaklamaTemizlik {get;set;}
 [Range(0,100)] public int? OtoparkSayisi {get;set;}
 public bool? Yayinda {get;set;}
 public List<int>? OzellikIds {get;set;} public List<int>? OneCikanOzellikIds {get;set;}
 public string OzellikModu {get;set;} = "ekle";
 public List<Havuz>? HavuzBilgileri {get;set;}
}
public record TopluVilla(int Id,string Ad);
public record TopluCakisma(int EmlakId,string EmlakAdi,string Neden,DateOnly Baslangic,DateOnly Bitis);


