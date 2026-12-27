using Microsoft.AspNetCore.Http;
namespace api_kiralama.DTOs;

public sealed class PortfoyExportRequest
{
    // Bos/null => tum aktif villalar; dolu => yalnizca secilenler.
    public List<int>? EmlakIds { get; set; }
}

public sealed record PortfoyVillaRow(int Id, string Ad, string Tip, string Bolge,
    int Kapasite, int YatakOdasi, int Banyo, bool Yayinda,
    string? KapakFotografUrl = null, string? KapakOnizlemeUrl = null);

public sealed record PortfoyVillaPage(int Sayfa, int SayfaBoyutu, int Toplam,
    IReadOnlyList<PortfoyVillaRow> Kayitlar);

public sealed record PortfoyHealth(int ToplamVilla, decimal GenelSaglikYuzdesi,
    int SahibiEksik, int BolgesiEksik, int KonumuEksik, int AciklamasiEksik,
    int KapasitesiEksik, int FotografEksik, int FiyatEksik,
    int EksiksizTemelBilgiliVilla);

public sealed record PortfoyImportRow(int ExcelSatiri, string VillaAdi, string Bolge,
    bool Gecerli, IReadOnlyList<string> Hatalar);

public sealed record PortfoyImportPreview(string Sha256, int ToplamSatir, int GecerliSatir,
    int HataliSatir, IReadOnlyList<PortfoyImportRow> Satirlar);

public sealed record PortfoyImportResult(int EklenenVilla, IReadOnlyList<int> YeniVillaIdleri);