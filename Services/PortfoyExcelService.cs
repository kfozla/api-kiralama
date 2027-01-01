using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using ClosedXML.Excel;
using api_kiralama.Data;
using api_kiralama.DTOs;
using api_kiralama.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Text.Json;

namespace api_kiralama.Services;

/// <summary>Portable Emlak-only Excel transfer. Never exports IDs, owner IDs, Yayinda or audit fields.</summary>
public sealed class PortfoyExcelService
{
    private readonly AppDbContext _db;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private const int MaxImportRows = 3000;
    private const int MaxFileSize = 5 * 1024 * 1024;
    private static readonly string[] Columns =
    {
        "Villa Adı", "Emlak Tipi", "Bölge Yolu", "Komisyon Oranı", "Açıklama",
        "Kapasite", "Yatak Odası Sayısı", "Banyo Sayısı", "Genel Bilgiler",
        "Enlem", "Boylam", "Giriş Saati", "Çıkış Saati", "Hasar Depozitosu",
        "Temizlik Ücreti", "Minimum Konaklama Süresi", "Minimum Konaklama Temizlik",
        "Otopark Sayısı", "Belge No"
    };

    private readonly EmlakFotografS3Service _photos;
    public PortfoyExcelService(AppDbContext db, EmlakFotografS3Service photos)
    {
        _db = db;
        _photos = photos;
    }

    public async Task<PortfoyVillaPage> ListAsync(string? ara, int sayfa, int sayfaBoyutu,
        CancellationToken ct = default)
    {
        sayfa = Math.Max(1, sayfa);
        sayfaBoyutu = Math.Clamp(sayfaBoyutu, 1, 100);
        var q = _db.Set<Emlak>().AsNoTracking().Where(x => !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(ara))
        {
            string s = ara.Trim();
            q = q.Where(x => x.EmlakAdı.Contains(s));
        }
        int total = await q.CountAsync(ct);
        var list = await q.OrderBy(x => x.Id)
            .Skip((sayfa - 1) * sayfaBoyutu).Take(sayfaBoyutu).ToListAsync(ct);
        var bolgeler = await LoadRegionsAsync(ct);
        var ids = list.Select(e => e.Id).ToArray();
        var covers = await _db.EmlakFotograflari.AsNoTracking()
            .Where(f => ids.Contains(f.EmlakId) && f.KapakMi)
            .Select(f => new { f.EmlakId, f.DosyaYolu })
            .ToDictionaryAsync(f => f.EmlakId, f => f.DosyaYolu, ct);
        return new(sayfa, sayfaBoyutu, total,
            list.Select(x => new PortfoyVillaRow(x.Id, x.EmlakAdı,
                x.EmlakTipi.ToString(), bolgeler.Paths.GetValueOrDefault(x.BolgeId, "Bilinmiyor"),
                x.Kapasite, x.YatakOdasıSayısı, x.BanyoSayısı, x.Yayinda,
                _photos.GetThumbUrl(covers.GetValueOrDefault(x.Id)),
                _photos.GetPhotoUrl(covers.GetValueOrDefault(x.Id)))).ToList());
    }

