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
        @"(?<!\d)(?<d1>\d{1,2})\s+(?<m1>Ocak|Oca|Şubat|Şub|Mart|Mar|Nisan|Nis|Mayıs|May|Haziran|Haz|Temmuz|Tem|Ağustos|Ağu|Eylül|Eyl|Ekim|Eki|Kasım|Kas|Aralık|Ara)(?:\s+(?<y1>20\d{2}))?\s*[-–—~]\s*(?<d2>\d{1,2})\s+(?<m2>Ocak|Oca|Şubat|Şub|Mart|Mar|Nisan|Nis|Mayıs|May|Haziran|Haz|Temmuz|Tem|Ağustos|Ağu|Eylül|Eyl|Ekim|Eki|Kasım|Kas|Aralık|Ara)\s+(?<y2>20\d{2})(?!\d)",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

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

    private static string ExpandMonth(string month)
    {
        var names = new[] { "Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran",
            "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık" };
        return names.FirstOrDefault(x => x.StartsWith(month, true, Tr)) ?? month;
    }

    private static bool TryPrintedRange(Match match, out DateOnly first, out DateOnly last)
    {
        first = default;
        last = default;
        if (!match.Success) return false;
        var year = int.Parse(match.Groups["y2"].Value, CultureInfo.InvariantCulture);
        if (!DateOnly.TryParseExact(
            $"{match.Groups["d2"].Value} {ExpandMonth(match.Groups["m2"].Value)} {year}",
            "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out last)) return false;
        var startYear = match.Groups["y1"].Success
            ? int.Parse(match.Groups["y1"].Value, CultureInfo.InvariantCulture) : year;
        if (!DateOnly.TryParseExact(
            $"{match.Groups["d1"].Value} {ExpandMonth(match.Groups["m1"].Value)} {startYear}",
            "d MMMM yyyy", Tr, DateTimeStyles.AllowWhiteSpaces, out first)) return false;
        if (!match.Groups["y1"].Success && first > last && first.Year > 1)
            first = first.AddYears(-1);
        return first <= last && last != DateOnly.MaxValue && last.DayNumber - first.DayNumber <= 366;
    }

    // Birebir kanıt bulunamayan dönemleri silmek yerine önizlemede işaretle.
    // Biçim, para birimi, dönem türü ve çakışma kontrolleri devam eder.
    internal const string ReviewPrefix = "[KONTROL GEREKİYOR] ";

    internal static List<VillaHamFiyat> ValidateAiPrices(IEnumerable<VillaHamFiyat> raw,
        string source, List<string> warnings)
    {
        var accepted = new List<VillaHamFiyat>();
        var rejected = 0;
        var review = 0;

        static string Flat(string value) => Regex.Replace(value, @"\s+", " ").Trim();
        var flatSource = Flat(source);

        foreach (var row in raw)
        {
            if (row == null || row.KaynakTuru is not ("donem_tablosu" or "api_donemi") ||
                !TryDate(row.BaslangicTarihi, out var a) ||
                !TryDate(row.BitisTarihi, out var b) || a > b)
            {
                rejected++;
                continue;
            }

            var proof = Flat(row.Kanit ?? "");
            var literal = proof.Length > 0 && proof.Length <= 2800 &&
                !proof.Contains("...") && !proof.Contains('…') &&
                flatSource.Contains(proof, StringComparison.OrdinalIgnoreCase);

            var currency = Regex.IsMatch(proof, @"₺|\b(?:TRY|TL)\b", RegexOptions.IgnoreCase);
            var money = Regex.Matches(proof, @"(?<!\d)\d[\d.,]*(?!\d)").Cast<Match>();
            var amount = money.Any(m =>
                (decimal.TryParse(m.Value, NumberStyles.Number, Tr, out var tr) && tr == row.Tutar) ||
                (decimal.TryParse(m.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var inv) && inv == row.Tutar));

            var dates = false;
            var endKind = row.BitisTuru;
            if (row.KaynakTuru == "donem_tablosu")
            {
                // Açık tablo son yazılan geceyi kapsar. API çıkış türünü
                // aynı varsayımla değiştirmiyoruz.
                var exclusive = Regex.IsMatch(proof, @"\b(?:çıkış|cikis|hariç|haric|checkout|exclusive)\b",
                    RegexOptions.IgnoreCase);
                if (!exclusive) endKind = "son_gece";

                if (TryPrintedRange(Ranges.Match(proof), out var first, out var last))
                    dates = first == a && last == b;
            }

            if (!dates)
            {
                bool ContainsDate(DateOnly day) => new[] {
                    day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    day.ToString("d.M.yyyy", CultureInfo.InvariantCulture),
                    day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    day.ToString("d/M/yyyy", CultureInfo.InvariantCulture),
                    day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    day.ToString("d MMMM yyyy", Tr),
                    day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)
                }.Any(x => proof.Contains(x, StringComparison.OrdinalIgnoreCase));
                dates = ContainsDate(a) && ContainsDate(b);
            }

            var verified = literal && currency && amount && dates;
            if (!verified) review++;

            accepted.Add(new VillaHamFiyat
            {
                BaslangicTarihi = row.BaslangicTarihi,
                BitisTarihi = row.BitisTarihi,
                BitisTuru = endKind,
                Tutar = row.Tutar,
                TutarBirim = row.TutarBirim,
                KaynakTuru = row.KaynakTuru,
                ParaBirimi = row.ParaBirimi,
                Kanit = (verified ? "" : ReviewPrefix) +
                    VillaGuvenliWebService.Clip(proof.Length == 0 ? "AI fiyat önerisi; kaynak metni eşleşmedi." : proof, 2400)
            });
        }
        if (rejected > 0)
            warnings.Add($"V9: {rejected} biçim veya kaynak türü geçersiz fiyat önerisi atlandı.");
        if (review > 0)
            warnings.Add($"V9: {review} AI fiyat önerisinin kanıtı birebir eşleşmedi; geçerli ve çakışmayanlar KONTROL GEREKİYOR etiketiyle önizlenir.");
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
            warnings.Add("V9: Açık fiyat dönemi bulunamadı; yalnız gerçek tarihli tekil günlük TL fiyatları önizlendi. Eksik günler doldurulmadı.");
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
            warnings.Add($"V9: {rejected} fiyat satırı tarih türü/para birimi/tutar veya tarih sınırı belirsiz/geçersiz olduğu için atlandı.");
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

        bool NeedsReview(VillaFiyatDonemi row) =>
            row.Kanit?.StartsWith(ReviewPrefix, StringComparison.Ordinal) == true;
        var secondary = ai.OrderBy(NeedsReview)
            .DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList();
        // Doğrulanmış AI satırları çakışan tahmini satırlardan önceliklidir.
        secondary = secondary.Where(row => !NeedsReview(row) ||
            !secondary.Any(other => !NeedsReview(other) && Overlap(row, other))).ToList();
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
            warnings.Add($"V9: {conflicts} örtüşen/çelişkili fiyat önerisi atlandı; fiyat tablosunu panelde kontrol edin.");
        if (output.Count > 200) warnings.Add("V9: Fiyat önizlemesi 200 dönem ile sınırlı.");
        return output.OrderBy(x => x.BaslangicTarihi).Take(200).ToList();
    }

    // Semantik işaretler: bir siteye/HTML kütüphanesine bağlı değildir.
    // "disabled", "not available", yalnız tarih veya tutar yeterli değildir.
    private static string SemanticText(string raw)
    {
        var text = Regex.Replace(raw, @"([a-z0-9])([A-Z])", "$1 $2");
        text = text.ToLower(Tr).Replace('ı', 'i').Normalize(System.Text.NormalizationForm.FormD);
        text = new string(text.Where(x => CharUnicodeInfo.GetUnicodeCategory(x) !=
            UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(text, @"[^a-z0-9]+", " ").Trim();
    }

    private const string Occupied = @"(?:dolu|booked|reserved|occupied|blocked|bloke|rezerve|rezervasyon)";
    private const string Arrival = @"(?:giris|arrival|check in|checkin|start|baslangic)";
    private const string Departure = @"(?:cikis|departure|check out|checkout|end|bitis)";

    private static bool HasOccupancy(string semantic) =>
        Regex.IsMatch(semantic, $@"\b{Occupied}\b") &&
        !Regex.IsMatch(semantic, $@"\b(?:not|no|is not) {Occupied}\b|\b{Occupied} (?:false|0|degil|yok)\b");

    private static bool SupportsMarker(string evidence, string kind)
    {
        var normalized = SemanticText(evidence);
        if (!HasOccupancy(normalized)) return false;

        var arrival = Regex.IsMatch(normalized, $@"\b{Arrival}\b");
        var departure = Regex.IsMatch(normalized, $@"\b{Departure}\b");
        return kind switch
        {
            "giris" => arrival,
            "cikis" => departure,
            "dolu_gece" => !arrival && !departure,
            _ => false
        };
    }

    private static bool IsOccupiedApiRecord(string proof, DateOnly start, DateOnly end)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(proof);
            if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var fields = json.RootElement.EnumerateObject().ToList();
            bool DateField(string pattern, DateOnly date) => fields.Any(x =>
                Regex.IsMatch(SemanticText(x.Name), pattern) &&
                x.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                (x.Value.GetString() ?? "").StartsWith(date.ToString("yyyy-MM-dd"), StringComparison.Ordinal));
            if (!DateField($@"\b{Arrival}\b|\bfrom\b", start) ||
                !DateField($@"\b{Departure}\b|\bto\b", end)) return false;

            return fields.Any(x =>
            {
                var key = SemanticText(x.Name);
                if (x.Value.ValueKind == System.Text.Json.JsonValueKind.True)
                    return Regex.IsMatch(key, @"^(?:is )?(?:booked|reserved|occupied|blocked|dolu|kapali)$");
                return x.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                    Regex.IsMatch(key, @"^(?:status|state|durum|booking status|reservation status)$") &&
                    Regex.IsMatch(SemanticText(x.Value.GetString() ?? ""),
                        @"^(?:booked|reserved|occupied|blocked|dolu|rezerve|bloke|confirmed)$");
            });
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    // AI'ın tarih tablosunu rezervasyon sanması böyle önlenir:
    // bir hücre işareti aynı ISO tarihli GERÇEK takvim satırında bulunmalıdır.
    // API aralığı için iki tarih + gerçek doluluk ifadesi aynı literal kayıtta.
    internal static (List<VillaHamBloke> Blocks, List<VillaHamTakvimIsareti> Markers)
        ValidateCalendar(IEnumerable<VillaHamBloke> raw,
            IEnumerable<VillaHamTakvimIsareti> markers, string calendar, string network,
            List<string> warnings)
    {
        var blocks = new List<VillaHamBloke>();
        var accepted = new List<VillaHamTakvimIsareti>();
        var lines = calendar.Split('\n').Select(x => x.Split(" | ", StringSplitOptions.None))
            .Where(x => x.Length == 7 && TryDate(x[0], out _))
            .GroupBy(x => x[0]).ToDictionary(x => x.Key, x => x.ToList());
        // Renk tek başına yeterli değil. Ancak görünür lejantta açıkça
        // Dolu/Rezerve olarak tanımlanan benzersiz renk AI önerisini destekler.
        var legend = calendar.Split('\n').Where(x => x.StartsWith("LEGEND ITEM | "))
            .Select(x => x.Split(" | ", StringSplitOptions.None))
            .Where(x => x.Length == 4).ToList();
        var occupiedColors = legend.Where(x => Regex.IsMatch(SemanticText(x[1]),
                @"^(?:dolu|rezerve|booked|reserved|occupied|blocked|kapali)(?: gece| gun| tarih)?$"))
            .SelectMany(x => Regex.Matches(x[3], @"rgba?\([^)]+\)").Cast<Match>().Select(m => m.Value))
            .Where(color => color != "rgba(0, 0, 0, 0)" && color != "rgb(255, 255, 255)" &&
                color != "rgb(0, 0, 0)" &&
                !legend.Any(x => !Regex.IsMatch(SemanticText(x[1]),
                    @"^(?:dolu|rezerve|booked|reserved|occupied|blocked|kapali)(?: gece| gun| tarih)?$") &&
                    x[3].Contains(color, StringComparison.Ordinal)))
            .Distinct().ToList();
        var rejected = 0;

        foreach (var mark in markers)
        {
            if (mark == null || mark.Tarih == null ||
                !lines.TryGetValue(mark.Tarih, out var cells))
            {
                rejected++;
                continue;
            }

            // Class, attributes and child classes; price/text alone is not evidence.
            var actual = cells.Select(x => string.Join(" ", x[1], x[3], x[4]))
                .FirstOrDefault(x => SupportsMarker(x, mark.Durum ?? ""));
            if (actual == null && mark.Durum == "dolu_gece")
            {
                var color = occupiedColors.FirstOrDefault(c =>
                    cells.Any(x => x[6].Contains(c, StringComparison.Ordinal)));
                if (color != null) actual = "Görünür doluluk lejantıyla eşleşen hücre rengi: " + color;
            }
            if (actual == null)
            {
                rejected++;
                continue;
            }

            accepted.Add(new VillaHamTakvimIsareti
            {
                Tarih = mark.Tarih,
                Durum = mark.Durum,
                Kanit = VillaGuvenliWebService.Clip(actual, 700)
            });
        }

        // Kaynak tekil doluluk hücrelerini açıkça gösteriyorsa AI bir hücreyi
        // atlamış olsa bile semantik işaretleri koru. Renk/disabled tek başına değil.
        foreach (var day in lines)
        {
            foreach (var kind in new[] { "giris", "cikis", "dolu_gece" })
            {
                if (accepted.Any(x => x.Tarih == day.Key && x.Durum == kind)) continue;
                var actual = day.Value.Select(x => string.Join(" ", x[1], x[3], x[4]))
                    .FirstOrDefault(x => SupportsMarker(x, kind));
                if (actual == null) continue;
                accepted.Add(new VillaHamTakvimIsareti
                {
                    Tarih = day.Key,
                    Durum = kind,
                    Kanit = VillaGuvenliWebService.Clip(actual, 700)
                });
            }
        }

        // API verisi yalnız JSON ağ bağlamından gelir. Aynı kaynakta iki
        // tarih ve pozitif doluluk işareti yoksa fiyat aralığını bloke yapma.
        static string Flat(string value) => Regex.Replace(value, @"\s+", " ").Trim();
        var flatNetwork = Flat(network);
        foreach (var row in raw)
        {
            var proof = Flat(row?.Kanit ?? "");
            if (row == null || !TryDate(row.BaslangicTarihi, out var a) ||
                !TryDate(row.BitisTarihi, out var b) ||
                proof.Length == 0 || proof.Length > 2800 ||
                !flatNetwork.Contains(proof, StringComparison.Ordinal) ||
                !proof.Contains(a.ToString("yyyy-MM-dd"), StringComparison.Ordinal) ||
                !proof.Contains(b.ToString("yyyy-MM-dd"), StringComparison.Ordinal) ||
                !IsOccupiedApiRecord(proof, a, b))
            {
                rejected++;
                continue;
            }
            blocks.Add(row);
        }

        if (rejected > 0)
            warnings.Add($"V9: {rejected} takvim önerisi bağımsız doluluk kanıtı bulunmadığı için atlandı; fiyat dönemleri bloke yapılmadı.");
        return (blocks, accepted);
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
            warnings.Add($"V9: {rejected} belirsiz/çelişkili veya eşleşmeyen takvim işareti/aralığı atlandı.");
        var result = MergeBlocks(rows.Where(x => x.BitisTarihi > today)
            .Select(x => new VillaBlokeDonemi
            {
                BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
                BitisTarihi = x.BitisTarihi, Kanit = x.Kanit
            }));
        if (result.Count > 200) warnings.Add("V9: Bloke önizlemesi 200 dönem ile sınırlı.");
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
