using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using AngleSharp.Html.Parser;
using AngleSharp.Dom;

namespace api_kiralama.Services.VillaOtomasyon;

public class VillaGuvenliWebService
{
    private readonly IConfiguration _configuration;
    private readonly HttpClient _http;

    public VillaGuvenliWebService(IConfiguration configuration, IHttpClientFactory factory)
    {
        _configuration = configuration;
        _http = factory.CreateClient("VillaWeb");
    }

    public Uri ValidateUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            url.Length > 2048 || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
            throw new ArgumentException("Standart HTTPS villa sayfası linki giriniz.");

        var hosts = _configuration.GetSection("VillaOtomasyon:AllowedHosts")
            .Get<string[]>() ?? Array.Empty<string>();

        if (!hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Bu kaynak siteye izin verilmemiş.");

        return uri;
    }

    // DNS çözümünden sonra doğrudan doğrulanmış IP'ye bağlanır.
    // IPv6 ilk sürümde desteklenmez. Özel ve ayrılmış IPv4 blokları engellenir.
    public static bool PublicIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = ip.GetAddressBytes();
        return b[0] is not (0 or 10 or 127) && b[0] < 224 &&
            !(b[0] == 100 && b[1] >= 64 && b[1] <= 127) &&
            !(b[0] == 169 && b[1] == 254) &&
            !(b[0] == 172 && b[1] >= 16 && b[1] <= 31) &&
            !(b[0] == 192 && (b[1] == 0 || b[1] == 168 ||
                (b[1] == 88 && b[2] == 99))) &&
            !(b[0] == 198 && (b[1] is 18 or 19 || (b[1] == 51 && b[2] == 100))) &&
            !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    public static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
                var ipv4 = addresses.Where(x => x.AddressFamily == AddressFamily.InterNetwork).ToArray();
                if (ipv4.Length == 0 || ipv4.Any(x => !PublicIpv4(x)))
                    throw new HttpRequestException("Kaynak IP adresine izin verilmedi.");

                foreach (var address in ipv4)
                {
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }

