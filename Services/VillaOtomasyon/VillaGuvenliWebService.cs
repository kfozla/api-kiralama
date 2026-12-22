using System.Net;
using System.Net.Sockets;
using System.Text;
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

    public async Task<(string Url, string Text, bool Truncated)> ReadAsync(
        string url, CancellationToken ct)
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
            return (uri.AbsoluteUri, source[..Math.Min(source.Length, maxChars)], source.Length > maxChars);
        }

        throw new ArgumentException("Kaynak yönlendirmesi tamamlanamadı.");
    }
}