    public async Task<PortfoyHealth> HealthAsync(CancellationToken ct = default)
    {
        var villas = await _db.Set<Emlak>().AsNoTracking().Where(x => !x.IsDeleted)
            .Select(x => new {x.Id, x.EmlakSahibiId, x.BolgeId, x.Latitude, x.Longitude,
                x.EmlakAdı, x.Açıklama, x.Kapasite, x.YatakOdasıSayısı, x.BanyoSayısı})
            .ToListAsync(ct);
        int total = villas.Count;
        // Fotograflar ve fiyatlar saglik metrigidir; Excel import/export'una dahil DEGILDIR.
        var photoIds = (await _db.Set<EmlakFotograf>().AsNoTracking()
            .Select(x => x.EmlakId).Distinct().ToListAsync(ct)).ToHashSet();
        var priceIds = (await _db.Set<EmlakFiyat>().AsNoTracking()
            .Select(x => x.EmlakId).Distinct().ToListAsync(ct)).ToHashSet();
        var regionIds = (await _db.Set<Bolge>().AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        int owner = 0, region = 0, location = 0, description = 0, capacity = 0, photo = 0, price = 0, completed = 0;
        int goodChecks = 0;
        foreach (var v in villas)
        {
            bool a = v.EmlakSahibiId.HasValue;
            bool b = regionIds.Contains(v.BolgeId);
            bool c = v.Latitude.HasValue && v.Longitude.HasValue;
            bool d = !string.IsNullOrWhiteSpace(v.EmlakAdı) && !string.IsNullOrWhiteSpace(v.Açıklama);
            bool e = v.Kapasite > 0 && v.YatakOdasıSayısı > 0 && v.BanyoSayısı > 0;
            bool f = photoIds.Contains(v.Id);
            bool g = priceIds.Contains(v.Id);
            if (!a) owner++; if (!b) region++; if (!c) location++; if (!d) description++;
            if (!e) capacity++; if (!f) photo++; if (!g) price++;
            goodChecks += (a?1:0)+(b?1:0)+(c?1:0)+(d?1:0)+(e?1:0)+(f?1:0)+(g?1:0);
            if (a && b && c && d && e) completed++;
        }
        return new(total, total == 0 ? 0 : Math.Round(100m*goodChecks/(total*7), 1),
            owner, region, location, description, capacity, photo, price, completed);
    }

    public async Task<byte[]> ExportAsync(IReadOnlyCollection<int>? ids, CancellationToken ct = default)
    {
        var q = _db.Set<Emlak>().AsNoTracking().Where(x => !x.IsDeleted);
        if (ids is { Count: > 0 })
        {
            if (ids.Count > 10000) throw new ArgumentException("En fazla 10000 villa secilebilir.");
            q = q.Where(x => ids.Contains(x.Id));
        }
        var villas = await q.OrderBy(x => x.EmlakAdı).ToListAsync(ct);
        var regions = await LoadRegionsAsync(ct);
        using var book = new XLWorkbook();
        var ws = book.Worksheets.Add("Villalar");
        WriteHeader(ws);
        int row = 2;
        foreach (var v in villas)
        {
            var values = new object?[] {
                v.EmlakAdı, v.EmlakTipi.ToString(), regions.Paths.GetValueOrDefault(v.BolgeId, ""),
                v.KomisyonOrani, v.Açıklama, v.Kapasite, v.YatakOdasıSayısı,
                v.BanyoSayısı, v.GenelBilgiler, v.Latitude, v.Longitude,
                v.GirisSaati.ToString("HH:mm"), v.CikisSaati.ToString("HH:mm"),
                v.HasarDepozitosu, v.TemizlikUcreti, v.MinimumKonaklamaSuresi,
                v.MinimumKonaklamaTemizlik, v.OtoparkSayisi, v.BelgeNo
            };
            WriteRow(ws, row++, values);
        }
        ws.SheetView.FreezeRows(1);
        ws.RangeUsed()?.SetAutoFilter();
        ws.Columns().AdjustToContents(10, 48);
        using var stream = new MemoryStream(); book.SaveAs(stream); return stream.ToArray();
    }

    public byte[] Template()
    {
        using var book = new XLWorkbook();
        var ws = book.Worksheets.Add("Villalar");
        WriteHeader(ws);
        ws.SheetView.FreezeRows(1);
        ws.Columns().Width = 23;
        using var stream = new MemoryStream(); book.SaveAs(stream); return stream.ToArray();
    }

    public async Task<PortfoyImportPreview> PreviewAsync(IFormFile file, CancellationToken ct = default)
    {
        var bytes = await ReadFileAsync(file, ct);
        var validated = await ValidateAsync(bytes, ct);
        return validated.Preview;
    }

    public async Task<PortfoyImportResult> ConfirmAsync(IFormFile file, string sha256, string seciliSatirlar, CancellationToken ct = default)
    {
        var bytes = await ReadFileAsync(file, ct);
        string actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (string.IsNullOrWhiteSpace(sha256) ||
            !string.Equals(actualHash, sha256, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Onizlenen Excel dosyasi ile onaylanan dosya ayni degil.");

        // Excel row numbers (1-indexed), e.g. [2,4,7]. Invalid or duplicate indices are rejected.
        List<int>? chosen;
        try { chosen = JsonSerializer.Deserialize<List<int>>(seciliSatirlar ?? ""); }
        catch (JsonException) { throw new ArgumentException("Secili satirlar gecerli bir JSON dizisi olmali."); }
        if (chosen is null || chosen.Count == 0 || chosen.Count > MaxImportRows ||
            chosen.Any(x => x < 2) || chosen.Distinct().Count() != chosen.Count)
            throw new ArgumentException("En az bir gecerli Excel satiri secin. Tekrarli satir gondermeyin.");

        // Revalidate under the transaction, including database duplicates and region mappings.
        // This keeps skipped rows out of the insert while preserving atomicity for chosen rows.
        await using var trx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var (preview, validatedVillas) = await ValidateAsync(bytes, ct);
        var selected = chosen.ToHashSet();
        var previewByRow = preview.Satirlar.ToDictionary(x => x.ExcelSatiri);
        foreach (var rowNumber in chosen)
        {
            if (!previewByRow.TryGetValue(rowNumber, out var row))
                throw new ArgumentException($"Excel satiri {rowNumber} bulunamadi.");
            if (!row.Gecerli)
                throw new InvalidOperationException($"Excel satiri {rowNumber} hatali: {string.Join("; ", row.Hatalar)}");
        }
        var toCreate = validatedVillas.Where(x => selected.Contains(x.ExcelSatiri))
            .Select(x => x.Villa).ToList();
        if (toCreate.Count != chosen.Count)
            throw new InvalidOperationException("Secim ile dogrulanan villa sayisi uyusmuyor.");

        var now = DateTime.UtcNow;
        foreach (var villa in toCreate)
        {
            villa.Yayinda = false;
            villa.EmlakSahibiId = null;
            villa.CreatedAt = now;
            villa.UpdatedAt = now;
            villa.IsDeleted = false;
            villa.DeletedAt = null;
        }
        await EmlakTanimService.Varsayilanlar(_db, toCreate, ct);
        await Seo.SeoService.Initialize(_db, toCreate, ct);
        _db.Set<Emlak>().AddRange(toCreate);
        await _db.SaveChangesAsync(ct);
        await trx.CommitAsync(ct);
        return new(toCreate.Count, toCreate.Select(v => v.Id).ToList());
    }

    private async Task<(PortfoyImportPreview Preview, List<(int ExcelSatiri, Emlak Villa)> Villas)> ValidateAsync(byte[] bytes,
        CancellationToken ct)
    {
        using var stream = new MemoryStream(bytes);
        using var book = new XLWorkbook(stream);
        if (!book.Worksheets.Any()) throw new ArgumentException("Excel'de sayfa bulunamadi.");
        var ws = book.Worksheets.First();
        if (ws.LastRowUsed() is null) throw new ArgumentException("Excel bos.");
        for (int i=0;i<Columns.Length;i++)
            if (!string.Equals(ws.Cell(1,i+1).GetString().Trim(),Columns[i],StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{i+1}. sutun basligi '{Columns[i]}' olmali. Guncel sablonu kullanin.");
        int last = ws.LastRowUsed()!.RowNumber();
        if (last-1 > MaxImportRows) throw new ArgumentException($"En fazla {MaxImportRows} satir yuklenebilir.");
        var regions = await LoadRegionsAsync(ct);
        var existing = await _db.Set<Emlak>().AsNoTracking().Where(x => !x.IsDeleted)
            .Select(x => new {x.EmlakAdı,x.BolgeId}).ToListAsync(ct);
        var names = existing.Select(x=>Key(x.BolgeId,x.EmlakAdı)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<PortfoyImportRow>();
        var villas = new List<(int ExcelSatiri, Emlak Villa)>();
        for(int r=2;r<=last;r++)
        {
            if (Enumerable.Range(1,Columns.Length).All(c=>ws.Cell(r,c).IsEmpty())) continue;
            var errors = new List<string>();
            string S(int c)=>ws.Cell(r,c).GetFormattedString().Trim();
            var name = S(1); var type = S(2); var region = S(3);
            if (name.Length is < 1 or > 250) errors.Add("Villa adi 1-250 karakter olmali.");
            int? regionId = null;
            if (string.IsNullOrWhiteSpace(region)) errors.Add("Bolge zorunlu.");
            else if (regions.ByPath.TryGetValue(Norm(region),out int exact)) regionId = exact;
            else if (regions.ByLeaf.TryGetValue(Norm(region),out var matches) && matches.Count == 1)
                regionId = matches[0];
            else errors.Add("Bolge bulunamadi veya belirsiz. Tam bolge yolunu kullanin.");

            object? enumValue = null;
            var enumType = typeof(Emlak).GetProperty(nameof(Emlak.EmlakTipi))!.PropertyType;
            if (!Enum.TryParse(enumType, type, true, out enumValue) ||
                enumValue is null || !Enum.IsDefined(enumType, enumValue))
                errors.Add("Emlak tipi gecersiz. Enum adini kullanin.");

            decimal Dec(int col,decimal def,decimal min=0)
            {
                var s=S(col);if(s.Length==0)return def;
                if(decimal.TryParse(s,NumberStyles.Number,Tr,out var n) ||
                    decimal.TryParse(s,NumberStyles.Number,CultureInfo.InvariantCulture,out n))
                    {if(n>=min)return n;}
                errors.Add($"{Columns[col-1]} gecersiz.");return def;
            }
            int Int(int col,int def,int min=0)
            {
                var s=S(col);if(s.Length==0)return def;
                if(int.TryParse(s,NumberStyles.Integer,Tr,out var n)&&n>=min)return n;
                errors.Add($"{Columns[col-1]} gecersiz.");return def;
            }
            double? LatLong(int col, double min,double max)
            {
                var s=S(col);if(s.Length==0)return null;
                if((double.TryParse(s,NumberStyles.Float,Tr,out var n) ||
                    double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out n)) && n>=min&&n<=max)return n;
                errors.Add($"{Columns[col-1]} gecersiz.");return null;
            }
            TimeOnly Time(int col,TimeOnly def)
            {
                var s=S(col);if(s.Length==0)return def;
                if(TimeOnly.TryParseExact(s,new[]{"HH:mm","H:mm","HH:mm:ss"},Tr,DateTimeStyles.None,out var t))return t;
                errors.Add($"{Columns[col-1]} gecersiz (HH:mm olmali).");return def;
            }
            var commission=Dec(4,20); if(commission>100)errors.Add("Komisyon orani 0-100 arasinda olmali.");
            var capacity=Int(6,0,1); var bedrooms=Int(7,0); var bathrooms=Int(8,0);
            var lat=LatLong(10,-90,90); var lon=LatLong(11,-180,180);
            if(lat.HasValue != lon.HasValue) errors.Add("Enlem ve boylam birlikte girilmeli.");
            var entry=Time(12,new TimeOnly(16,0)); var exit=Time(13,new TimeOnly(10,0));
            var deposit=Dec(14,0); var cleaning=Dec(15,0);
            var minNights=Int(16,1,1); var minCleaning=Int(17,0);
            var parking=Int(18,0);
            var desc=S(5); var extra=S(9); var document=S(19);
            if(regionId is int rid && name.Length>0 && !names.Add(Key(rid,name)))
                errors.Add("Ayni bolgede bu villa adi zaten var veya dosyada tekrar ediyor.");
            var ok=errors.Count==0;
            rows.Add(new PortfoyImportRow(r,name,region,ok,errors));
            if(!ok)continue;
            var item = new Emlak
            {
                EmlakAdı=name, BolgeId=regionId!.Value, KomisyonOrani=commission,
                Açıklama=desc, Kapasite=capacity,YatakOdasıSayısı=bedrooms,
                BanyoSayısı=bathrooms, GenelBilgiler=extra,Latitude=lat,Longitude=lon,
                GirisSaati=entry,CikisSaati=exit,HasarDepozitosu=deposit,
                TemizlikUcreti=cleaning,MinimumKonaklamaSuresi=minNights,
                MinimumKonaklamaTemizlik=minCleaning,OtoparkSayisi=parking,
                BelgeNo=string.IsNullOrWhiteSpace(document)?null:document,
                EmlakSahibiId=null,Yayinda=false
            };
            typeof(Emlak).GetProperty(nameof(Emlak.EmlakTipi))!.SetValue(item,enumValue);
            villas.Add((r, item));
        }
        string hash=Convert.ToHexString(SHA256.HashData(bytes));
        var result=new PortfoyImportPreview(hash,rows.Count,rows.Count(x=>x.Gecerli),
            rows.Count(x=>!x.Gecerli),rows);
        return (result,villas);
    }

    private sealed record RegionIndex(Dictionary<int,string> Paths,
        Dictionary<string,int> ByPath,Dictionary<string,List<int>> ByLeaf);

    private async Task<RegionIndex> LoadRegionsAsync(CancellationToken ct)
    {
        // Bolge modelindeki gorunur isim ve parent alanlari farkli olabilir.
        // Buradaki adaylar gercek modelle kontrol edilmeli.
        var entries=await _db.Set<Bolge>().AsNoTracking().ToListAsync(ct);
        var t=typeof(Bolge);
        PropertyInfo? name=t.GetProperties().FirstOrDefault(p=>
            p.PropertyType==typeof(string) && new[]{"BolgeAdi","BolgeAdı","Ad","Adi","Adı","Isim","Name"}.Contains(p.Name));
        if(name==null)throw new InvalidOperationException("Bolge ad propertysi bulunamadi. PortfoyExcelService.LoadRegionsAsync uyarlanmalı.");
        PropertyInfo? parent=t.GetProperties().FirstOrDefault(p=>
            new[]{"ParentId","UstBolgeId","UstBolgeID","UstId","ParentBolgeId","UstBolgeId"}.Contains(p.Name));
        var byId=entries.ToDictionary(e=>e.Id);
        var paths=new Dictionary<int,string>();
        string Path(int id,HashSet<int> visiting)
        {
            if(paths.TryGetValue(id,out var cached))return cached;
            if(!byId.TryGetValue(id,out var entity))return "";
            if(!visiting.Add(id))throw new InvalidOperationException("Bolge hiyerarsisinde dongu bulundu.");
            string leaf=(name.GetValue(entity)?.ToString()??"").Trim();
            var parentValue=parent?.GetValue(entity);
            var pid=parentValue is null?0:Convert.ToInt32(parentValue);
            string result=pid>0&&byId.ContainsKey(pid) ? Path(pid,visiting)+" / "+leaf : leaf;
            visiting.Remove(id);paths[id]=result;return result;
        }
        foreach(var entity in entries)Path(entity.Id,new HashSet<int>());
        var normalized=paths.GroupBy(p=>Norm(p.Value)).Where(g=>g.Key.Length>0).ToList();
        var exact=normalized.Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First().Key);
        var leaf=paths.GroupBy(p=>Norm(p.Value.Split('/').Last()))
            .ToDictionary(g=>g.Key,g=>g.Select(x=>x.Key).ToList());
        return new(paths,exact,leaf);
    }

    private static string Norm(string? s) => (s??"").Trim().ToUpper(Tr)
        .Replace(" ","").Replace("\\", "/");
    private static string Key(int regionId,string name)=>regionId+"|"+Norm(name);

    private static async Task<byte[]> ReadFileAsync(IFormFile file,CancellationToken ct)
    {
        if(file is null || file.Length==0 || file.Length>MaxFileSize ||
           !Path.GetExtension(file.FileName).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("1-5 MB arasi gecerli .xlsx dosyasi yukleyin.");
        using var buffer=new MemoryStream();await file.CopyToAsync(buffer,ct);
        return buffer.ToArray();
    }
    private static void WriteHeader(IXLWorksheet ws)
    {
        for(int i=0;i<Columns.Length;i++)ws.Cell(1,i+1).Value=Columns[i];
        var header=ws.Range(1,1,1,Columns.Length);
        header.Style.Font.Bold=true;header.Style.Fill.BackgroundColor=XLColor.FromHtml("#1F2A44");
        header.Style.Font.FontColor=XLColor.White;
    }
    private static void WriteRow(IXLWorksheet ws,int row,object?[] values)
    {
        for(int i=0;i<values.Length;i++)
        {
            var cell=ws.Cell(row,i+1);
            switch(values[i])
            {
                // Excel formula injection: do not let untrusted text become formulas.
                case string s: cell.SetValue(s); cell.Style.NumberFormat.Format="@";break;
                case decimal d:cell.SetValue(d);break;
                case double d:cell.SetValue(d);break;
                case int n:cell.SetValue(n);break;
                default:cell.SetValue("");break;
            }
        }
    }
}
