using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Dtos;

public sealed class RaporOlusturRequest
{
    [Required, MaxLength(150)] public string RaporAdi { get; set; } = "Kapsamlı İşletme Raporu";
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; } // exclusive
    public int? EmlakId { get; set; }
    public int? BolgeId { get; set; }
}

public sealed class RaporOzetDto
{
    public decimal KiralamaHacmi { get; set; }
    public decimal KomisyonGeliri { get; set; }
    public decimal TemizlikUcretiToplami { get; set; }
    public decimal ToplamIndirim { get; set; }
    public decimal DegiskenGider { get; set; }
    public decimal SabitGider { get; set; }
    public decimal ToplamGider => DegiskenGider + SabitGider;
    public decimal FaaliyetKari => KomisyonGeliri - ToplamGider;
    public decimal FaaliyetKarMarji => KomisyonGeliri == 0 ? 0 : Math.Round(FaaliyetKari / KomisyonGeliri * 100, 2);
    public decimal EfektifKomisyonOrani => KiralamaHacmi == 0 ? 0 : Math.Round(KomisyonGeliri / KiralamaHacmi * 100, 2);
    public int OnayliRezervasyonSayisi { get; set; }
    public int OnayliRezervasyonToplamGece { get; set; }
    public int SatilanGece { get; set; } // Onay tarihinde satılan toplam gece
    public int KonaklamaDonemiSatilanGece { get; set; } // Rapor dönemiyle çakışan konaklama geceleri
    public int KonaklamaDonemiRezervasyonSayisi { get; set; } // Rapor döneminde en az bir konaklama gecesi olan rezervasyon
    public decimal KonaklamaDonemiHacmi { get; set; }
    public decimal OrtalamaRezervasyonBedeli => OnayliRezervasyonSayisi == 0 ? 0 : Math.Round(KiralamaHacmi / OnayliRezervasyonSayisi, 2);
    // Satışın onaylandığı ay değil; rapor aralığına düşen konaklama geceleri baz alınır.
    public decimal OrtalamaKonaklamaSuresi => KonaklamaDonemiRezervasyonSayisi == 0 ? 0 :
        Math.Round((decimal)KonaklamaDonemiSatilanGece / KonaklamaDonemiRezervasyonSayisi, 2);
    public decimal ADR => KonaklamaDonemiSatilanGece == 0 ? 0 : Math.Round(KonaklamaDonemiHacmi / KonaklamaDonemiSatilanGece, 2);
}

public sealed class RaporAylikDto
{
    public string Ay { get; set; } = "";
    public decimal KiralamaHacmi { get; set; }
    public decimal Komisyon { get; set; }
    public decimal DegiskenGider { get; set; }
    public decimal SabitGider { get; set; }
    public decimal FaaliyetKari => Komisyon - DegiskenGider - SabitGider;
    public int SatilanGece { get; set; } // O ay onaylanan rezervasyonların tüm geceleri
    public int KonaklamaDonemiGece { get; set; } // O ay içinde gerçekleşen konaklama geceleri
    public int KonaklamaDonemiRezervasyonSayisi { get; set; } // O ayda en az bir konaklama gecesi olan rezervasyonlar
    public decimal OrtalamaKonaklamaSuresi => KonaklamaDonemiRezervasyonSayisi == 0 ? 0 :
        Math.Round((decimal)KonaklamaDonemiGece / KonaklamaDonemiRezervasyonSayisi, 2);
}

public sealed class RaporVillaDto
{
    public int EmlakId { get; set; }
    public string EmlakAdi { get; set; } = "";
    public string BolgeAdi { get; set; } = "";
    public int RezervasyonSayisi { get; set; }
    public int SatilanGece { get; set; } // Onay tarihinde satılan gece
    public int KonaklamaDonemiSatilanGece { get; set; }
    public decimal KonaklamaDonemiHacmi { get; set; }
    public decimal KiralamaHacmi { get; set; }
    public decimal Komisyon { get; set; }
    public decimal DogrudanGider { get; set; }
    public decimal DogrudanKatki => Komisyon - DogrudanGider;
    public decimal ADR => KonaklamaDonemiSatilanGece == 0 ? 0 : Math.Round(KonaklamaDonemiHacmi / KonaklamaDonemiSatilanGece, 2);
}

public sealed class RaporBolgeDto
{
    public int BolgeId { get; set; }
    public string BolgeAdi { get; set; } = "";
    public int VillaSayisi { get; set; }
    public int RezervasyonSayisi { get; set; }
    public int SatilanGece { get; set; }
    public decimal KiralamaHacmi { get; set; }
    public decimal Komisyon { get; set; }
}

