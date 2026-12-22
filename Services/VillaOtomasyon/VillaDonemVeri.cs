using System.Globalization;
using System.Text.RegularExpressions;
using api_kiralama.Dtos;

namespace api_kiralama.Services.VillaOtomasyon;

// Açık fiyat tablosu için doğrulanabilir satır ayrıştırma.
// Takvimden fiyat tahmini yapmadan önce kaynakta gerçek dönem satırlarını korur.
internal static class VillaDonemVeri
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Regex Ranges = new(
        @"(?<!\d)(?<d1>\d{1,2})\s+(?<m1>Ocak|Şubat|Mart|Nisan|Mayıs|Haziran|Temmuz|Ağustos|Eylül|Ekim|Kasım|Aralık)(?:\s+(?<y1>20\d{2}))?\s*[-–—~]\s*(?<d2>\d{1,2})\s+(?<m2>Ocak|Şubat|Mart|Nisan|Mayıs|Haziran|Temmuz|Ağustos|Eylül|Ekim|Kasım|Aralık)\s+(?<y2>20\d{2})(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private static readonly Regex Weekly = new(
        @"₺\s*(?<n>\d[\d.,]*)\s*Haftalık",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Night = new(
        @"₺\s*(?<n>\d[\d.,]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Amount(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Number, Tr, out value);

    // Fiyat metni: kullanıcının gösterdiği haftalık+gecelik düzen. İndirimli
    // ve eski fiyat birlikte varsa haftalık/7 ile eşleşen gerçek geceliği al.
    // Başka formatlar ayrı AI fiyat analizine kalır.
    internal static List<VillaFiyatDonemi> ReadExplicitPrices(string text)
    {
        var output = new List<VillaFiyatDonemi>();
        if (string.IsNullOrWhiteSpace(text))
            return output;

        try
        {
            var matches = Ranges.Matches(text).Cast<Match>().ToList();
            for (var i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                var startIndex = match.Index + match.Length;
                var next = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                var tail = text.Substring(startIndex, Math.Min(1800, next - startIndex));

                var weekly = Weekly.Match(tail);
                if (!weekly.Success ||
                    !Amount(weekly.Groups["n"].Value, out var total) || total <= 0)
                    continue;

                var rest = tail[(weekly.Index + weekly.Length)..];
                var marker = Regex.Match(rest, @"\bGecelik\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!marker.Success || marker.Index > 200)
                    continue;

                var prices = Night.Matches(rest[..marker.Index]).Cast<Match>()
                    .Select(m => Amount(m.Groups["n"].Value, out var value) ? value : 0)
                    .Where(x => x > 0 && Math.Abs(x * 7 - total) <= 0.07m)
                    .Distinct().ToList();
                if (prices.Count != 1)
                    continue;

                var year = int.Parse(match.Groups["y2"].Value, CultureInfo.InvariantCulture);
                if (!DateOnly.TryParseExact(
                    $"{match.Groups["d2"].Value} {match.Groups["m2"].Value} {year}",
                    "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out var last))
                    continue;

                var startYear = match.Groups["y1"].Success
                    ? int.Parse(match.Groups["y1"].Value, CultureInfo.InvariantCulture) : year;
                if (!DateOnly.TryParseExact(
                    $"{match.Groups["d1"].Value} {match.Groups["m1"].Value} {startYear}",
                    "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out var first))
                    continue;

                if (!match.Groups["y1"].Success && first > last && first.Year > 1)
                    first = first.AddYears(-1);
                if (first > last || last == DateOnly.MaxValue || last.DayNumber - first.DayNumber > 366)
                    continue;

                output.Add(new VillaFiyatDonemi
                {
                    BaslangicTarihi = first,
                    BitisTarihi = last.AddDays(1),
                    GecelikFiyat = prices[0],
                    ParaBirimi = "TRY",
                    Kanit = $"{match.Value} | Haftalık {total:0.##} TRY | Gecelik {prices[0]:0.##} TRY"
                });
            }
        }
        catch (RegexMatchTimeoutException) { }

        return output.DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat))
            .OrderBy(x => x.BaslangicTarihi).ToList();
    }

    // AI tarih/tutarı değiştirmeden döndürür; tüm aritmetik burada.
    private static bool TryDate(string? raw, out DateOnly date) =>
        DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);

    private static bool TryRange(string? rawStart, string? rawEnd, string? endKind,
        out DateOnly start, out DateOnly end)
    {
        start = default;
        end = default;
        if (!TryDate(rawStart, out start) || !TryDate(rawEnd, out end) ||
            start == default || end < start)
            return false;
        if (endKind == "son_gece")
        {
            if (end == DateOnly.MaxValue) return false;
            end = end.AddDays(1);
        }
        else if (endKind != "cikis")
            return false;
        return end > start && end.DayNumber - start.DayNumber <= 1096;
    }

    internal static List<VillaFiyatDonemi> NormalizePrices(IEnumerable<VillaHamFiyat> raw,
        DateOnly today, List<string> warnings)
    {
        var rows = new List<VillaFiyatDonemi>();
        var rejected = 0;
        foreach (var item in raw)
        {
            if (item == null || !TryRange(item.BaslangicTarihi, item.BitisTarihi, item.BitisTuru,
                    out var start, out var end) ||
                item.Tutar <= 0 || item.Tutar > 999999999m ||
                !(string.Equals(item.ParaBirimi, "TRY", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(item.ParaBirimi, "TL", StringComparison.OrdinalIgnoreCase)) ||
                item.TutarBirim is not ("gecelik" or "haftalik"))
            {
                rejected++;
                continue;
            }
            if (end <= today) continue;
            var amount = decimal.Round(item.TutarBirim == "haftalik" ? item.Tutar / 7m : item.Tutar,
                2, MidpointRounding.AwayFromZero);
            if (amount <= 0) { rejected++; continue; }
            rows.Add(new VillaFiyatDonemi
            {
                BaslangicTarihi = start < today ? today : start,
                BitisTarihi = end,
                GecelikFiyat = amount,
                ParaBirimi = "TRY",
                Kanit = item.Kanit
            });
        }
        if (rejected > 0)
            warnings.Add($"V7: {rejected} fiyat satırı tarih türü/para birimi/tutar veya tarih sınırı belirsiz/geçersiz olduğu için atlandı.");
        return rows;
    }

    // Doğrudan okunan satırlar önceliklidir; AI yalnız çakışmayan dönemleri
    // tamamlar. Birden fazla kaynakta farklı değer varsa uyarı üret.
    internal static List<VillaFiyatDonemi> CombinePrices(IEnumerable<VillaFiyatDonemi> direct,
        IEnumerable<VillaFiyatDonemi> ai, DateOnly today, List<string> warnings)
    {
        var output = new List<VillaFiyatDonemi>();
        var conflicts = 0;
        bool Overlap(VillaFiyatDonemi a, VillaFiyatDonemi b) =>
            a.BaslangicTarihi < b.BitisTarihi && b.BaslangicTarihi < a.BitisTarihi;

        var primary = direct.Where(x => x.BitisTarihi > today).Select(x => new VillaFiyatDonemi
        {
            BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
            BitisTarihi = x.BitisTarihi, GecelikFiyat = x.GecelikFiyat,
            ParaBirimi = "TRY", Kanit = x.Kanit
        }).DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList();

        // Çelişkili doğrudan satırlardan keyfi seçim yapma.
        foreach (var row in primary)
        {
            if (primary.Any(other => !ReferenceEquals(row, other) && Overlap(row, other)))
            { conflicts++; continue; }
            output.Add(row);
        }

        var secondary = ai.DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList();
        foreach (var row in secondary.OrderBy(x => x.BaslangicTarihi))
        {
            if (output.Any(other => Overlap(row, other)))
            {
                if (!output.Any(other => other.GecelikFiyat == row.GecelikFiyat &&
                    other.BaslangicTarihi <= row.BaslangicTarihi && other.BitisTarihi >= row.BitisTarihi))
                    conflicts++;
                continue;
            }
            if (primary.Any(other => Overlap(row, other)) ||
                secondary.Any(other => !ReferenceEquals(row, other) && Overlap(row, other)))
            { conflicts++; continue; }
            output.Add(row);
        }
        if (conflicts > 0)
            warnings.Add($"V7: {conflicts} örtüşen/çelişkili fiyat önerisi atlandı; fiyat tablosunu panelde kontrol edin.");
        if (output.Count > 200) warnings.Add("V7: Fiyat önizlemesi 200 dönem ile sınırlı.");
        return output.OrderBy(x => x.BaslangicTarihi).Take(200).ToList();
    }

    internal static List<VillaBlokeDonemi> NormalizeBlocks(IEnumerable<VillaHamBloke> raw,
        IEnumerable<VillaHamTakvimIsareti> markers, DateOnly today, List<string> warnings)
    {
        var rows = new List<VillaBlokeDonemi>();
        var rejected = 0;
        var points = new List<(DateOnly Date, string Kind, string Evidence)>();
        foreach (var marker in markers)
        {
            if (marker == null || !TryDate(marker.Tarih, out var date) || date == default ||
                marker.Durum is not ("giris" or "cikis" or "dolu_gece"))
            { rejected++; continue; }
            points.Add((date, marker.Durum, marker.Kanit ?? ""));
        }
        points = points.DistinctBy(x => (x.Date, x.Kind)).OrderBy(x => x.Date).ToList();

        // Açık giriş/çıkış çiftleri. Aynı gün önce çıkış, sonra giriş.
        DateOnly? arrival = null;
        string? arrivalEvidence = null;
        var paired = new List<VillaBlokeDonemi>();
        foreach (var mark in points.Where(x => x.Kind != "dolu_gece")
                     .OrderBy(x => x.Date).ThenBy(x => x.Kind == "cikis" ? 0 : 1))
        {
            if (mark.Kind == "giris")
            {
                if (arrival.HasValue) rejected++; // eski eşleşmeyen giriş; tahmin etme
                arrival = mark.Date;
                arrivalEvidence = mark.Evidence;
            }
            else if (arrival.HasValue && mark.Date > arrival.Value &&
                     mark.Date.DayNumber - arrival.Value.DayNumber <= 1096)
            {
                paired.Add(new VillaBlokeDonemi
                {
                    BaslangicTarihi = arrival.Value,
                    BitisTarihi = mark.Date,
                    Kanit = $"{arrival.Value:yyyy-MM-dd} giriş: {arrivalEvidence} | {mark.Date:yyyy-MM-dd} çıkış: {mark.Evidence}"
                });
                arrival = null;
                arrivalEvidence = null;
            }
            else
            {
                rejected++;
                arrival = null;
                arrivalEvidence = null;
            }
        }
        if (arrival.HasValue) rejected++;
        rows.AddRange(paired);

        // API/metin gerçekten aralık gösteriyorsa yalnız bitiş türüne göre dönüştür.
        foreach (var item in raw)
        {
            if (item == null || !TryRange(item.BaslangicTarihi, item.BitisTarihi,
                    item.BitisTuru, out var start, out var end))
            { rejected++; continue; }
            if (paired.Any(x => x.BaslangicTarihi < end && start < x.BitisTarihi))
            {
                if (!paired.Any(x => x.BaslangicTarihi == start && x.BitisTarihi == end))
                    rejected++;
                continue;
            }
            rows.Add(new VillaBlokeDonemi { BaslangicTarihi = start, BitisTarihi = end, Kanit = item.Kanit });
        }

        var explicitEnds = rows.Select(x => x.BitisTarihi)
            .Concat(points.Where(x => x.Kind == "cikis").Select(x => x.Date)).ToHashSet();
        var explicitStarts = rows.Select(x => x.BaslangicTarihi)
            .Concat(points.Where(x => x.Kind == "giris").Select(x => x.Date)).ToHashSet();
        foreach (var mark in points.Where(x => x.Kind == "dolu_gece"))
        {
            if (mark.Date == DateOnly.MaxValue) { rejected++; continue; }
            // Çıkış günü yanlışlıkla dolu işaretlenmişse bir gün daha ekleme.
            if (explicitEnds.Contains(mark.Date) && !explicitStarts.Contains(mark.Date))
                continue;
            if (rows.Any(x => x.BaslangicTarihi <= mark.Date && mark.Date < x.BitisTarihi))
                continue;
            rows.Add(new VillaBlokeDonemi
            {
                BaslangicTarihi = mark.Date, BitisTarihi = mark.Date.AddDays(1), Kanit = mark.Evidence
            });
        }
        if (rejected > 0)
            warnings.Add($"V7: {rejected} belirsiz/çelişkili veya eşleşmeyen takvim işareti/aralığı atlandı.");
        var result = MergeBlocks(rows.Where(x => x.BitisTarihi > today)
            .Select(x => new VillaBlokeDonemi
            {
                BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
                BitisTarihi = x.BitisTarihi, Kanit = x.Kanit
            }));
        if (result.Count > 200) warnings.Add("V7: Bloke önizlemesi 200 dönem ile sınırlı.");
        return result.Take(200).ToList();
    }

    // [giriş, çıkış) aralıklarını birleştirir; aradaki boş günleri kapatmaz.
    internal static List<VillaBlokeDonemi> MergeBlocks(IEnumerable<VillaBlokeDonemi> blocks)
    {
        var result = new List<VillaBlokeDonemi>();
        foreach (var block in blocks.Where(x => x != null && x.BaslangicTarihi != default &&
                    x.BitisTarihi > x.BaslangicTarihi).OrderBy(x => x.BaslangicTarihi))
        {
            if (result.Count == 0 || block.BaslangicTarihi > result[^1].BitisTarihi)
            {
                result.Add(new VillaBlokeDonemi
                {
                    BaslangicTarihi = block.BaslangicTarihi,
                    BitisTarihi = block.BitisTarihi,
                    Kanit = block.Kanit
                });
                continue;
            }

            var last = result[^1];
            if (block.BitisTarihi > last.BitisTarihi)
                last.BitisTarihi = block.BitisTarihi;
            if (!string.IsNullOrEmpty(block.Kanit) && last.Kanit != block.Kanit)
                last.Kanit = VillaGuvenliWebService.Clip((last.Kanit ?? "") + " | " + block.Kanit, 1000);
        }

        return result;
    }
}

// Yalnız iç AI JSON sözleşmesi. Public DTO'lara ek alan yok.
internal sealed class VillaHamFiyat
{
    public VillaHamFiyat() { }
    public string? BaslangicTarihi { get; set; }
    public string? BitisTarihi { get; set; }
    public string? BitisTuru { get; set; }
    public decimal Tutar { get; set; }
    public string? TutarBirim { get; set; }
    public string? ParaBirimi { get; set; }
    public string? Kanit { get; set; }
}

internal sealed class VillaHamBloke
{
    public VillaHamBloke() { }
    public string? BaslangicTarihi { get; set; }
    public string? BitisTarihi { get; set; }
    public string? BitisTuru { get; set; }
    public string? Kanit { get; set; }
}

internal sealed class VillaHamTakvimIsareti
{
    public VillaHamTakvimIsareti() { }
    public string? Tarih { get; set; }
    public string? Durum { get; set; }
    public string? Kanit { get; set; }
}
