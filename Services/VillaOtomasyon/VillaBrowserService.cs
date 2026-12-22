using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace api_kiralama.Services.VillaOtomasyon;

// Chromium yalnızca HTML analizinden eksik kalan veriler için kullanılır.
// Tüm HTTP trafiği mevcut DNS/IP kontrolü olan VillaWeb istemcisinden geçer.
public class VillaBrowserService
{
    private static readonly SemaphoreSlim Slots = new(1, 1);
    private readonly IConfiguration _configuration;
    private readonly VillaGuvenliWebService _web;
    private readonly HttpClient _http;

    public VillaBrowserService(
        IConfiguration configuration,
        VillaGuvenliWebService web,
        IHttpClientFactory factory)
    {
        _configuration = configuration;
        _web = web;
        _http = factory.CreateClient("VillaWeb");
    }

    public bool Enabled =>
        _configuration.GetValue<bool>("VillaOtomasyon:Browser:Enabled");

    public async Task<(string Text, List<string> Warnings)> ReadAsync(
        string url, bool info, bool calendar, CancellationToken ct)
    {
        var warnings = new List<string>();

        if (!Enabled)
            return ("", new() { "Playwright dinamik analiz kapalı." });

        if (!await Slots.WaitAsync(0, ct))
            return ("", new() { "Playwright meşgul; statik analiz korundu." });

        try
        {
            return await ReadCoreAsync(url, info, calendar, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
               (ex is PlaywrightException or OperationCanceledException or
                HttpRequestException or InvalidOperationException or IOException))
        {
            warnings.Add("Playwright dinamik analiz tamamlanamadı; ilk analiz korundu. Chromium kurulumu, sandbox ve süre sınırını kontrol edin.");
            return ("", warnings);
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<(string Text, List<string> Warnings)> ReadCoreAsync(
        string url, bool info, bool calendar, CancellationToken ct)
    {
        var origin = _web.ValidateUrl(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var resourceHosts = _configuration
            .GetSection("VillaOtomasyon:Browser:ResourceHosts")
            .Get<string[]>() ?? Array.Empty<string>();

        var networkData = new ConcurrentQueue<string>();
        var capturedChars = 0;
        var requestCount = 0;
        long totalBytes = 0;
        var blockedCount = 0;

        using var playwright = await Playwright.CreateAsync();

        // Proxy/DNS engeli ikinci savunma katmanıdır. Asıl bağlantı Route
        // handler içinde doğrulanmış ve IP'ye sabitlenmiş HttpClient ile yapılır.
        // Chromium'a OpenAI, AWS ve DB env değerlerini miras bırakma.
        var browserEnv = new Dictionary<string, string>();

        foreach (var key in new[] { "PATH", "HOME", "LANG", "LC_ALL", "TMPDIR",
                     "XDG_RUNTIME_DIR", "FONTCONFIG_PATH", "FONTCONFIG_FILE" })
        {
            var value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(value))
                browserEnv[key] = value;
        }

        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ChromiumSandbox = true,
            Timeout = 12_000,
            Env = browserEnv,
            Proxy = new Proxy { Server = "http://127.0.0.1:1", Bypass = "<-loopback>" },
            Args = new[]
            {
                "--host-resolver-rules=MAP * ~NOTFOUND",
                "--disable-quic",
                "--disable-background-networking",
                "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
                "--disable-features=WebTransport"
            }
        });

        await using var context = await browser.NewContextAsync(new()
        {
            ServiceWorkers = ServiceWorkerPolicy.Block,
            AcceptDownloads = false,
            Locale = "tr-TR",
            TimezoneId = "Europe/Istanbul",
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });

        // WebSocket'i sunucuya bağlamadan yerel olarak kapat.
        await context.RouteWebSocketAsync("**/*", async ws =>
        {
            try { await ws.CloseAsync(); } catch (PlaywrightException) { }
        });

        await context.RouteAsync("**/*", async route =>
        {
            try
            {
                var request = route.Request;

                if (token.IsCancellationRequested ||
                    Interlocked.Increment(ref requestCount) > 120 ||
                    Interlocked.Read(ref totalBytes) >= 16 * 1024 * 1024 ||
                    request.Method != "GET" ||
                    !TryValidateResource(request.Url, origin, resourceHosts, out var target) ||
                    request.ResourceType is not ("document" or "script" or "stylesheet" or "xhr" or "fetch"))
                {
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                // Farklı hosta sadece açıkça izin verilmiş script/style gönder.
                var sameHost = target!.IdnHost.Equals(origin.IdnHost,
                    StringComparison.OrdinalIgnoreCase);

                if (!sameHost && request.ResourceType is not ("script" or "stylesheet"))
                {
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                // Başka ilanlara veya sayfalara gezinmeyi engelle.
                if (request.ResourceType == "document" &&
                    target.AbsoluteUri != origin.AbsoluteUri)
                {
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                using var perRequest = CancellationTokenSource.CreateLinkedTokenSource(token);
                perRequest.CancelAfter(TimeSpan.FromSeconds(8));

                using var outgoing = new HttpRequestMessage(HttpMethod.Get, target);
                outgoing.Headers.UserAgent.ParseAdd("NastariaVillaImport/1.0");

                if (request.ResourceType is "xhr" or "fetch")
                {
                    outgoing.Headers.Accept.ParseAdd("application/json, text/plain, */*");
                    outgoing.Headers.Referrer = origin;
                    outgoing.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                }

                // Cookie, Authorization, istemci header'ları, POST ve redirect aktarma yok.
                using var response = await _http.SendAsync(outgoing,
                    HttpCompletionOption.ResponseHeadersRead, perRequest.Token);

                if (!response.IsSuccessStatusCode)
                {
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                var bytes = await VillaGuvenliWebService.ReadLimitedAsync(
                    response.Content, 3 * 1024 * 1024, perRequest.Token);

                if (Interlocked.Add(ref totalBytes, bytes.Length) > 16 * 1024 * 1024)
                {
                    await route.AbortAsync();
                    return;
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (sameHost && (request.ResourceType is "xhr" or "fetch") &&
                    (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                     mediaType == "text/plain"))
                {
                    CaptureJson(bytes, target.AbsolutePath, info, calendar,
                        networkData, ref capturedChars);
                }

                // Sadece güvenli response başlıkları aktarılır. Yönlendirme / cookie yok.
                var headers = new Dictionary<string, string>();

                foreach (var header in new[] { "Content-Security-Policy",
                             "X-Content-Type-Options", "Access-Control-Allow-Origin" })
                {
                    if (response.Headers.TryGetValues(header, out var values))
                        headers[header] = string.Join(", ", values);
                }

                await route.FulfillAsync(new()
                {
                    Status = (int)response.StatusCode,
                    ContentType = response.Content.Headers.ContentType?.ToString()
                                  ?? "application/octet-stream",
                    Headers = headers,
                    BodyBytes = bytes
                });
            }
            catch (Exception)
            {
                // Route callback async void olabileceği için istisna dışarı taşmamalı.
                Interlocked.Increment(ref blockedCount);
                try { await route.AbortAsync(); } catch { }
            }
        });

        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(4_000);
        await page.GotoAsync(origin.AbsoluteUri, new()
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = 15_000
        }).WaitAsync(token);

        var output = new StringBuilder();
        await Task.Delay(1200, token);

        // Lazy-load edilen takvim olursa görünür hale getir.
        if (calendar)
        {
            var calendarLocator = page.Locator(
                ".fc, .ui-datepicker, .flatpickr-calendar, .daterangepicker, [data-calendar], [id*='calendar' i], [id*='takvim' i]").First;

            if (await calendarLocator.CountAsync() > 0)
            {
                try { await calendarLocator.ScrollIntoViewIfNeededAsync(new() { Timeout = 1500 }); }
                catch (PlaywrightException) { }
            }
        }

        await Task.Delay(900, token);

        // Gerçek DOM'dan ilk görünümü al. HTML 3 MiB ile sınırlı.
        var html = await page.EvaluateAsync<string>(
            "() => document.documentElement.outerHTML.slice(0, 3000000)").WaitAsync(token);

        output.AppendLine(VillaGuvenliWebService.ExtractRenderedHtml(html, origin, info, calendar));

        if (calendar)
        {
            var maxMonths = Math.Clamp(
                _configuration.GetValue("VillaOtomasyon:Browser:CalendarMonths", 6), 1, 12);

            for (var month = 0; month < maxMonths; month++)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(43) || token.IsCancellationRequested)
                    break;

                var snapshot = await page.EvaluateAsync<string>(CalendarSnapshot).WaitAsync(token);

                if (!string.IsNullOrWhiteSpace(snapshot) && output.Length < 90_000)
                    output.AppendLine("Rendered calendar DOM:\n" + snapshot);

                // Yalnızca tanınan takvim ileri ay kontrollerine tıkla.
                // Rezervasyon / form gönderimi veya genel "next" tuşu kullanılmaz.
                if (month == maxMonths - 1)
                    break;

                var next = page.Locator(
                    ".fc .fc-next-button:visible, .ui-datepicker .ui-datepicker-next:visible, .flatpickr-calendar .flatpickr-next-month:visible, .daterangepicker th.next.available:visible").First;

                if (await next.CountAsync() == 0 || !await next.IsEnabledAsync())
                    break;

                try
                {
                    await next.ClickAsync(new() { Timeout = 2000 });
                    await Task.Delay(700, token);
                }
                catch (PlaywrightException)
                {
                    break;
                }
            }
        }

        // Ağdan elde edilen veri önce gelsin; DOM uzun olsa da kaybolmasın.
        var network = string.Join("\n", networkData.Distinct());
        var text = network + "\n" + output.ToString();
        var warnings = new List<string>
        {
            "Playwright ile dinamik DOM ve izinli GET veri istekleri incelendi; takvimin tüm ayları/doğruluğu garanti edilmez."
        };

        if (blockedCount > 0)
            warnings.Add("Bazı tarayıcı kaynakları yöntem, host veya güvenlik sınırları nedeniyle okunmadı.");

        return (text[..Math.Min(text.Length, 85_000)], warnings);
    }

    private static bool TryValidateResource(
        string url, Uri origin, string[] hosts, out Uri? target)
    {
        target = null;

        if (url.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
            return false;

        if (!uri.IdnHost.Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase) &&
            !hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            return false;

        target = uri;
        return true;
    }

    private static void CaptureJson(
        byte[] bytes, string path, bool info, bool calendar,
        ConcurrentQueue<string> output, ref int totalChars)
    {
        if (bytes.Length > 64 * 1024)
            return;

        try
        {
            using var json = JsonDocument.Parse(bytes);
            var data = JsonSerializer.Serialize(json.RootElement);

            // Array olarak gelen explicit dolu tarih endpoint'leri de desteklenir.
            // URL query veya kimlik bilgisi AI'a iletilmez.
            var value = "Public GET " + path + ": " + data;

            if (!VillaGuvenliWebService.RelevantBrowserData(value, info, calendar))
                return;

            if (Interlocked.Add(ref totalChars, value.Length) <= 30_000)
                output.Enqueue(value);
        }
        catch (JsonException) { }
        catch (RegexMatchTimeoutException) { }
    }

    // Tarih, sınıf ve erişilebilirlik etiketleri birlikte okunur.
    // 'disabled' tek başına doluluk sayılmaz; bunu analiz prompt'u da zorunlu tutar.
    private const string CalendarSnapshot = """
        () => {
            const roots = Array.from(document.querySelectorAll(
                '.fc,.ui-datepicker,.flatpickr-calendar,.daterangepicker,[data-calendar],[id*="calendar" i],[id*="takvim" i]'
            )).filter(x => x.getClientRects().length).slice(0, 8);
            return roots.map(root => {
                const heading = root.querySelector(
                    '.fc-toolbar-title,.ui-datepicker-title,[class*="month" i]'
                );
                const rows = Array.from(root.querySelectorAll(
                    '[data-date],[data-day],[datetime],[aria-label],[title],td'
                )).slice(0, 150).map(x => {
                    const keys = ['data-date','data-day','data-month','data-year',
                        'datetime','aria-label','title','class'];
                    return keys.map(k => k + '=' + (x.getAttribute(k) || ''))
                        .join(' | ') + ' | text=' + (x.textContent || '').trim().slice(0, 80);
                });
                return 'month=' + (heading?.textContent || '').trim() +
                    '\nlegend/text=' + (root.innerText || '').slice(0, 1200) +
                    '\n' + rows.join('\n');
            }).join('\n').slice(0, 16000);
        }
        """;
}
