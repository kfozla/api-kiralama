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

                if (!TryPrintedRange(match, out var first, out var last))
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

    private static bool TryPrintedRange(Match match, out DateOnly first, out DateOnly last)
    {
        first = default;
        last = default;
        if (!match.Success) return false;
        var year = int.Parse(match.Groups["y2"].Value, CultureInfo.InvariantCulture);
        if (!DateOnly.TryParseExact(
            $"{match.Groups["d2"].Value} {match.Groups["m2"].Value} {year}",
            "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out last)) return false;
        var startYear = match.Groups["y1"].Success
            ? int.Parse(match.Groups["y1"].Value, CultureInfo.InvariantCulture) : year;
        if (!DateOnly.TryParseExact(
            $"{match.Groups["d1"].Value} {match.Groups["m1"].Value} {startYear}",
            "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out first)) return false;
        if (!match.Groups["y1"].Success && first > last && first.Year > 1)
            first = first.AddYears(-1);
        return first <= last && last != DateOnly.MaxValue && last.DayNumber - first.DayNumber <= 366;
    }

    // Fiyat için kaynak metninde doğrulanabilir bir kayıt isteriz.
    // Kaynakta bulunmayan "1 ... 14000" tipi takvim tahminleri kabul edilmez.
    internal static List<VillaHamFiyat> ValidateAiPrices(IEnumerable<VillaHamFiyat> raw,
        string source, List<string> warnings)
    {
        var accepted = new List<VillaHamFiyat>();
        var rejected = 0;
        var corrected = 0;
        static string Flat(string value) => Regex.Replace(value, @"\s+", " ").Trim();
        var flatSource = Flat(source);
        foreach (var row in raw)
        {
            if (row == null || row.KaynakTuru is not ("donem_tablosu" or "api_donemi") ||
                string.IsNullOrWhiteSpace(row.Kanit) || !TryDate(row.BaslangicTarihi, out var a) ||
                !TryDate(row.BitisTarihi, out var b) || a > b)
            { rejected++; continue; }
            var proof = Flat(row.Kanit);
            if (proof.Length > 2800 || proof.Contains("...") || proof.Contains('…') ||
                !flatSource.Contains(proof, StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(proof, @"₺|\b(?:TRY|TL)\b", RegexOptions.IgnoreCase))
            { rejected++; continue; }

            var money = Regex.Matches(proof, @"(?<!\d)\d[\d.,]*(?!\d)").Cast<Match>();
            if (!money.Any(m =>
                (decimal.TryParse(m.Value, NumberStyles.Number, Tr, out var tr) && tr == row.Tutar) ||
                (decimal.TryParse(m.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var inv) && inv == row.Tutar)))
            { rejected++; continue; }

            // Türkçe açık tarih tablosunda bitiş tarihi, işaretli son gün.
            // Tarih aralığını yeniden AI'a hesaplatma. Kaynak çıkış/hariç
            // olduğunu açıkça söylüyorsa bu varsayım uygulanmaz.
            var endKind = row.BitisTuru;
            if (row.KaynakTuru == "donem_tablosu" &&
                TryPrintedRange(Ranges.Match(proof), out var first, out var last))
            {
                if (first != a || last != b) { rejected++; continue; }
                var exclusive = Regex.IsMatch(proof, @"\b(?:çıkış|cikis|hariç|haric|checkout|exclusive)\b",
                    RegexOptions.IgnoreCase);
                if (!exclusive && row.BitisTuru != "son_gece")
                {
                    endKind = "son_gece";
                    corrected++;
                }
            }
            else
            {
                // ISO/API, sayısal veya İngilizce tarihleri doğrudan aynı
                // kayıt içinde doğrula; sadece ay başlığı yeterli değildir.
                bool ContainsDate(DateOnly day) => new[] {
                    day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    day.ToString("d.M.yyyy", CultureInfo.InvariantCulture),
                    day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    day.ToString("d/M/yyyy", CultureInfo.InvariantCulture),
                    day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    day.ToString("d MMMM yyyy", Tr), day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
                    day.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)
                }.Any(x => proof.Contains(x, StringComparison.OrdinalIgnoreCase));
                if (!ContainsDate(a) || !ContainsDate(b)) { rejected++; continue; }
            }
            accepted.Add(new VillaHamFiyat
            {
                BaslangicTarihi = row.BaslangicTarihi, BitisTarihi = row.BitisTarihi,
                BitisTuru = endKind, Tutar = row.Tutar, TutarBirim = row.TutarBirim,
                KaynakTuru = row.KaynakTuru, ParaBirimi = row.ParaBirimi, Kanit = row.Kanit
            });
        }
        if (rejected > 0) warnings.Add($"V8: {rejected} AI fiyat önerisi aynı kaynak kaydında tarih/tutar/para birimi kanıtı olmadığı için atlandı.");
        if (corrected > 0) warnings.Add($"V8: {corrected} açık fiyat tablosu bitişi son gece olarak düzeltildi.");
        return accepted;
    }

    // Günlük fiyat fallback yalnız dönem tablosu/API sonucu bulunmadığında.
    // V7'nin gerçek ISO tarihli hücre metninden yalnız o güne ait TL tutarı.
    // Ay başlığı veya komşu hücreden fiyat çıkarma.
    internal static List<VillaFiyatDonemi> ReadDatedDailyPrices(string calendar, DateOnly today,
        List<string> warnings)
    {
        var days = new List<(DateOnly Date, decimal Price)>();
        foreach (var line in calendar.Split('\n'))
        {
            var parts = line.Split(" | ", StringSplitOptions.None);
            if (parts.Length != 7 || !TryDate(parts[0], out var day) ||
                day < today || day == DateOnly.MaxValue) continue;
            var cell = parts[5];
            var matches = Night.Matches(cell).Cast<Match>()
                .Where(m => Regex.IsMatch(m.Groups["n"].Value, @"^(?:\d+|\d{1,3}(?:\.\d{3})+)(?:,\d{1,2})?$"))
                .Select(m => Amount(m.Groups["n"].Value, out var value) ? value : 0)
                .Where(x => x > 0 && x <= 999999999m).Distinct().ToList();
            if (matches.Count == 1) days.Add((day, matches[0]));
        }
        var result = new List<VillaFiyatDonemi>();
        foreach (var group in days.GroupBy(x => x.Date).OrderBy(x => x.Key))
        {
            var values = group.Select(x => x.Price).Distinct().ToList();
            if (values.Count != 1) continue;
            var date = group.Key;
            var price = values[0];
            if (result.Count > 0 && result[^1].BitisTarihi == date && result[^1].GecelikFiyat == price)
                result[^1].BitisTarihi = date.AddDays(1);
            else
                result.Add(new VillaFiyatDonemi
                {
                    BaslangicTarihi = date, BitisTarihi = date.AddDays(1), GecelikFiyat = price,
                    ParaBirimi = "TRY", Kanit = "ISO tarihli takvim hücresi: " + date.ToString("yyyy-MM-dd")
                });
        }
        if (result.Count > 0)
            warnings.Add("V8: Açık fiyat dönemi bulunamadı; yalnız gerçek tarihli tekil günlük TL fiyatları önizlendi. Eksik günler doldurulmadı.");
        return result.Take(200).ToList();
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
            warnings.Add($"V8: {rejected} fiyat satırı tarih türü/para birimi/tutar veya tarih sınırı belirsiz/geçersiz olduğu için atlandı.");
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
            warnings.Add($"V8: {conflicts} örtüşen/çelişkili fiyat önerisi atlandı; fiyat tablosunu panelde kontrol edin.");
        if (output.Count > 200) warnings.Add("V8: Fiyat önizlemesi 200 dönem ile sınırlı.");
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
            warnings.Add($"V8: {rejected} belirsiz/çelişkili veya eşleşmeyen takvim işareti/aralığı atlandı.");
        var result = MergeBlocks(rows.Where(x => x.BitisTarihi > today)
            .Select(x => new VillaBlokeDonemi
            {
                BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
                BitisTarihi = x.BitisTarihi, Kanit = x.Kanit
            }));
        if (result.Count > 200) warnings.Add("V8: Bloke önizlemesi 200 dönem ile sınırlı.");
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
    public string? KaynakTuru { get; set; }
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
