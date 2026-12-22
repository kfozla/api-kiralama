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

    public Uri ValidateUrl(string url) => ValidatePublicUrl(url);

    internal static Uri ValidatePublicUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            url.Length > 8192 || uri.Scheme is not ("http" or "https") ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.HostNameType != UriHostNameType.Dns ||
            !uri.IdnHost.Contains('.') ||
            uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Herkese açık standart HTTP/HTTPS ilan adresi giriniz.");

        // Fragment ağ isteğine dahil edilmez.
        return new UriBuilder(uri) { Fragment = "" }.Uri;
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
            MaxConnectionsPerServer = 8,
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

    // Web verisini AI'a aktarırken kimlik bilgisi olabilecek açık alanları
    // maskele. Bu, herkese açık ilanlarda bile kesin PII temizliği garantisi değildir.
    internal static string Redact(string text)
    {
        try
        {
            text = Regex.Replace(text,
                """(?i)(["']?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|authorization|password|secret|session[_-]?id|csrf[_-]?token|email|phoneNumber|guestName|guestPhone|customerName|customerEmail)["']?\s*[:=]\s*)(["'])[^"'\r\n]*\2""",
                "$1\"[REDACTED]\"", RegexOptions.None, TimeSpan.FromSeconds(1));
            text = Regex.Replace(text,
                @"(?i)([?&](?:token|api[_-]?key|key|signature|session|auth|password|x-amz-[^=&\s]+)=)[^&\s""'<>]+",
                "$1[REDACTED]", RegexOptions.None, TimeSpan.FromSeconds(1));
            text = Regex.Replace(text, @"(?i)\bBearer\s+[A-Za-z0-9._~-]+",
                "Bearer [REDACTED]", RegexOptions.None, TimeSpan.FromSeconds(1));
            text = Regex.Replace(text,
                @"(?i)\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b",
                "[REDACTED_EMAIL]", RegexOptions.None, TimeSpan.FromSeconds(1));
            return text;
        }
        catch (RegexMatchTimeoutException)
        {
            return "[Kaynak güvenli biçimde temizlenemedi.]";
        }
    }

    internal static string DescribeUrl(Uri uri) =>
        uri.GetLeftPart(UriPartial.Path); // query/cookie/header AI'a gönderilmez

    // Basit kırpma: baş ve son korunur, kesildiği açıkça belirtilir.
    internal static string Clip(string text, int max)
    {
        if (text.Length <= max)
            return text;
        if (max < 100)
            return text[..Math.Max(0, max)];
        var half = (max - 40) / 2;
        return text[..half] + "\n[... içerik kısaltıldı ...]\n" + text[^half..];
    }

    internal static string DescribeHtml(string html, Uri uri, int max)
    {
        var document = new HtmlParser().ParseDocument(html);
        var builder = new StringBuilder();
        // Tam HTML ayrıca eklenecek: burada görünür metin + tabloları öne al.
        foreach (var row in document.QuerySelectorAll("tr"))
            builder.AppendLine(string.Join(" | ", row.QuerySelectorAll("th,td")
                .Select(c => c.TextContent.Trim())));

        foreach (var node in document.QuerySelectorAll("script,style,noscript"))
            node.Remove();

        builder.AppendLine(document.Body?.TextContent ?? "");
        return Clip(Redact(builder.ToString()), max);
    }

    internal static async Task<(HttpResponseMessage Response, Uri Url)> GetPublicAsync(
        HttpClient http, Uri target, CancellationToken ct, Uri? referrer = null,
        string? originHeader = null, string? accept = null)
    {
        for (var hop = 0; hop <= 5; hop++)
        {
            using var outgoing = new HttpRequestMessage(HttpMethod.Get, target);
            outgoing.Headers.UserAgent.ParseAdd(
                "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            if (referrer != null)
                outgoing.Headers.Referrer = new Uri(referrer.GetLeftPart(UriPartial.Authority) + "/");
            if (!string.IsNullOrWhiteSpace(originHeader))
                outgoing.Headers.TryAddWithoutValidation("Origin", originHeader);
            if (!string.IsNullOrWhiteSpace(accept))
                outgoing.Headers.TryAddWithoutValidation("Accept", accept);

            var response = await http.SendAsync(outgoing, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || hop == 5)
                    throw new HttpRequestException("Yönlendirme tamamlanamadı.");
                target = ValidatePublicUrl(new Uri(target, location).AbsoluteUri);
                continue;
            }

            return (response, target);
        }
        throw new HttpRequestException("Yönlendirme tamamlanamadı.");
    }

    public async Task<(string Url, string Text, bool Truncated, List<string> Warnings)> ReadAsync(
        string url, CancellationToken ct, bool includeInfo = true, bool includeCalendar = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        var target = ValidateUrl(url);
        var fetched = await GetPublicAsync(_http, target, timeout.Token);
        using var response = fetched.Response;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Kaynak site okunamadı. HTTP " + (int)response.StatusCode);
        if (response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
            throw new ArgumentException("Kaynak bir HTML villa sayfası olmalıdır.");

        var bytes = await ReadLimitedAsync(response.Content, 10 * 1024 * 1024, timeout.Token);
        var html = Encoding.UTF8.GetString(bytes);
        var limit = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:StaticChars", 130_000), 30_000, 600_000);
        var visible = DescribeHtml(html, fetched.Url, limit / 3);
        var raw = Redact(html);
        var facts = new List<string>();
        if (includeInfo)
        {
            try
            {
                var doc = new HtmlParser().ParseDocument(html);
                foreach (var script in doc.QuerySelectorAll("script:not([src])"))
                    facts.AddRange(VillaKaynakVeri.ScriptMapEvidence(script.TextContent));

                foreach (var el in doc.QuerySelectorAll("a[href], iframe[src]"))
                {
                    var pin = VillaKaynakVeri.MapEvidence(el.GetAttribute("href") ?? el.GetAttribute("src"), fetched.Url);
                    if (pin != null)
                        facts.Add(pin);
                }

                var permit = VillaKaynakVeri.ReadPermit(visible);
                if (permit != null)
                    facts.Add("T.C. Kültür ve Turizm Bakanlığı Belge No: " + permit);
            }
            catch (RegexMatchTimeoutException) { }
        }

        var output = string.Join("\n", facts.Distinct().Take(50)) +
            "\nSTATIC VISIBLE TEXT:\n" + visible +
            "\nSTATIC HTML (including inline scripts and hydration):\n" + Clip(raw, limit - visible.Length - 150);

        return (fetched.Url.AbsoluteUri, output, raw.Length + visible.Length > limit, new());
    }
}