public sealed class RaporGiderDto
{
    public string Tur { get; set; } = "";
    public string Kategori { get; set; } = "";
    public string Ad { get; set; } = "";
    public DateOnly Tarih { get; set; }
    public int? EmlakId { get; set; }
    public decimal Tutar { get; set; }
}

public sealed class RaporGiderKategoriDto
{
    public string Kategori { get; set; } = "";
    public decimal Tutar { get; set; }
}

public sealed class RaporRezervasyonDto
{
    public int RezervasyonId { get; set; }
    public int EmlakId { get; set; }
    public string EmlakAdi { get; set; } = "";
    public string Durum { get; set; } = "";
    public DateOnly GirisTarihi { get; set; }
    public DateOnly CikisTarihi { get; set; }
    public DateOnly OlusturulmaTarihiUtc { get; set; }
    public int DonemIciGece { get; set; }
    public decimal DonemIciKonaklama { get; set; }
    public decimal DonemIciKomisyon { get; set; }
    public decimal DonemIciIndirim { get; set; }
}

public sealed class RaporRezervasyonAnaliziDto
{
    public int DonemdeOlusturulan { get; set; }
    public int DonemdeOlusturulupOnayliVeyaTamamlanmis { get; set; }
    public int DonemdeOlusturulupIptalEdilmis { get; set; }
    public decimal IptalOrani { get; set; }
    public decimal IptalEdilenPotansiyelHacim { get; set; }
    public decimal OrtalamaRezervasyonOnSuresiGun { get; set; }
    public Dictionary<string, int> OlusturulmaAyinaGore { get; set; } = new();
}

public sealed class RaporGelecekDto
{
    public int Gun { get; set; }
    public int RezervasyonSayisi { get; set; }
    public int Gece { get; set; }
    public decimal BeklenenKiralama { get; set; }
    public decimal BeklenenKomisyon { get; set; }
}

public sealed class RaporKapasiteDto
{
    public int PortfoyVillaSayisi { get; set; }
    public int TakvimGunu { get; set; }
    public int TeorikKiralanabilirGece { get; set; }
    public int AcenteninSattigiGece { get; set; }
    public decimal KonaklamaDonemiHacmi { get; set; }
    public decimal AcenteSatilanGeceOrani { get; set; }
    public decimal KiralanabilirGeceBasinaHacim { get; set; }
    public string Not { get; set; } = "Bu oran gerçek villa doluluğu değildir; başka acentelerin satışları ve iCal blokeleri hariçtir.";
}

public sealed class RaporKarlilikEsigiDto
{
    public decimal AylikOrtalamaSabitGider { get; set; }
    public decimal EfektifKomisyonOrani { get; set; }
    public decimal SabitGideriKarsilamakIcinAylikKiralamaHacmi { get; set; }
    public string Not { get; set; } = "Sadece sabit giderleri karşılama eşiğidir; değişken gider ve vergiler dahil değildir.";
}

public sealed class RaporDetayDto
{
    public string RaporAdi { get; set; } = "";
    public DateOnly BaslangicTarihi { get; set; }
    public DateOnly BitisTarihi { get; set; }
    public DateTime OlusturulmaTarihiUtc { get; set; }
    public int? EmlakId { get; set; }
    public int? BolgeId { get; set; }
    public RaporOzetDto Ozet { get; set; } = new();
    public List<RaporAylikDto> AylikPerformans { get; set; } = new();
    public List<RaporVillaDto> Villalar { get; set; } = new();
    public List<RaporBolgeDto> Bolgeler { get; set; } = new();
    public List<RaporGiderDto> Giderler { get; set; } = new();
    public List<RaporGiderKategoriDto> GiderKategorileri { get; set; } = new();
    public List<RaporRezervasyonDto> Rezervasyonlar { get; set; } = new();
    public RaporRezervasyonAnaliziDto RezervasyonAnalizi { get; set; } = new();
    public RaporKapasiteDto Kapasite { get; set; } = new();
    public RaporKarlilikEsigiDto KarlilikEsigi { get; set; } = new();
    public List<RaporGelecekDto> Gelecek { get; set; } = new();
    public List<string> HesaplamaNotlari { get; set; } = new();
}

public sealed record RaporListeItemDto(int Id, string RaporAdi,
    DateOnly BaslangicTarihi, DateOnly BitisTarihi, DateTime OlusturulmaTarihiUtc);
