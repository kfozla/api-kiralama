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
                if (first > last || last.DayNumber - first.DayNumber > 366)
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

    // Yalnızca çakışmayan, ardışık ve güncel dönemi içeren gerçek tabloyu
    // otomatik önceliklendir. Tek/eksik/çelişkili eşleşme AI'a ipucu olarak kalır.
    internal static List<VillaFiyatDonemi> AuthoritativePrices(string text, DateOnly today)
    {
        var rows = ReadExplicitPrices(text);
        if (rows.Count < 2 || !rows.Any(x => x.BitisTarihi > today))
            return new();

        // Görünür tablo içinde tanınabilmiş bir tarih aralığı fiyat
        // satırı içeriyor ama ayrıştırılamadıysa tabloyu tamamlanmış sayma.
        try
        {
            var ranges = Ranges.Matches(text).Cast<Match>().ToList();
            var explicitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < ranges.Count; i++)
            {
                var m = ranges[i];
                var start = m.Index + m.Length;
                var end = i + 1 < ranges.Count ? ranges[i + 1].Index : text.Length;
                var tail = text.Substring(start, Math.Min(1800, end - start));
                if (Weekly.IsMatch(tail) && tail.Contains("Gecelik", StringComparison.OrdinalIgnoreCase))
                    explicitKeys.Add(Regex.Replace(m.Value, @"\s+", " "));
            }
            if (explicitKeys.Count > rows.Count)
                return new();
        }
        catch (RegexMatchTimeoutException) { return new(); }

        for (var i = 1; i < rows.Count; i++)
            if (rows[i - 1].BitisTarihi != rows[i].BaslangicTarihi)
                return new();

        return rows.Where(x => x.BitisTarihi > today).ToList();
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
