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

    private static bool Amount(string text, out decimal value)
    {
        value = 0;
        if (text.Length is 0 or > 20) return false;

        // 12.000 → 12000, 12.00 → 12. Ondalık noktayı körlemesine silme.
        var culture = Regex.IsMatch(text, @"^(?:[0-9]+|[0-9]{1,3}(?:\.[0-9]{3})+)(?:,[0-9]{1,2})?$")
            ? Tr : CultureInfo.InvariantCulture;
        if (culture != Tr &&
            !Regex.IsMatch(text, @"^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]{1,2})?$"))
            return false;

        return decimal.TryParse(text, NumberStyles.Number, culture, out value) &&
            value > 0 && value <= 999_999_999m;
    }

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

    // Kart dışındaki gecelikler, temizlik ücretleri ve diğer aylar eşleşmeye katılmaz.
    private sealed record PriceCard(DateOnly First, DateOnly Last, decimal Amount,
        string Unit, string Text, bool Exclusive);

    private static readonly Regex Lira = new(
        @"(?:₺|\bTL\b|\bTRY\b)\s*(?<n>[0-9][0-9.,]*)(?![0-9])|(?<![0-9.,])(?<n>[0-9][0-9.,]*)\s*(?:TL\b|TRY\b|₺(?!\s*[0-9]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // Masaüstünde dönem ve gecelik tutardan sonra minimum gece ve kısa
    // kalış ücreti gelir. Mobil kart ayrıca "Gecelik" etiketini taşır.
    private static PriceCard? ReadNightlyColumn(string text, Match dates,
        DateOnly first, DateOnly last, bool exclusive)
    {
        var tail = text[(dates.Index + dates.Length)..].Trim(' ', '|', '/');
        var money = Lira.Match(tail);
        if (!money.Success || !Amount(money.Groups["n"].Value, out var value))
            return null;

        var before = SemanticText(tail[..money.Index]);
        if (before is not ("" or "gecelik" or "gecelik fiyat" or "nightly"))
            return null;

        var after = SemanticText(tail[(money.Index + money.Length)..]);
        var labelled = before.Length > 0;
        var nights = Regex.IsMatch(after,
            @"^(?:gecelik )?(?:en az |minimum |min )?[0-9]{1,3} gece\b");

        // Birimsiz kartta ikinci tutarın ne olduğunu da doğrula.
        if (!nights || (!labelled && !Regex.IsMatch(after,
            @"\b(?:gece alti|geceden kisa|temizlik|kisa konaklama|gecelik)\b")))
            return null;

        return new PriceCard(first, last, value, "gecelik",
            $"{dates.Value} | Gecelik {money.Value}", exclusive);
    }

    private static PriceCard? ParsePriceCard(string card)
    {
        if (string.IsNullOrWhiteSpace(card) || card.Length > 3500) return null;
        var text = Regex.Replace(card, @"\s+", " ").Trim();
        var dates = Ranges.Matches(text);
        if (dates.Count != 1 || !TryPrintedRange(dates[0], out var first, out var last))
            return null;

        var terms = SemanticText(text);
        var exclusive = Regex.IsMatch(terms, @"\b(?:cikis|haric|check out|checkout|exclusive)\b");
        if (!Regex.IsMatch(terms, @"\b(?:haftalik|weekly|depozito|komisyon|deposit|usd|eur|gbp)\b") &&
            text.IndexOfAny(new[] { '€', '$', '£' }) < 0 &&
            ReadNightlyColumn(text, dates[0], first, last, exclusive) is { } column)
            return column;

        if (Regex.IsMatch(terms, @"\b(?:temizlik|depozito|komisyon|ek ucret|deposit|cleaning|usd|eur|gbp)\b") ||
            text.IndexOfAny(new[] { '€', '$', '£' }) >= 0) return null;

        // Tarihteki yıl, hemen yanındaki ₺ simgesine ait bir tutar olamaz.
        var remaining = text.Remove(dates[0].Index, dates[0].Length).Insert(dates[0].Index, " ");
        var amounts = Lira.Matches(remaining);
        var weekly = Regex.IsMatch(terms, @"\b(?:haftalik|weekly|hafta|week)\b");
        var nightly = Regex.IsMatch(terms, @"\b(?:gecelik|nightly|per night)\b");
        if (amounts.Count != 1 || (weekly && nightly) ||
            !Amount(amounts[0].Groups["n"].Value, out var amount))
            return null;

        return new PriceCard(first, last, amount, weekly ? "haftalik" : nightly ? "gecelik" : "",
            text, exclusive);
    }

    // Birimsiz tek tutar yalnız AI ile karşılaştırılır. Doğrudan kayıt için birim zorunlu.
    internal static List<VillaFiyatDonemi> ReadNightlyCards(IEnumerable<string> cards)
    {
        var output = new List<VillaFiyatDonemi>();
        foreach (var text in cards)
        {
            var card = ParsePriceCard(text);
            if (card == null || card.Unit != "gecelik") continue;
            var end = card.Exclusive ? card.Last : card.Last.AddDays(1);
            if (end <= card.First) continue;
            output.Add(new VillaFiyatDonemi
            {
                BaslangicTarihi = card.First,
                BitisTarihi = end,
                GecelikFiyat = card.Amount,
                ParaBirimi = "TRY",
                Kanit = VillaGuvenliWebService.Clip(card.Text, 1200)
            });
        }
        return output;
    }

    // Birebir kanıt bulunamayan dönemleri silmek yerine önizlemede işaretle.
    // Biçim, para birimi, dönem türü ve çakışma kontrolleri devam eder.
    internal const string ReviewPrefix = "[KONTROL GEREKİYOR] ";

    internal static List<VillaHamFiyat> ValidateAiPrices(IEnumerable<VillaHamFiyat> raw,
        string source, List<string> warnings, IEnumerable<string>? cards = null)
    {
        var priceCards = (cards ?? Array.Empty<string>()).Select(ParsePriceCard)
            .OfType<PriceCard>().ToList();
        var accepted = new List<VillaHamFiyat>();
        var rejected = 0;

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

            var verified = false;
            var endKind = row.BitisTuru;
            if (row.KaynakTuru == "donem_tablosu")
            {
                var candidates = priceCards.Where(x => x.First == a && x.Last == b).ToList();
                if (candidates.Count == 0 && literal && ParsePriceCard(proof) is { } printed &&
                    printed.First == a && printed.Last == b)
                    candidates.Add(printed);

                // Aynı dönem birden fazla görünümde tekrarlanabilir. Farklı tutar veya
                // farklı bitiş anlamı varsa otomatik doğrulama yapma.
                if (candidates.Count > 0 && candidates.All(x =>
                    x.Amount == row.Tutar && x.Exclusive == candidates[0].Exclusive &&
                    (x.Unit == row.TutarBirim || (x.Unit == "" && row.TutarBirim == "gecelik"))))
                {
                    var card = candidates[0];
                    verified = true;
                    proof = card.Text;
                    endKind = card.Exclusive ? "cikis" : "son_gece";
                }
                else
                {
                    var exclusive = Regex.IsMatch(SemanticText(proof),
                        @"\b(?:cikis|haric|checkout|check out|exclusive)\b");
                    if (candidates.Count > 0 && candidates.All(x => x.Exclusive))
                        exclusive = true;
                    endKind = exclusive ? "cikis" : "son_gece";
                    if (literal && candidates.Count == 0 && row.TutarBirim == "gecelik")
                    {
                        var direct = ReadExplicitPrices(proof);
                        verified = direct.Count == 1 && direct[0].BaslangicTarihi == a &&
                            direct[0].BitisTarihi.AddDays(-1) == b &&
                            direct[0].GecelikFiyat == row.Tutar && !exclusive;
                    }
                }
            }
            else if (literal && proof.StartsWith('{') && proof.EndsWith('}'))
            {
                verified = ApiPriceMatches(proof, row);
            }

            // Belirsiz API sınırını sadece önizleme için belirt. Ham tarihe
            // otomatik bir gün ekleyip sonraki dönemi ezme.
            if (endKind == "bilinmiyor")
            {
                verified = false;
                endKind = a == b ? "son_gece" : "cikis";
                proof = (a == b ? "Tek gece varsayıldı. " : "Bitiş hariç varsayıldı. ") + proof;
            }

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
            warnings.Add($"V11: {rejected} biçim veya kaynak türü geçersiz fiyat önerisi atlandı.");
        return accepted;
    }

    private static bool ApiPriceMatches(string proof, VillaHamFiyat row)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(proof);
            var item = json.RootElement;
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var fields = item.EnumerateObject().ToList();

            bool HasDate(string names, string? date) => fields.Any(x =>
                Regex.IsMatch(SemanticText(x.Name), names) &&
                x.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                x.Value.GetString() == date);

            var amountNames = row.TutarBirim == "haftalik"
                ? @"^(?:haftalik fiyat|weekly price|weekly rate)$"
                : @"^(?:gecelik fiyat|nightly price|nightly rate|price per night)$";
            return HasDate(@"^(?:start|from|start date|baslangic tarihi)$", row.BaslangicTarihi) &&
                HasDate(@"^(?:end|to|end date|bitis tarihi)$", row.BitisTarihi) &&
                fields.Any(x => Regex.IsMatch(SemanticText(x.Name), amountNames) &&
                    x.Value.ValueKind == System.Text.Json.JsonValueKind.Number &&
                    x.Value.TryGetDecimal(out var value) && value == row.Tutar) &&
                fields.Any(x => Regex.IsMatch(SemanticText(x.Name), @"^(?:currency|para birimi)$") &&
                    x.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                    x.Value.GetString() is "TRY" or "TL");
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    // Günlük fiyat fallback yalnız dönem tablosu/API sonucu bulunmadığında.
    // Gerçek ISO tarihli hücre metninden yalnız o güne ait TL tutarı.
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
                    ParaBirimi = "TRY", Kanit = ReviewPrefix + "ISO tarihli takvim hücresi: " + date.ToString("yyyy-MM-dd")
                });
        }
        if (result.Count > 0)
            warnings.Add("V11: Açık fiyat dönemi bulunamadı; yalnız gerçek tarihli tekil günlük TL fiyatları önizlendi. Eksik günler doldurulmadı.");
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
            warnings.Add($"V11: {rejected} fiyat satırı tarih türü/para birimi/tutar veya tarih sınırı belirsiz/geçersiz olduğu için atlandı.");
        return rows;
    }

    // Doğrudan okunan satırlar önceliklidir; AI yalnız çakışmayan dönemleri
    // tamamlar. Birden fazla kaynakta farklı değer varsa uyarı üret.
    internal static List<VillaFiyatDonemi> CombinePrices(IEnumerable<VillaFiyatDonemi> direct,
        IEnumerable<VillaFiyatDonemi> ai, DateOnly today, List<string> warnings)
    {
        var output = new List<VillaFiyatDonemi>();
        void ShowAlternative(VillaFiyatDonemi price)
        {
            warnings.Add($"{ReviewPrefix}Çakışan fiyat seçeneği " +
                $"{price.BaslangicTarihi:yyyy-MM-dd} → {price.BitisTarihi:yyyy-MM-dd} " +
                $"(bitiş hariç), gecelik {price.GecelikFiyat:0.##} TL.");
        }

        bool Overlap(VillaFiyatDonemi a, VillaFiyatDonemi b) =>
            a.BaslangicTarihi < b.BitisTarihi && b.BaslangicTarihi < a.BitisTarihi;

        var primary = direct.Where(x => x.BitisTarihi > today).Select(x => new VillaFiyatDonemi
        {
            BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
            BitisTarihi = x.BitisTarihi, GecelikFiyat = x.GecelikFiyat,
            ParaBirimi = "TRY", Kanit = x.Kanit
        }).DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList();

        // Tek bir geceye iki fiyat yazılamaz. Aynı düzeyde iki farklı
        // öneri varsa ilkini etiketle, diğerini tutarıyla önizlemede göster.
        bool PriceNeedsReview(VillaFiyatDonemi row) => NeedsReview(row.Kanit);

        var secondary = ai.OrderBy(PriceNeedsReview)
            .DistinctBy(x => (x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList();

        void AddGroup(List<VillaFiyatDonemi> group)
        {
            foreach (var row in group)
            {
                if (output.Any(other => Overlap(row, other)))
                {
                    if (!output.Any(other => other.GecelikFiyat == row.GecelikFiyat &&
                        other.BaslangicTarihi <= row.BaslangicTarihi &&
                        other.BitisTarihi >= row.BitisTarihi))
                        ShowAlternative(row);
                    continue;
                }

                if (!PriceNeedsReview(row) && group.Any(other =>
                        !ReferenceEquals(row, other) && Overlap(row, other) &&
                        other.GecelikFiyat != row.GecelikFiyat))
                    row.Kanit = ReviewPrefix + "Aynı tarih için farklı fiyatlar var. " + row.Kanit;

                output.Add(row);
            }
        }

        AddGroup(primary);
        var unverified = secondary.Where(PriceNeedsReview).ToList();
        AddGroup(secondary.Where(x => !PriceNeedsReview(x)).ToList());
        AddGroup(unverified);
        if (output.Count > 200) warnings.Add("V11: Fiyat önizlemesi 200 dönem ile sınırlı.");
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

    private const string Occupied = @"(?:dolu|booked|reserved|occupied|blocked|bloke|rezerve)";
    private const string Arrival = @"(?:giris|arrival|check in|checkin|start|baslangic)";
    private const string Departure = @"(?:cikis|departure|check out|checkout|end|bitis)";

    private static bool ReservationBoundary(string text, string direction)
    {
        // items-start ve justify-end gibi CSS ifadeleri bir rezervasyon sınırı olamaz.
        text = Regex.Replace(text, @"\b(?:items|self|content|text|justify|place|align|flex) (?:start|end)\b", " ");
        const string booking = @"(?:dolu|booked|reserved|occupied|blocked|rezerve|booking|reservation|rezervasyon|bloke)";
        return Regex.IsMatch(text,
            $@"\b(?:{booking} (?:day )?{direction}|{direction} {booking})\b");
    }

    private static bool Permission(string text, string direction)
    {
        if (Regex.IsMatch(text, $@"\b{direction} (?:yapilamaz|yasak|not allowed|disabled|false)\b"))
            return false;

        return Regex.IsMatch(text,
            $@"\b(?:(?:sadece|yalnizca|only|allow|can) {direction}|{direction} (?:yapilabilir|mumkun|izni|serbest|only|allowed|possible|available))\b");
    }

    private static HashSet<string> OccupiedLegend(string[] lines)
    {
        var entries = lines.Where(x => x.StartsWith("LEGEND ITEM | ", StringComparison.Ordinal))
            .Select(x => x.Split(" | ", StringSplitOptions.None))
            .Where(x => x.Length == 4)
            .SelectMany(x => x[3].Split(';').Select(color => new
            {
                Color = color.Trim(),
                IsFull = Regex.IsMatch(SemanticText(x[1]),
                    @"^(?:dolu|rezerve|booked|reserved|occupied|blocked|kapali)(?: gece| gun| tarih| gunler| tarihler| geceler)?$")
            }));
        return entries.Where(x => x.Color.StartsWith("rgb(", StringComparison.Ordinal) &&
                    x.Color is not ("rgb(255, 255, 255)" or "rgb(0, 0, 0)"))
            .GroupBy(x => x.Color).Where(g => g.All(x => x.IsFull))
            .Select(g => g.Key).ToHashSet();
    }

    private sealed class DaySignals
    {
        public bool Start;
        public bool End;
        public bool Full;
        public bool Available;
        public bool AllowIn;
        public bool AllowOut;
        public bool Color;
        public bool PermissionOnly => AllowIn != AllowOut && !Start && !End;
        public bool ConfirmedNight => (Full || Color) && !Available && !AllowIn && !AllowOut &&
            !Start && !End;
    }

    private static void ReadCell(string[] cell, DaySignals day, HashSet<string> colors)
    {
        // Bir sınıfın son kelimesi ile başka bir alanın ilk kelimesini birleştirme.
        foreach (var field in new[] { cell[1], cell[3], cell[4], cell[5] })
        {
            foreach (var part in field.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var text = SemanticText(part);
                if (text.Length == 0) continue;
                // Stil sınıflarındaki konum sözcüklerini ve olumsuz veri
                // niteliklerini bir dolu geceye dönüştürme.
                if (Regex.IsMatch(text,
                    @"\b(?:unbooked|not booked|not occupied|not reserved|not blocked|not full|dolu degil|dolu yok)\b"))
                    continue;
                var allowIn = Permission(text, @"(?:giris|check in|checkin)");
                var allowOut = Permission(text, @"(?:cikis|check out|checkout)");
                day.AllowIn |= allowIn;
                day.AllowOut |= allowOut;
                if (allowIn || allowOut) continue;

                if (Regex.IsMatch(text,
                    $@"\b(?:not|no|is not) {Occupied}\b|\b{Occupied} (?:false|0|degil|yok)\b|\b(?:not available|musait degil|available false)\b"))
                    continue;

                if (Regex.IsMatch(text, @"\b(?:musait|available|bos)\b"))
                    day.Available = true;

                day.Start |= ReservationBoundary(text, Arrival);
                day.End |= ReservationBoundary(text, Departure);
                day.Full |= Regex.IsMatch(text, $@"\b{Occupied}\b");
            }
        }

        // Yalnız tam hücrenin düz arka planı. Yarım gün gradyanı veya küçük
        // bir alt simge, bütün geceyi rezerve etmeye yetmez.
        var background = cell[6].Split(';', 3);
        if (background.Length >= 2 && background[0].StartsWith("bg=", StringComparison.Ordinal) &&
            background[1].Trim() == "image=none" && colors.Contains(background[0][3..]))
            day.Color = true;
    }

    private static Dictionary<DateOnly, DaySignals> ReadDays(string calendar)
    {
        var lines = calendar.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var colors = OccupiedLegend(lines);
        var days = new Dictionary<DateOnly, DaySignals>();
        foreach (var line in lines)
        {
            var cell = line.TrimEnd('\r').Split(" | ", StringSplitOptions.None);
            if (cell.Length != 7 || !TryDate(cell[0], out var date)) continue;
            if (!days.TryGetValue(date, out var day))
                days[date] = day = new DaySignals();
            ReadCell(cell, day, colors);
        }
        return days;
    }

    private static void ReadPermissions(Dictionary<DateOnly, DaySignals> days,
        List<VillaHamBloke> blocks, string? sourceUrl)
    {
        var limits = days.Where(x => x.Value.PermissionOnly || x.Value.Start || x.Value.End ||
                (x.Value.AllowIn && x.Value.AllowOut))
            .OrderBy(x => x.Key).ToArray();

        var villacim = Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) &&
            (uri.IdnHost is "www.villacim.com.tr" or "villacim.com.tr");

        for (var i = 1; i < limits.Length; i++)
        {
            var (from, left) = limits[i - 1];
            var (to, right) = limits[i];
            if (!left.PermissionOnly || !right.PermissionOnly || !left.AllowOut || !right.AllowIn)
                continue;

            // Mevcut misafir için çıkış izni, diğer rezervasyonun giriş
            // sınırıdır. Sonraki giriş izninin olduğu geceyi kapatma.
            var distance = to.DayNumber - from.DayNumber;
            if (distance > 1096) continue;

            var covered = true;
            var proven = distance > 1;
            var available = left.Available;
            for (var offset = 1; offset < distance; offset++)
            {
                if (!days.TryGetValue(from.AddDays(offset), out var middle))
                {
                    covered = false;
                    proven = false;
                    continue;
                }

                available |= middle.Available;
                proven &= middle.ConfirmedNight;
            }

            var reason = available ? "Aralıkta müsaitlik işareti de var."
                : !covered ? "Bazı ara günler okunamadı."
                : proven ? "Ara geceler dolu."
                : villacim ? "Villacım takviminde iki izin sınırı da görüldü."
                : "Ara gecelerin doluluğu ayrıca doğrulanamadı.";
            var review = available || !covered || (!proven && !villacim);

            blocks.Add(new VillaHamBloke
            {
                BaslangicTarihi = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                BitisTarihi = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                BitisTuru = "cikis",
                Kanit = (review ? ReviewPrefix : "") +
                    $"{from:yyyy-MM-dd} çıkış izni, {to:yyyy-MM-dd} giriş izni. {reason}"
            });
        }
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
            List<string> warnings, bool debug = false, string? sourceUrl = null)
    {
        var blocks = new List<VillaHamBloke>();
        var accepted = new List<VillaHamTakvimIsareti>();
        var days = ReadDays(calendar);
        var rejected = 0;

        void AddMark(DateOnly date, string kind, string evidence)
        {
            accepted.Add(new VillaHamTakvimIsareti
            {
                Tarih = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Durum = kind,
                Kanit = evidence
            });
        }

        // Sitenin kendi doluGiris/doluCikis yönleri olduğu gibi kalır.
        foreach (var (date, signal) in days)
        {
            if (signal.Start) AddMark(date, "giris", "Hücrede rezervasyon başlangıcı");
            if (signal.End) AddMark(date, "cikis", "Hücrede rezervasyon bitişi");
            if (signal.ConfirmedNight)
                AddMark(date, "dolu_gece", signal.Full
                    ? "Hücrede açık doluluk işareti"
                    : "Takvimde dolu olarak açıklanan tekil arka plan rengi");
        }

        foreach (var mark in markers)
        {
            if (mark == null || !TryDate(mark.Tarih, out var date) ||
                !days.TryGetValue(date, out var day))
            {
                rejected++;
                continue;
            }

            // AI yalnız ham yorum yapar. Aynı tarihteki kanıtla eşleşmeyen
            // yorumu otomatik olarak rezervasyon sınırına dönüştürme.
            var supported = mark.Durum switch
            {
                "giris" => day.Start,
                "cikis" => day.End,
                "giris_izni" => day.AllowIn,
                "cikis_izni" => day.AllowOut,
                "dolu_gece" => day.ConfirmedNight,
                _ => false
            };
            if (!supported) rejected++;
        }
        ReadPermissions(days, blocks, sourceUrl);
        if (debug)
        {
            var signals = days.Values;
            warnings.Add($"DEBUG V11 TAKVİM: gün={days.Count}, " +
                $"rezervasyon girişi={signals.Count(x => x.Start)}, çıkışı={signals.Count(x => x.End)}, " +
                $"giriş izni={signals.Count(x => x.AllowIn)}, çıkış izni={signals.Count(x => x.AllowOut)}, " +
                $"dolu gece={signals.Count(x => x.ConfirmedNight)}, " +
                $"lejantla doğrulanan gece={signals.Count(x => x.ConfirmedNight && !x.Full)}, " +
                $"izinlerden önizlenen aralık={blocks.Count}.");
        }

        // JSON kaydı birebir doğrulanmadığında, iki tarih ve doluluk
        // işareti bulunan öneriler inceleme etiketiyle listelenebilir.
        static string Flat(string value) => Regex.Replace(value, @"\s+", " ").Trim();
        var flatNetwork = Flat(network);
        foreach (var row in raw)
        {
            if (row == null || !TryDate(row.BaslangicTarihi, out var a) ||
                !TryDate(row.BitisTarihi, out var b) || a > b)
            {
                rejected++;
                continue;
            }

            var proof = Flat(row.Kanit ?? "");
            var apiRecord = proof.Length is > 0 and <= 2800 && IsOccupiedApiRecord(proof, a, b);
            var exact = apiRecord && flatNetwork.Contains(proof, StringComparison.Ordinal);
            var endKind = row.BitisTuru;
            var uncertainEnd = endKind == "bilinmiyor";
            if (uncertainEnd) endKind = a == b ? "son_gece" : "cikis";

            if (!exact)
            {
                var relatedRecord = apiRecord &&
                    flatNetwork.Contains(row.BaslangicTarihi!, StringComparison.Ordinal) &&
                    flatNetwork.Contains(row.BitisTarihi!, StringComparison.Ordinal);
                var relatedCells = days.TryGetValue(a, out var left) &&
                    days.TryGetValue(b, out var right) &&
                    (left.Start || left.ConfirmedNight || left.AllowOut) &&
                    (right.End || right.ConfirmedNight || right.AllowIn);
                // Örneğin farklı bir dilde veya düz metin olarak bildirilen
                // tarihli doluluk, JSON şemasına uymasa da öneri olabilir.
                var textEvidence = proof.Length is > 0 and <= 2800 &&
                    !proof.StartsWith('{') && !proof.StartsWith('[') &&
                    Regex.IsMatch(SemanticText(proof), $@"\b{Occupied}\b") &&
                    !Regex.IsMatch(SemanticText(proof),
                        @"\b(?:not|degil|false|yok|price|fiyat|gecelik|haftalik|try|tl)\b") &&
                    !proof.Contains('₺') &&
                    ((days.ContainsKey(a) && days.ContainsKey(b)) ||
                     (flatNetwork.Contains(row.BaslangicTarihi!, StringComparison.Ordinal) &&
                      flatNetwork.Contains(row.BitisTarihi!, StringComparison.Ordinal)));

                if (!relatedRecord && !relatedCells && !textEvidence)
                {
                    rejected++;
                    continue;
                }
            }

            var reason = exact ? "API kaydında doluluk ve iki tarih bulundu."
                : "Kaynakla kısmen eşleşen takvim önerisi.";
            if (uncertainEnd)
                reason += a == b ? " Tek gece varsayıldı." : " Bitiş hariç varsayıldı.";

            blocks.Add(new VillaHamBloke
            {
                BaslangicTarihi = row.BaslangicTarihi,
                BitisTarihi = row.BitisTarihi,
                BitisTuru = endKind,
                Kanit = (exact && !uncertainEnd ? "" : ReviewPrefix) + reason
            });
        }

        if (rejected > 0 && debug)
            warnings.Add($"DEBUG V11: {rejected} takvim işareti veya önerisi tarihle ve dolulukla eşleşmedi.");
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

        // Aynı tarihleri iki kez ekleme. Önce gerçek sınırları, sonra
        // doğrulanmış aralıkları, en son inceleme isteyen adayları kullan.
        foreach (var item in raw.OrderBy(x => NeedsReview(x?.Kanit)))
        {
            if (item == null || !TryRange(item.BaslangicTarihi, item.BitisTarihi,
                    item.BitisTuru, out var start, out var end))
            { rejected++; continue; }
            if (rows.Any(x => x.BaslangicTarihi < end && start < x.BitisTarihi))
            {
                if (end > today && !rows.Any(x => x.BaslangicTarihi <= start && end <= x.BitisTarihi))
                    warnings.Add($"{ReviewPrefix}Çakışan bloke önerisi {start:yyyy-MM-dd} → {end:yyyy-MM-dd}.");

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
            warnings.Add($"V11: {rejected} belirsiz/çelişkili veya eşleşmeyen takvim işareti/aralığı atlandı.");
        var result = MergeBlocks(rows.Where(x => x.BitisTarihi > today)
            .Select(x => new VillaBlokeDonemi
            {
                BaslangicTarihi = x.BaslangicTarihi < today ? today : x.BaslangicTarihi,
                BitisTarihi = x.BitisTarihi, Kanit = x.Kanit
            }));
        if (result.Count > 200) warnings.Add("V11: Bloke önizlemesi 200 dönem ile sınırlı.");
        return result.Take(200).ToList();
    }

    private static bool NeedsReview(string? evidence) =>
        evidence?.StartsWith(ReviewPrefix, StringComparison.Ordinal) == true;

    // [giriş, çıkış) aralıklarını birleştirir; aradaki boş günleri kapatmaz.
    internal static List<VillaBlokeDonemi> MergeBlocks(IEnumerable<VillaBlokeDonemi> blocks)
    {
        var result = new List<VillaBlokeDonemi>();
        foreach (var block in blocks.Where(x => x != null && x.BaslangicTarihi != default &&
                    x.BitisTarihi > x.BaslangicTarihi).OrderBy(x => x.BaslangicTarihi))
        {
            if (result.Count == 0 || block.BaslangicTarihi > result[^1].BitisTarihi ||
                (block.BaslangicTarihi == result[^1].BitisTarihi &&
                 NeedsReview(block.Kanit) != NeedsReview(result[^1].Kanit)))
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
            if (NeedsReview(block.Kanit) && !NeedsReview(last.Kanit))
                last.Kanit = ReviewPrefix + last.Kanit;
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
