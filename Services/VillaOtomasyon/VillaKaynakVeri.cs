using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Microsoft.AspNetCore.WebUtilities;
using api_kiralama.Dtos;

namespace api_kiralama.Services.VillaOtomasyon;

// Yapay zekadan bağımsız, açık kaynak kanıtlarını ayrıştırır.
internal static class VillaKaynakVeri
{
    private static readonly Regex Permit = new(
        @"(?:T\s*\.?\s*C\s*\.?\s*)?Kültür\s+ve\s+Turizm\s+Bakanlığı\s*(?:Turizm\s+Amaçlı\s+Kiralama\s+İzin\s*)?Belge\s*(?:No(?:su)?|Numarası)\s*[.:：]?\s*(?<no>\d{2}\s*-\s*\d+)(?![\p{L}\p{N}/-])|Turizm\s+Amaçlı\s+Kiralama\s+İzin\s+Belge(?:si)?\s*(?:No(?:su)?|Numarası)\s*[.:：]?\s*(?<no>\d{2}\s*-\s*\d+)(?![\p{L}\p{N}/-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    internal static string? ReadPermit(string source)
    {
        var values = Permit.Matches(source).Cast<Match>()
            .Select(m => Regex.Replace(m.Groups["no"].Value, @"\s+", ""))
            .Distinct().Take(2).ToList();

        return values.Count == 1 ? values[0] : null;
    }

    private static bool TryPair(string value, bool longitudeFirst,
        out (double Lat, double Lon) pair)
    {
        pair = default;
        var match = Regex.Match(value.Trim(),
            @"^(?<a>[+-]?\d{1,3}\.\d+)\s*,\s*(?<b>[+-]?\d{1,3}\.\d+)(?:,[a-zA-Z0-9_-]+)?$");

        if (!match.Success ||
            !double.TryParse(match.Groups["a"].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var a) ||
            !double.TryParse(match.Groups["b"].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var b))
            return false;

        pair = longitudeFirst ? (b, a) : (a, b);
        return pair.Lat is >= -90 and <= 90 && pair.Lon is >= -180 and <= 180;
    }

    // Yandex bağlantısı yalnızca okunur; dış istekte bulunulmaz.
    internal static string? MapEvidence(string? raw, Uri origin)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192 ||
            !Uri.TryCreate(origin, raw, out var map) || map.Scheme != "https" ||
            !map.IsDefaultPort || map.UserInfo.Length != 0)
            return null;

        var host = map.IdnHost.ToLowerInvariant();

        if (host is not ("yandex.com" or "yandex.ru" or "yandex.com.tr" or
            "maps.yandex.com" or "maps.yandex.ru" or "maps.yandex.com.tr"))
            return null;

        if (!map.AbsolutePath.StartsWith("/maps", StringComparison.OrdinalIgnoreCase) &&
            !host.StartsWith("maps.", StringComparison.Ordinal))
            return null;

        var query = QueryHelpers.ParseQuery(map.Query);
        (double Lat, double Lon) pair = default;
        var found = false;

        foreach (var key in new[] { "pt", "whatshere[point]" })
        {
            if (!query.TryGetValue(key, out var value))
                continue;

            if (value.Count != 1 || !TryPair(value.ToString(), true, out var next))
                return null;

            if (found && pair != next)
                return null;

            pair = next;
            found = true;
        }

        // Koordinatla arama yapan Yandex Maps URL'si: lat,lon.
        if (!found && query.TryGetValue("text", out var text) && text.Count == 1)
            found = TryPair(text.ToString(), false, out pair);

        // Yandex JS API'nin "Yandex ile aç" bağlantısı:
        // rtext=~36.267304,29.397906 (boş başlangıç, tek hedef).
        // Birden çok durağı veya kullanıcı başlangıç noktasını kabul etme.
        if (!found && query.TryGetValue("mode", out var mode) &&
            mode.ToString() == "routes" &&
            query.TryGetValue("rtext", out var route) && route.Count == 1)
        {
            var destination = route.ToString();
            if (destination.StartsWith("~", StringComparison.Ordinal) &&
                !destination[1..].Contains('~'))
                found = TryPair(destination[1..], false, out pair);
        }

        // ll yalnızca merkezdir; tek başına konum olarak varsayılmaz.
        if (!found)
            return null;

