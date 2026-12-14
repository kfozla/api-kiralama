using ClosedXML.Excel;
using api_kiralama.Dtos;

namespace api_kiralama.Services;

public sealed class RaporExcelService
{
    private static void Fill(IXLWorksheet sheet, string[] columns, IEnumerable<object[]> rows)
    {
        for (var c = 0; c < columns.Length; c++)
            sheet.Cell(1, c + 1).Value = columns[c];
        int r = 2;
        foreach (var values in rows)
        {
            for (var c = 0; c < values.Length; c++)
            {
                var cell = sheet.Cell(r, c + 1);
                switch (values[c])
                {
                    case null: cell.Value = ""; break;
                    case decimal x: cell.Value = x; cell.Style.NumberFormat.Format = "#,##0.00"; break;
                    case int x: cell.Value = x; break;
                    case DateOnly x: cell.Value = x.ToDateTime(TimeOnly.MinValue); cell.Style.DateFormat.Format = "dd.mm.yyyy"; break;
                    case DateTime x: cell.Value = x; cell.Style.DateFormat.Format = "dd.mm.yyyy hh:mm"; break;
                    default: cell.Value = values[c].ToString() ?? ""; break;
                }
            }
            r++;
        }
        var range = sheet.Range(1, 1, Math.Max(1, r - 1), columns.Length);
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E9EFF8");
        if (r > 2) range.CreateTable();
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, columns.Length).AdjustToContents();
    }

    public byte[] Generate(RaporDetayDto d)
    {
        using var book = new XLWorkbook();
        Fill(book.AddWorksheet("Genel Özet"), new[] { "Gösterge", "Değer" }, new object[][]
        {
            new object[]{"Rapor", d.RaporAdi},
            new object[]{"Başlangıç", d.BaslangicTarihi},
            new object[]{"Bitiş (hariç)", d.BitisTarihi},
            new object[]{"Kiralama hacmi", d.Ozet.KiralamaHacmi},
            new object[]{"Komisyon geliri", d.Ozet.KomisyonGeliri},
            new object[]{"Toplam indirim", d.Ozet.ToplamIndirim},
            new object[]{"Değişken gider", d.Ozet.DegiskenGider},
            new object[]{"Sabit gider", d.Ozet.SabitGider},
            new object[]{"Faaliyet kârı", d.Ozet.FaaliyetKari},
            new object[]{"Faaliyet kâr marjı (%)", d.Ozet.FaaliyetKarMarji},
            new object[]{"Onaylı/tamamlanmış rezervasyon", d.Ozet.OnayliRezervasyonSayisi},
            new object[]{"Satılan gece", d.Ozet.SatilanGece},
            new object[]{"ADR", d.Ozet.ADR}
        });
        Fill(book.AddWorksheet("Aylık Performans"),
            new[] { "Ay", "Hacim", "Komisyon", "Değişken Gider", "Sabit Gider", "Faaliyet Kârı", "Gece" },
            d.AylikPerformans.Select(x => new object[] { x.Ay, x.KiralamaHacmi, x.Komisyon, x.DegiskenGider, x.SabitGider, x.FaaliyetKari, x.SatilanGece }));
        Fill(book.AddWorksheet("Villa Performansı"),
            new[] { "Villa ID", "Villa", "Bölge", "Rezervasyon", "Gece", "Hacim", "Komisyon", "Doğrudan Gider", "Doğrudan Katkı", "ADR" },
            d.Villalar.Select(x => new object[] { x.EmlakId, x.EmlakAdi, x.BolgeAdi, x.RezervasyonSayisi, x.SatilanGece, x.KiralamaHacmi, x.Komisyon, x.DogrudanGider, x.DogrudanKatki, x.ADR }));
        Fill(book.AddWorksheet("Bölgesel Performans"),
            new[] { "Bölge", "Villa", "Rezervasyon", "Gece", "Hacim", "Komisyon" },
            d.Bolgeler.Select(x => new object[] { x.BolgeAdi, x.VillaSayisi, x.RezervasyonSayisi, x.SatilanGece, x.KiralamaHacmi, x.Komisyon }));
        Fill(book.AddWorksheet("Giderler"),
            new[] { "Tür", "Kategori", "Ad", "Tarih", "Villa ID", "Tutar" },
            d.Giderler.Select(x => new object[] { x.Tur, x.Kategori, x.Ad, x.Tarih, x.EmlakId, x.Tutar }));
        Fill(book.AddWorksheet("Gider Kategorileri"), new[] { "Kategori", "Tutar" },
            d.GiderKategorileri.Select(x => new object[] { x.Kategori, x.Tutar }));
        Fill(book.AddWorksheet("Rezervasyonlar"),
            new[] { "ID", "Villa", "Durum", "Giriş", "Çıkış", "Oluşturuldu", "Dönem Gecesi", "Hacim", "Komisyon", "İndirim" },
            d.Rezervasyonlar.Select(x => new object[] { x.RezervasyonId, x.EmlakAdi, x.Durum,
                x.GirisTarihi, x.CikisTarihi, x.OlusturulmaTarihiUtc, x.DonemIciGece,
                x.DonemIciKonaklama, x.DonemIciKomisyon, x.DonemIciIndirim }));
        Fill(book.AddWorksheet("Gelecek 30-60-90"),
            new[] { "Gün", "Rezervasyon", "Gece", "Beklenen Kiralama", "Beklenen Komisyon" },
            d.Gelecek.Select(x => new object[] { x.Gun, x.RezervasyonSayisi, x.Gece, x.BeklenenKiralama, x.BeklenenKomisyon }));
        Fill(book.AddWorksheet("Rezervasyon Analizi"), new[] { "Gösterge", "Değer" }, new object[][]
        {
            new object[]{"Dönemde oluşturulan",d.RezervasyonAnalizi.DonemdeOlusturulan},
            new object[]{"Onaylı/tamamlanmış",d.RezervasyonAnalizi.DonemdeOlusturulupOnayliVeyaTamamlanmis},
            new object[]{"İptal",d.RezervasyonAnalizi.DonemdeOlusturulupIptalEdilmis},
            new object[]{"İptal oranı (%)",d.RezervasyonAnalizi.IptalOrani},
            new object[]{"İptal potansiyel hacmi",d.RezervasyonAnalizi.IptalEdilenPotansiyelHacim},
            new object[]{"Ort. rezervasyon ön süresi",d.RezervasyonAnalizi.OrtalamaRezervasyonOnSuresiGun}
        });
        Fill(book.AddWorksheet("Kapasite ve Eşik"), new[] { "Gösterge", "Değer" }, new object[][]
        {
            new object[]{"Portföy villa sayısı",d.Kapasite.PortfoyVillaSayisi},
            new object[]{"Teorik gece",d.Kapasite.TeorikKiralanabilirGece},
            new object[]{"Acente satılan gece oranı (%)",d.Kapasite.AcenteSatilanGeceOrani},
            new object[]{"Kiralanabilir gece başına hacim",d.Kapasite.KiralanabilirGeceBasinaHacim},
            new object[]{"Aylık ortalama sabit gider",d.KarlilikEsigi.AylikOrtalamaSabitGider},
            new object[]{"Sabit gideri karşılama hacmi",d.KarlilikEsigi.SabitGideriKarsilamakIcinAylikKiralamaHacmi}
        });
        Fill(book.AddWorksheet("Hesaplama Notları"), new[] { "Açıklama" },
            d.HesaplamaNotlari.Select(x => new object[] { x }));
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }
}
