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
        var diagnostics = new ConcurrentDictionary<string, int>();
        var pins = new ConcurrentDictionary<string, byte>();
        var occupied = new HashSet<string>();
        var calendarSignals = new HashSet<string>();
        var debug = _configuration.GetValue<bool>("VillaOtomasyon:Browser:Debug");

        void Record(IRequest request, string reason)
        {
            if (!debug || !Uri.TryCreate(request.Url, UriKind.Absolute, out var uri))
                return;

            // Sorgu, cookie, token, gövde ve müşteri bilgisi yok.
            // Host + yöntem + kaynak türü + sonuç, hangi isteğin engellendiğini gösterir.
            var key = $"{request.Method} {uri.IdnHost} {request.ResourceType}: {reason}";
            if (diagnostics.Count < 100 || diagnostics.ContainsKey(key))
                diagnostics.AddOrUpdate(key, 1, (_, count) => count + 1);
        }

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

                // Harita isteği engellense de URL'deki açık pin okunabilir.
                // Bu istek hiçbir şekilde Yandex'e iletilmez.
                if (info)
                {
                    var marker = VillaKaynakVeri.MapEvidence(request.Url, origin);
                    if (marker != null)
                        pins.TryAdd(marker, 0);
                }

                var reason = token.IsCancellationRequested ? "timeout" :
                    Interlocked.Increment(ref requestCount) > 120 ? "istek limiti" :
                    Interlocked.Read(ref totalBytes) >= 16 * 1024 * 1024 ? "byte limiti" :
                    request.Method != "GET" ? "GET dışı yöntem engellendi" :
                    request.ResourceType is not ("document" or "script" or "stylesheet" or "xhr" or "fetch")
                        ? "kaynak türü engellendi" : null;

                if (reason != null)
                {
                    Record(request, reason);
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                if (!TryValidateResource(request.Url, origin, resourceHosts, out var target))
                {
                    Record(request, "host veya URL güvenlik kontrolü");
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                // Farklı hosta sadece açıkça izin verilmiş script/style gönder.
                var sameHost = target!.IdnHost.Equals(origin.IdnHost,
                    StringComparison.OrdinalIgnoreCase);

                if (!sameHost && request.ResourceType is not ("script" or "stylesheet"))
                {
                    Record(request, "harici belge veya veri engellendi");
                    Interlocked.Increment(ref blockedCount);
                    await route.AbortAsync();
                    return;
                }

                // Başka ilanlara veya sayfalara gezinmeyi engelle.
                if (request.ResourceType == "document" &&
                    target.AbsoluteUri != origin.AbsoluteUri)
                {
                    Record(request, "başka sayfaya navigasyon engellendi");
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
                    Record(request, "HTTP " + (int)response.StatusCode);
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
                Record(request, "HTTP " + (int)response.StatusCode);

                if (sameHost && (request.ResourceType is "xhr" or "fetch"))
                {
                    // Bazı takvim uçları JSON'u text/html olarak döndürüyor.
                    var captured = CaptureJson(bytes, target, origin, info, calendar,
                        networkData, ref capturedChars);
                    Record(request, captured ? "ilgili JSON yakalandı" : "ilgili JSON yok");

                    // JSON olmayan, gerçek HTML takvim parçası.
                    if (!captured && calendar && mediaType == "text/html" &&
                        bytes.Length <= 128 * 1024)
                    {
                        var fragment = Encoding.UTF8.GetString(bytes);
                        var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(fragment);
                        var facts = string.Join("\n", VillaKaynakVeri.CalendarCells(document));
                        if (facts.Length > 0 &&
                            Interlocked.Add(ref capturedChars, facts.Length) <= 30_000)
                        {
                            networkData.Enqueue(facts);
                            Record(request, "takvim HTML geceleri yakalandı");
                        }
                    }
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
                Record(route.Request, "okuma/istek hatası");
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

        if (info)
        {
            var mapLocator = page.Locator(
                "a[href*='yandex' i], iframe[src*='yandex' i], [id*='map' i], [class*='map-widget' i]").First;
            if (await mapLocator.CountAsync() > 0)
            {
                try { await mapLocator.ScrollIntoViewIfNeededAsync(new() { Timeout = 1500 }); }
                catch (PlaywrightException) { }
            }
        }

        // Lazy-load edilen takvim olursa görünür hale getir.
        if (calendar)
        {
            var calendarLocator = page.Locator(
                ".fc, .ui-datepicker, .flatpickr-calendar, .daterangepicker, [data-calendar], [id*='calendar' i], [id*='takvim' i], [class*='calendar' i], [class*='takvim' i], [id*='availability' i], [class*='availability' i]").First;

            if (await calendarLocator.CountAsync() > 0)
            {
                try { await calendarLocator.ScrollIntoViewIfNeededAsync(new() { Timeout = 1500 }); }
                catch (PlaywrightException) { }
            }
        }

        await Task.Delay(900, token);

        if (info)
        {
            // Yandex JS API'nin dinamik "haritada aç" düğmesi; genel link,
            // form veya rezervasyon butonuna tıklanmaz. Dış istek route'da engellenir.
            var mapOpen = page.Locator(
                "[class*='gotoymaps' i] a:visible, a[href*='yandex.com.tr/maps' i]:visible, " +
                "a[href*='yandex.ru/maps' i]:visible, a[href*='yandex.com/maps' i]:visible").First;

            if (await mapOpen.CountAsync() > 0)
            {
                var href = await mapOpen.GetAttributeAsync("href");
                var marker = VillaKaynakVeri.MapEvidence(href, origin);
                if (marker != null)
                    pins.TryAdd(marker, 0);
                else if (await mapOpen.GetAttributeAsync("target") == "_blank" &&
                    (string.IsNullOrWhiteSpace(href) || href.StartsWith("https://yandex.", StringComparison.OrdinalIgnoreCase)))
                {
                    // Sayfanın dışına çıkmadan popup hedefi route callback'te gözlemlenir.
                    try
                    {
                        await mapOpen.ClickAsync(new() { Timeout = 1500, NoWaitAfter = true });
                        await Task.Delay(400, token);
                    }
                    catch (PlaywrightException) { }
                }
            }
        }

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

                // Her ayın gerçek DOM'u yeniden ayrıştırılır. Yalnızca açık dolu
                // tarihleri aylar değiştikçe topla; son aya ait HTML ile yetinme.
                var monthHtml = await page.EvaluateAsync<string>(
                    "() => document.documentElement.outerHTML.slice(0, 3000000)").WaitAsync(token);
                var monthDoc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(monthHtml);
                foreach (var night in VillaKaynakVeri.CalendarCells(monthDoc))
                    occupied.Add(night);

                if (debug)
                {
                    // Yalnızca CSS sınıf adları, tarih hücresi türleri ve sayım.
                    var signal = await page.EvaluateAsync<string>(CalendarDiagnostics)
                        .WaitAsync(token);
                    if (!string.IsNullOrWhiteSpace(signal))
                        calendarSignals.Add(signal);
                }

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
        var factsText = string.Join("\n", pins.Keys.Concat(occupied).Distinct());
        var text = factsText + "\n" + network + "\n" + output.ToString();
        var warnings = new List<string>
        {
            "Playwright ile dinamik DOM ve izinli GET veri istekleri incelendi; takvimin tüm ayları/doğruluğu garanti edilmez."
        };

        if (blockedCount > 0)
            warnings.Add("Bazı tarayıcı kaynakları yöntem, host veya güvenlik sınırları nedeniyle okunmadı.");

        if (debug)
        {
            warnings.Add($"DEBUG: tarayıcı pin={pins.Count}, DOM dolu gece={occupied.Count}, JSON/parça={networkData.Count}, istek={requestCount}.");
            foreach (var signal in calendarSignals.Take(4))
                warnings.Add("DEBUG takvim: " + signal);
            foreach (var item in diagnostics.OrderByDescending(x => x.Value).Take(30))
                warnings.Add($"DEBUG: {item.Key} ({item.Value})");
        }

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

    private static bool CaptureJson(
        byte[] bytes, Uri target, Uri origin, bool info, bool calendar,
        ConcurrentQueue<string> output, ref int totalChars)
    {
        if (bytes.Length > 64 * 1024)
            return false;

        try
        {
            using var json = JsonDocument.Parse(bytes);
            var data = JsonSerializer.Serialize(json.RootElement);

            // JSON içeriği mevcut hassas veri filtresinden geçmeli.
            var value = "Public GET data: " + data;

            if (!VillaGuvenliWebService.RelevantBrowserData(value, info, calendar))
                return false;

            // URL'si açıkça aynı villa slug'ını taşıyan istekte yalnızca
            // isimli, ISO tarihli açık dolu gece dizileri otomatik alınır.
            // Genel/başka villa isteklerinin ham verisi yalnızca tanı amaçlıdır.
            if (calendar)
            {
                var slug = origin.Segments.LastOrDefault()?.Trim('/');
                var scoped = !string.IsNullOrEmpty(slug) &&
                    (target.Segments.Any(x => x.Trim('/').Equals(slug, StringComparison.OrdinalIgnoreCase)) ||
                     Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(target.Query)
                        .Values.Any(x => x.Any(v => string.Equals(v, slug, StringComparison.OrdinalIgnoreCase))));
                if (scoped)
                    value = string.Join("\n", VillaKaynakVeri.CalendarArrays(data).Distinct()) +
                        "\n" + value;
            }

            if (Interlocked.Add(ref totalChars, value.Length) <= 30_000)
            {
                output.Enqueue(value);
                return true;
            }
        }
        catch (JsonException) { }
        catch (RegexMatchTimeoutException) { }

        return false;
    }

    // Tarih, sınıf ve erişilebilirlik etiketleri birlikte okunur.
    // 'disabled' tek başına doluluk sayılmaz; bunu analiz prompt'u da zorunlu tutar.
    private const string CalendarDiagnostics = """
        () => {
            const roots = Array.from(document.querySelectorAll(
              '.fc,.ui-datepicker,.flatpickr-calendar,.daterangepicker,[data-calendar],[id*="calendar" i],[class*="calendar" i],[id*="takvim" i],[class*="takvim" i],[class*="availability" i]'
            )).filter(x => x.getClientRects().length).slice(0, 20);
            const cells = new Set(roots.flatMap(x => Array.from(x.querySelectorAll(
                'td,[data-date],[data-day],[datetime],[aria-label]')).slice(0, 250)));
            const classes = new Map();
            let dated = 0;
            for (const el of cells) {
                if (el.hasAttribute('data-date') || el.hasAttribute('datetime') ||
                    el.hasAttribute('data-day')) dated++;
                for (const cls of el.classList) {
                    if (/^[a-zA-Z][a-zA-Z0-9_-]{1,44}$/.test(cls))
                        classes.set(cls, (classes.get(cls)||0)+1);
                }
            }
            return 'roots=' + roots.length + ', cells=' + cells.size + ', dates=' + dated +
                ', classes=' + Array.from(classes).sort((a,b)=>b[1]-a[1])
                  .slice(0,24).map(([c,n])=>c+':'+n).join(',');
        }
        """;

    private const string CalendarSnapshot = """
        () => {
            const roots = Array.from(document.querySelectorAll(
                '.fc,.ui-datepicker,.flatpickr-calendar,.daterangepicker,[data-calendar],[id*="calendar" i],[id*="takvim" i],[class*="calendar" i],[class*="takvim" i],[id*="availability" i],[class*="availability" i]'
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