        return FormattableString.Invariant(
            $"NASTARIA_MAP_PIN latitude={pair.Lat:R} longitude={pair.Lon:R}");
    }

    internal static IEnumerable<string> ScriptMapEvidence(string script)
    {
        if (script.Length > 500_000)
            yield break;

        // ymaps.Placemark([lat, lon]) doğrudan villa işaretçisidir.
        // Haritanın center alanı veya coordorder ayarı varsa tahmin etme.
        if (script.Contains("coordorder", StringComparison.OrdinalIgnoreCase))
            yield break;

        // Sitede doğrudan ilan koordinatı olarak tanımlanan window.mapData.
        foreach (Match map in Regex.Matches(script,
            @"\b(?:window\s*\.\s*)?mapData\s*=\s*\{(?<body>[^{}]{1,3000})\}",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250)))
        {
            var body = map.Groups["body"].Value;
            var lat = Regex.Match(body, """(?:^|,|\s)["']?(?:lat|latitude)["']?\s*:\s*["']?(?<n>[+-]?\d{1,3}\.\d+)""", RegexOptions.IgnoreCase);
            var lon = Regex.Match(body, """(?:^|,|\s)["']?(?:lon|lng|longitude)["']?\s*:\s*["']?(?<n>[+-]?\d{1,3}\.\d+)""", RegexOptions.IgnoreCase);
            if (lat.Success && lon.Success &&
                TryPair(lat.Groups["n"].Value + "," + lon.Groups["n"].Value, false, out var pair))
                yield return FormattableString.Invariant(
                    $"NASTARIA_MAP_PIN latitude={pair.Lat:R} longitude={pair.Lon:R}");
        }

        var patterns = new[]
        {
            @"\bymaps\s*\.\s*Placemark\s*\(\s*\[\s*(?<lat>[+-]?\d{1,3}\.\d+)\s*,\s*(?<lon>[+-]?\d{1,3}\.\d+)\s*\]",
            // Harita merkezi ancak aynı değişkenin getCenter() sonucu açıkça
            // Placemark'a verilmişse işaretçi kanıtı olur.
            """(?<map>[$\w]+)\s*=\s*(?:new\s+)?ymaps\.Map\s*\(\s*[^,]{1,100},\s*\{[^}]{0,2000}?["']?center["']?\s*:\s*\[\s*(?<lat>[+-]?\d{1,3}\.\d+)\s*,\s*(?<lon>[+-]?\d{1,3}\.\d+)\s*\][\s\S]{0,6000}?ymaps\.Placemark\s*\(\s*\k<map>\.getCenter\s*\(\s*\)""",
            """ymaps\.GeoObject\s*\(\s*\{[^}]{0,1200}?geometry\s*:\s*\{[^}]{0,300}?type\s*:\s*["']Point["'][^}]{0,300}?coordinates\s*:\s*\[\s*(?<lat>[+-]?\d{1,3}\.\d+)\s*,\s*(?<lon>[+-]?\d{1,3}\.\d+)\s*\]"""
        };

        foreach (var pattern in patterns)
        {
            foreach (Match match in Regex.Matches(script, pattern,
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)))
            {
                if (TryPair(match.Groups["lat"].Value + "," +
                    match.Groups["lon"].Value, false, out var pair))
                    yield return FormattableString.Invariant(
                        $"NASTARIA_MAP_PIN latitude={pair.Lat:R} longitude={pair.Lon:R}");
            }
        }
    }

    internal static (double Lat, double Lon)? ReadMap(string source)
    {
        var pairs = new HashSet<(double Lat, double Lon)>();

        foreach (Match match in Regex.Matches(source,
            @"NASTARIA_MAP_PIN latitude=(?<lat>[+-]?\d+(?:\.\d+)?) longitude=(?<lon>[+-]?\d+(?:\.\d+)?)"))
        {
            if (double.TryParse(match.Groups["lat"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(match.Groups["lon"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var lon) &&
                lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
                pairs.Add((lat, lon));
        }

        return pairs.Count == 1 ? pairs.Single() : null;
    }

    internal static bool HasMapEvidence(string source) =>
        source.Contains("NASTARIA_MAP_PIN latitude=", StringComparison.Ordinal);

    // Kalkanvilla tarih tablosunda "~" ile gösterilen son gün son gecedir.
    // Modelin bazen son günü, bazen ertesi günü döndürmesinden bağımsız.
    internal static void NormalizeKalkanPrice(VillaFiyatDonemi row, string url, string source)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.IdnHost is not ("kalkanvilla.org" or "www.kalkanvilla.org") ||
            string.IsNullOrWhiteSpace(row.Kanit))
            return;

        var evidence = Regex.Replace(row.Kanit.Trim(), @"\s+", " ");
        if (!source.Contains(evidence, StringComparison.OrdinalIgnoreCase))
            return;

        var match = Regex.Match(evidence,
            @"(?<start>\d{1,2}\s+\p{L}+\s+\d{4})\s*~\s*(?<end>\d{1,2}\s+\p{L}+\s+\d{4})");

        if (!match.Success)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        if (!DateOnly.TryParseExact(match.Groups["start"].Value, "d MMMM yyyy", tr,
                DateTimeStyles.AllowWhiteSpaces, out var start) ||
            !DateOnly.TryParseExact(match.Groups["end"].Value, "d MMMM yyyy", tr,
                DateTimeStyles.AllowWhiteSpaces, out var end) ||
            end < start || end == DateOnly.MaxValue)
            return;

        row.BaslangicTarihi = start;
        row.BitisTarihi = end.AddDays(1);
    }

    private static readonly Regex Occupied = new(
        @"(?:^|[\s_-])(?:booked|reserved|occupied|blocked|dolu|kapalı|kapali)(?:$|[\s_-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WrongDate = new(
        @"(?:^|[\s_-])(?:past|checkout|check-out|arrival|departure|other-month|prev-month|next-month)(?:$|[\s_-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool TryDate(string? raw, out DateOnly day)
    {
        day = default;
        return raw != null && DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    internal static string NightEvidence(DateOnly day) =>
        $"NASTARIA_OCCUPIED_NIGHT {day:yyyy-MM-dd}";

    internal static IEnumerable<string> CalendarCells(IDocument document)
    {
        var selector = ".fc,.ui-datepicker,.flatpickr-calendar,.daterangepicker," +
            "[data-calendar],[id*='calendar' i],[class*='calendar' i]," +
            "[id*='takvim' i],[class*='takvim' i],[id*='availability' i]," +
            "[class*='availability' i]";

        var days = new HashSet<DateOnly>();

        foreach (var root in document.QuerySelectorAll(selector).Take(40))
        {
            foreach (var attribute in new[] { "data-booked-dates", "data-reserved-dates",
                "data-occupied-dates", "data-blocked-dates", "data-closed-dates" })
            {
                var rawArray = root.GetAttribute(attribute);
                if (rawArray != null)
                    foreach (var fact in CalendarArrays(attribute[5..] + "=" + rawArray))
                        if (TryDate(fact.Split(' ').Last(), out var date))
                            days.Add(date);
            }

            foreach (var cell in root.QuerySelectorAll(
                "[data-date],[data-day],[data-full-date],[datetime],td").Take(500))
            {
                var state = string.Join(" ", new[] {
                    cell.GetAttribute("class"), cell.GetAttribute("data-status"),
                    cell.GetAttribute("data-state"), cell.GetAttribute("aria-label"),
                    cell.GetAttribute("title")
                });

                if (!Occupied.IsMatch(state) || WrongDate.IsMatch(state) ||
                    Regex.IsMatch(state, @"\b(?:not|un)\s*[-_]?\s*(?:booked|reserved|occupied|blocked)\b",
                        RegexOptions.IgnoreCase))
                    continue;

                var raw = cell.GetAttribute("data-date") ??
                    cell.GetAttribute("data-full-date") ??
                    cell.GetAttribute("datetime") ?? cell.GetAttribute("data-day");

                if (TryDate(raw, out var day))
                    days.Add(day);
            }
        }

        return days.OrderBy(d => d).Take(1096).Select(NightEvidence);
    }

    // Yalnızca açık isimli, tamamı ISO tarih dizisi olan veri.
    // disabledDates/unavailableDates genel giriş kısıtı da olabileceği için alınmaz.
    internal static IEnumerable<string> CalendarArrays(string value)
    {
        if (value.Length > 500_000)
            yield break;

        var matches = Regex.Matches(value,
            """(?<![\w-])["']?(?:booked|reserved|occupied|blocked|closed)[_-]?dates["']?\s*[:=]\s*\[(?<items>[^\[\]]{1,30000})\]""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(250));

        foreach (Match match in matches)
        {
            var dates = new List<DateOnly>();
            var valid = true;

            foreach (var field in match.Groups["items"].Value.Split(','))
            {
                var part = field.Trim();
                if (part.Length < 2 || (part[0] != '\'' && part[0] != '"') ||
                    part[^1] != part[0] || !TryDate(part[1..^1], out var day))
                {
                    valid = false;
                    break;
                }
                dates.Add(day);
            }

            if (valid)
                foreach (var day in dates.Distinct().Take(1096))
                    yield return NightEvidence(day);
        }
    }

    internal static List<VillaBlokeDonemi> ReadNights(string source, DateOnly today)
    {
        var days = new SortedSet<DateOnly>();

        foreach (Match match in Regex.Matches(source, @"NASTARIA_OCCUPIED_NIGHT (?<date>\d{4}-\d{2}-\d{2})"))
        {
            if (TryDate(match.Groups["date"].Value, out var day) &&
                day >= today && day.DayNumber - today.DayNumber <= 1096)
                days.Add(day);
        }

        var result = new List<VillaBlokeDonemi>();

        foreach (var day in days)
        {
            var last = result.LastOrDefault();
            if (last != null && last.BitisTarihi == day)
            {
                last.BitisTarihi = day.AddDays(1);
                last.Kanit = $"Takvimde doğrulanan dolu geceler: {last.BaslangicTarihi:yyyy-MM-dd} – {day:yyyy-MM-dd}";
            }
            else
            {
                result.Add(new VillaBlokeDonemi
                {
                    BaslangicTarihi = day,
                    BitisTarihi = day.AddDays(1),
                    Kanit = NightEvidence(day)
                });
            }
        }

        return result;
    }
}
