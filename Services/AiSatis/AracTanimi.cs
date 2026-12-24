using System.Text.Json;

namespace api_kiralama.Services.AiSatis;

public record Cagri(string Ad, string Id, Parametre P);

public sealed class Parametre
{
    public DateOnly? Giris { get; init; }
    public DateOnly? Cikis { get; init; }
    public int? Kisi { get; init; }
    public int? Bolge { get; init; }
    public decimal? Butce { get; init; }
    public int[]? Ozellikler { get; init; }
    public string? Villa { get; init; }
    public int? Sira { get; init; }
    public bool Yeni { get; init; }
    public bool Talep { get; init; }
    public string? Kapsam { get; init; }
    public int? Sss { get; init; }
    public string? Metin { get; init; }
    public bool Tekrar { get; init; }
}

internal static class AracTanimi
{
    private static object Arac(string name, string description, object alanlar)
    {
        var properties = JsonSerializer.SerializeToElement(alanlar);
        var required = properties.EnumerateObject().Select(x => x.Name).ToArray();
        return new
        {
            type = "function",
            function = new
            {
                name, description, strict = true,
                parameters = new { type = "object", properties, required, additionalProperties = false }
            }
        };
    }

    public static object[] Olustur(bool rezervasyon)
    {
        var tamsayi = new { type = new[] { "integer", "null" } };
        var yazi = new { type = new[] { "string", "null" } };
        var metin = new { type = "string" };
        var bayrak = new { type = "boolean" };
        var hedef = new { sira = tamsayi, villa = yazi };
        var araclar = new List<object>
        {
            Arac("villa_ara", """
                Müsaitlik ve gerçek toplamlar. Yalnız değişen filtreleri ver, null eskisini korur.
                Giriş/çıkış yyyy-MM-dd, kişi toplam, bütçe tüm konaklama TL. Bölge ve özellikler katalog ID.
                Bütçe veya bölge 0, özellikler [] ilgili filtreyi kaldırır. Yeni yalnız sıfırdan arama isteğinde true.
                Kapsam: tum, bunlardan (önceki liste), alternatif (öncekileri hariç tut), secili (aynı villa).
                Talep, müşteri rezervasyon istediğinde true. Eksik kriterleri de bu araçla sakla.
                """, new
                {
                    giris = yazi, cikis = yazi, kisi = tamsayi, bolge = tamsayi, butce = tamsayi,
                    ozellikler = new { type = new[] { "array", "null" }, items = new { type = "integer" } },
                    villa = yazi, yeni = bayrak, talep = bayrak,
                    kapsam = new { type = "string", @enum = new[] { "tum", "bunlardan", "alternatif", "secili" } }
                }),
            Arac("villa_detay", "İlanı seç ve ayrıntılarını getir. Son listeden sıra (1 tabanlı), tam ad veya mevcut seçim için ikisi null.", hedef),
            Arac("teklif_sun", "Müşteriye güncel seçenekleri sun, uygunsa paylaşım linki ekle. Tekrar yalnız linki tekrar isterse true. Metin kısa giriş ve/veya yönlendirme.", new { metin, tekrar = bayrak }),
            Arac("bilgi_al", "SSS için soru numarası, acente iletişim bilgisi için null.", new { sss = tamsayi }),
            Arac("yanitla", "Doğal yanıt ver. Son araçtaki doğrulanmış bilgiler otomatik eklenir. Sadece kendi konuşma metnini yaz.", new { metin }),
            Arac("temsilci", "İnsana aktar. Ödeme, mevcut rezervasyon işlemi, şikayet veya çözülemeyen durum.", new { })
        };
        if (rezervasyon)
            araclar.Add(Arac("rezervasyon_hazirla", "Seçilen villa için talep sürecine geç. Sıra, ad veya mevcut seçim için ikisi null. Kayıt yapmaz, iletişim ve onayı sunucu yönetir.", hedef));
        return araclar.ToArray();
    }
}
