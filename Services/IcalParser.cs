using System.Globalization;

namespace api_kiralama.Services;

public record IcalKayit(
    string Uid,
    DateOnly Baslangic,
    DateOnly Bitis
);

public static class IcalParser
{
    public static List<IcalKayit> Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new FormatException("iCal içeriği boş.");

        // RFC 5545: Katlanmış satırları birleştir.
        var lines = new List<string>();

        foreach (var raw in content
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .TrimStart('\uFEFF')
            .Split('\n'))
        {
            if ((raw.StartsWith(" ") ||
                 raw.StartsWith("\t")) &&
                lines.Count > 0)
            {
                lines[^1] += raw[1..];
            }
            else
            {
                lines.Add(raw);
            }
        }

        if (!lines.Any(x => x == "BEGIN:VCALENDAR") ||
            !lines.Any(x => x == "END:VCALENDAR"))
        {
            throw new FormatException(
                "Geçerli VCALENDAR bulunamadı.");
        }

        var kayitlar = new List<IcalKayit>();

        var uids = new HashSet<string>(
            StringComparer.Ordinal);

        Dictionary<string, string>? current = null;

        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT")
            {
                if (current != null)
                    throw new FormatException(
                        "İç içe VEVENT bulundu.");

                current = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

                continue;
            }

            if (line == "END:VEVENT")
            {
                if (current == null)
                    throw new FormatException(
                        "Beklenmeyen END:VEVENT.");

                if (!current.TryGetValue(
                        "UID", out var uid) ||
                    string.IsNullOrWhiteSpace(uid))
                {
                    throw new FormatException(
                        "Etkinlik UID alanı eksik.");
                }

                if (uid.Length > 512 || !uids.Add(uid))
                {
                    throw new FormatException(
                        "Tekrarlanan veya geçersiz UID.");
                }

                // İlk sürümde recurrence desteklemiyoruz.
                if (current.ContainsKey("RRULE") ||
                    current.ContainsKey("RDATE") ||
                    current.ContainsKey("EXDATE") ||
                    current.ContainsKey("RECURRENCE-ID"))
                {
                    throw new NotSupportedException(
                        "Tekrarlayan iCal etkinlikleri " +
                        "henüz desteklenmiyor.");
                }

                if (current.ContainsKey("DURATION"))
                {
                    throw new NotSupportedException(
                        "DURATION desteklenmiyor.");
                }

                bool cancelled =
                    current.TryGetValue(
                        "STATUS", out var status) &&
                    status.Equals(
                        "CANCELLED",
                        StringComparison.OrdinalIgnoreCase);

                bool transparent =
                    current.TryGetValue(
                        "TRANSP", out var transp) &&
                    transp.Equals(
                        "TRANSPARENT",
                        StringComparison.OrdinalIgnoreCase);

                // İptal edilen veya müsaitlik kapatmayan
                // etkinlikleri bloke olarak kaydetmiyoruz.
                if (!cancelled && !transparent)
                {
                    var start = ReadDate(
                        current, "DTSTART", required: true);

                    // RFC: Tarihli etkinlikte DTEND yoksa
                    // varsayılan süre 1 gündür.
                    var end = ReadDate(
                        current, "DTEND", required: false)
                        ?? start!.Value.AddDays(1);

                    if (start!.Value >= end)
                    {
                        throw new FormatException(
                            "Etkinlik bitiş tarihi geçersiz.");
                    }

                    kayitlar.Add(new IcalKayit(
                        uid,
                        start.Value,
                        end));
                }

                current = null;
                continue;
            }

            if (current == null)
                continue;

            // Alarm alt bileşenlerini şimdilik reddet.
            if (line.StartsWith(
                "BEGIN:",
                StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException(
                    "İç içe iCal bileşeni desteklenmiyor.");
            }

            int colonIndex = line.IndexOf(':');

            if (colonIndex <= 0)
                continue;

            var left = line[..colonIndex];
            var value = line[(colonIndex + 1)..];

            var name = left.Split(';')[0];

            if (name.Equals(
                    "DTSTART",
                    StringComparison.OrdinalIgnoreCase) ||
                name.Equals(
                    "DTEND",
                    StringComparison.OrdinalIgnoreCase))
            {
                // DATE-TIME ile takvimi yanlış kapatmayalım.
                if (!left.Contains(
                    "VALUE=DATE",
                    StringComparison.OrdinalIgnoreCase) ||
                    left.Contains(
                    "VALUE=DATE-TIME",
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException(
                        "Yalnızca tüm gün DATE " +
                        "etkinlikleri destekleniyor.");
                }
            }

            if (!current.TryAdd(name, value))
            {
                throw new FormatException(
                    $"Tekrarlanan iCal alanı: {name}");
            }
        }

        if (current != null)
        {
            throw new FormatException(
                "Kapanmamış VEVENT bulundu.");
        }

        return kayitlar;
    }

    private static DateOnly? ReadDate(
        Dictionary<string, string> fields,
        string key,
        bool required)
    {
        if (!fields.TryGetValue(key, out var value))
        {
            if (required)
                throw new FormatException(
                    $"{key} alanı eksik.");

            return null;
        }

        if (!DateOnly.TryParseExact(
                value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            throw new FormatException(
                $"{key} tarihi geçersiz: {value}");
        }

        return date;
    }
}