                throw new HttpRequestException("Kaynak siteye bağlantı kurulamadı.");
            }
        };
    }

    public static async Task<byte[]> ReadLimitedAsync(
        HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength > maxBytes)
            throw new ArgumentException("Kaynak dosyası boyut sınırını aşıyor.");

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var result = new MemoryStream();
        var buffer = new byte[8192];

        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (result.Length + read > maxBytes)
                throw new ArgumentException("Kaynak dosyası boyut sınırını aşıyor.");
            result.Write(buffer, 0, read);
        }

        return result.ToArray();
    }

    private static void AppendText(INode root, StringBuilder output)
    {
        // İteratif gezinti: çok derin HTML'de recursive stack overflow oluşmaz.
        var nodes = new Stack<INode>();
        nodes.Push(root);
        while (nodes.Count > 0)
        {
            var node = nodes.Pop();
            if (node.NodeType == NodeType.Text)
            {
                output.Append(node.TextContent).Append(' ');
                continue;
            }

            foreach (var child in node.ChildNodes.Reverse())
                nodes.Push(child);
        }
    }

    private const int ExtraLimit = 40_000;

    private static readonly Regex MapData = new(
        @"GeoCoordinates|google\s*\.\s*maps\s*\.\s*Marker|ymaps\s*\.\s*Placemark|\b(?:latitude|longitude|latlng|coordinates|markerPosition|placemark)\b",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

    private static readonly Regex CalendarData = new(
        @"booked[_-]?dates|unavailable[_-]?dates|closed[_-]?dates|occupied[_-]?dates|blocked[_-]?dates|reserved[_-]?dates|disabled[_-]?dates|availability|calendar|takvim|doluluk|reservationDates|occupied|unavailable|booked|blocked|doluTarih|kapaliTarih",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

    private static readonly Regex SensitiveData = new(
        @"api[_-]?key|access[_-]?token|authorization|password|secret|bearer\s|customer|guestName|phoneNumber|email|musteri|guestPhone",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

    private static void AppendExtra(StringBuilder output, string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || output.Length >= ExtraLimit)
            return;

        // Anahtar/kimlik bilgisi içerebilen parçaları modele iletme.
        if (SensitiveData.IsMatch(value))
            return;

        var text = "\n" + label + "\n" + value + "\n";
        if (text.Length <= ExtraLimit - output.Length)
            output.Append(text);
    }

    private static void CollectEmbedded(
        IDocument document, Uri uri, bool includeInfo, bool includeCalendar,
        StringBuilder output)
    {
        if (!includeInfo && !includeCalendar)
            return;

        if (includeInfo)
        {
            // Belge etiketi header/footer içinde de bulunabilir.
            var bodyText = new StringBuilder();
            if (document.Body != null)
                AppendText(document.Body, bodyText);

            var permit = VillaKaynakVeri.ReadPermit(bodyText.ToString());
            if (permit != null)
                AppendExtra(output, "Villa izin belgesi:",
                    "T.C. Kültür ve Turizm Bakanlığı Belge No: " + permit);

            var pins = new HashSet<string>();
            foreach (var item in document.QuerySelectorAll(
                "iframe[src],a[href],img[src],[data-href],[data-url],[data-src],[data-map-url]"))
            {
                foreach (var attr in new[] { "href", "src", "data-href", "data-url", "data-src", "data-map-url" })
                {
                    var pin = VillaKaynakVeri.MapEvidence(item.GetAttribute(attr), uri);
                    if (pin != null)
                        pins.Add(pin);
                }
            }

            foreach (var script in document.QuerySelectorAll("script:not([src])"))
            {
                try
                {
                    foreach (var pin in VillaKaynakVeri.ScriptMapEvidence(script.TextContent))
                        pins.Add(pin);
                }
                catch (RegexMatchTimeoutException) { }
            }

            foreach (var pin in pins)
                AppendExtra(output, "Yandex villa işaretçisi:", pin);
        }

        if (includeCalendar)
        {
            var nights = VillaKaynakVeri.CalendarCells(document).ToHashSet();

            // İlanın gömülü takvim dizileri, açık tarih ve doluluk anahtarı varsa.
            foreach (var script in document.QuerySelectorAll("script:not([src])"))
            {
                try
                {
                    foreach (var night in VillaKaynakVeri.CalendarArrays(script.TextContent))
                        nights.Add(night);
                }
                catch (RegexMatchTimeoutException) { }
            }

            foreach (var night in nights.OrderBy(x => x).Take(1096))
                AppendExtra(output, "Calendar explicit occupied night:", night);
        }

        foreach (var element in document.QuerySelectorAll(
                     "[data-lat],[data-lng],[data-latitude],[data-longitude],[data-coordinates]," +
                     "[data-booked-dates],[data-unavailable-dates],[data-blocked-dates]," +
                     "[data-closed-dates],[data-calendar],[data-availability],[data-disabled-dates]"))
        {
            var parts = element.Attributes.Where(a => a.Name.StartsWith("data-") &&
                ((includeInfo && MapData.IsMatch(a.Name)) ||
                 (includeInfo && (a.Name is "data-lat" or "data-lng")) ||
                 (includeCalendar && CalendarData.IsMatch(a.Name))))
                .Select(a => a.Name + "=" + a.Value);

            AppendExtra(output, "HTML data attributes:", string.Join(" | ", parts));
        }

        // Harici JavaScript çalıştırılmaz. Sadece sayfanın içine gömülü veri incelenir.
        foreach (var script in document.QuerySelectorAll("script:not([src])"))
        {
            if (output.Length >= ExtraLimit)
                break;

            var value = script.TextContent;
            if (value.Length == 0)
                continue;

            try
            {
                var relevant = (includeInfo && MapData.IsMatch(value)) ||
                               (includeCalendar && CalendarData.IsMatch(value));
                if (!relevant)
                    continue;

                if (value.Length <= 12_000)
                {
                    AppendExtra(output, "Embedded script data:", value);
                    continue;
                }

                // Büyük scriptlerde her anahtar çevresinden sınırlı bir parça al.
                var matches = new List<System.Text.RegularExpressions.Match>();
                if (includeInfo)
                    matches.AddRange(MapData.Matches(value).Cast<System.Text.RegularExpressions.Match>().Take(20));
                if (includeCalendar)
                    matches.AddRange(CalendarData.Matches(value).Cast<System.Text.RegularExpressions.Match>().Take(20));

                var previousEnd = 0;
                foreach (var match in matches.OrderBy(m => m.Index))
                {
                    var start = Math.Max(0, match.Index - 200);
                    var end = Math.Min(value.Length, match.Index + 3500);
                    if (start < previousEnd)
                        continue;
                    AppendExtra(output, "Embedded script excerpt:", value[start..end]);
                    previousEnd = end;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Tek bir yoğun script diğer verileri engellemesin.
            }
        }
    }

    // Yalnızca yönetici tarafından önceden doğrulanmış, herkese açık JSON GET
    // kaynakları. İlanın kendisi yeni bir URL veya HTTP metodu belirleyemez.
    private async Task CollectPublicJsonAsync(
        Uri page, bool includeInfo, bool includeCalendar, StringBuilder output,
        List<string> warnings, CancellationToken ct, CancellationToken callerToken)
    {
        var foundCalendarSource = false;
        var attempts = 0;
        foreach (var config in _configuration.GetSection("VillaOtomasyon:PublicJsonSources")
                     .GetChildren().Take(12))
        {
            var host = config["Host"];
            var kind = config["Kind"];
            var template = config["PathTemplate"];

            if (!string.Equals(host, page.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(template) ||
                !template.StartsWith("/", StringComparison.Ordinal) ||
                template.StartsWith("//", StringComparison.Ordinal) ||
                !((includeCalendar && kind == "calendar") || (includeInfo && kind == "map")))
                continue;

            if (attempts++ >= 3)
                break;

            if (kind == "calendar")
                foundCalendarSource = true;

            try
            {
                var slug = page.AbsolutePath.TrimEnd('/').Split('/').Last();
                var path = template.Replace("{slug}", Uri.EscapeDataString(Uri.UnescapeDataString(slug)));
                if (path.Contains('{') || path.Contains('}'))
                    throw new ArgumentException("JSON kaynak şablonu geçersiz.");

                var uri = ValidateUrl(new Uri(page, path).AbsoluteUri);
                if (!string.Equals(uri.IdnHost, page.IdnHost, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("JSON kaynağı aynı siteye ait olmalı.");

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("NastariaVillaImport/1.0");
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!response.IsSuccessStatusCode ||
                    !(mediaType == "application/json" || (mediaType?.EndsWith("+json") ?? false)))
                    throw new InvalidOperationException("JSON kaynağı okunamadı.");

                var bytes = await ReadLimitedAsync(response.Content, 256 * 1024, timeout.Token);
                using var json = JsonDocument.Parse(bytes);
                var data = JsonSerializer.Serialize(json.RootElement);
                if (data.Length > ExtraLimit - output.Length || SensitiveData.IsMatch(data))
                    throw new InvalidOperationException("JSON kaynak verisi aktarıma uygun değil.");

                if (kind == "calendar" && template.Contains("{slug}", StringComparison.Ordinal))
                    foreach (var night in VillaKaynakVeri.CalendarArrays(data).Distinct())
                        AppendExtra(output, "Calendar explicit occupied night:", night);

                AppendExtra(output, "Verified configured public " + kind + " JSON:", data);
            }
            catch (Exception ex) when (!callerToken.IsCancellationRequested &&
                ex is HttpRequestException or ArgumentException or InvalidOperationException
                    or JsonException or OperationCanceledException or RegexMatchTimeoutException)
            {
                warnings.Add("Yapılandırılmış " + kind + " JSON kaynağı okunamadı; veri tahmin edilmedi.");
            }
        }

        if (includeCalendar && !foundCalendarSource)
            warnings.Add("Canlı takvim API kaynağı tanımlı değil; yalnızca ilanın HTML ve gömülü takvim verileri incelendi.");
    }

    // Dinamik HTML de aynı metin ve kanıt filtresinden geçirilir.
    internal static string ExtractRenderedHtml(string html, Uri uri,
        bool includeInfo, bool includeCalendar)
    {
        var document = new HtmlParser().ParseDocument(html);
        var extra = new StringBuilder();
        CollectEmbedded(document, uri, includeInfo, includeCalendar, extra);

        foreach (var item in document.QuerySelectorAll(
                     "script,style,noscript,iframe,nav,footer,header"))
            item.Remove();

        var output = new StringBuilder();
        foreach (var row in document.QuerySelectorAll("tr"))
            output.AppendLine(string.Join(" | ", row.QuerySelectorAll("th,td")
                .Select(c => c.TextContent.Trim())));

        if (document.Body != null)
            AppendText(document.Body, output);

        var text = output.ToString();
        return extra.ToString() + "\n" + text[..Math.Min(text.Length, 35_000)];
    }

    internal static bool RelevantBrowserData(string data, bool info, bool calendar)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > 30_000 ||
            SensitiveData.IsMatch(data))
            return false;

        return (info && MapData.IsMatch(data)) ||
               (calendar && CalendarData.IsMatch(data));
    }

    public async Task<(string Url, string Text, bool Truncated, List<string> Warnings)> ReadAsync(
        string url, CancellationToken ct, bool includeInfo = true, bool includeCalendar = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var uri = ValidateUrl(url);

        for (int redirect = 0; redirect <= 3; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("NastariaVillaImport/1.0");
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location == null || redirect == 3)
                    throw new ArgumentException("Kaynak yönlendirmesi geçersiz.");
                uri = ValidateUrl(new Uri(uri, response.Headers.Location).AbsoluteUri);
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Kaynak site okunamadı. HTTP " + (int)response.StatusCode);

            if (response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                throw new ArgumentException("Kaynak bir HTML villa sayfası olmalıdır.");

            var bytes = await ReadLimitedAsync(response.Content, 3 * 1024 * 1024, timeout.Token);
            var html = Encoding.UTF8.GetString(bytes);
            var document = new HtmlParser().ParseDocument(html);
            var output = new StringBuilder();
            var warnings = new List<string>();
            var extra = new StringBuilder();
            CollectEmbedded(document, uri, includeInfo, includeCalendar, extra);
            await CollectPublicJsonAsync(uri, includeInfo, includeCalendar, extra,
                warnings, timeout.Token, ct);

            // Şema verileri ve tablo satırları tarih/fiyat bağlamını korur.
            foreach (var script in document.QuerySelectorAll("script[type='application/ld+json']"))
                output.AppendLine(script.TextContent);

            foreach (var item in document.QuerySelectorAll("script,style,noscript,iframe,nav,footer,header"))
                item.Remove();

            foreach (var row in document.QuerySelectorAll("tr"))
                output.AppendLine(string.Join(" | ", row.QuerySelectorAll("th,td").Select(c => c.TextContent.Trim())));

            if (document.Body != null)
                AppendText(document.Body, output);
            var source = output.ToString();
            if (string.IsNullOrWhiteSpace(source))
                throw new InvalidOperationException("Sayfada okunabilir içerik bulunamadı.");

            const int maxChars = 90_000;
            return (uri.AbsoluteUri,
                extra.ToString() + "\n" + source[..Math.Min(source.Length, maxChars)],
                source.Length > maxChars || extra.Length >= ExtraLimit, warnings);
        }

        throw new ArgumentException("Kaynak yönlendirmesi tamamlanamadı.");
    }
}
