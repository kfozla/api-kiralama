using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Microsoft.Extensions.Logging;

namespace api_kiralama.Services.VillaOtomasyon;

// Her analizde geniş kapsamlı, herkese açık web kaynaklarını toplar.
// Tüm HTTP trafiği mevcut DNS/IP kontrolü olan VillaWeb istemcisinden geçer.
public class VillaBrowserService
{
    private static readonly SemaphoreSlim Slots = new(1, 1);
    private readonly IConfiguration _configuration;
    private readonly VillaGuvenliWebService _web;
    private readonly HttpClient _http;

    private readonly ILogger<VillaBrowserService>? _logger;

    private void LogBrowserFailure(string step, Exception error)
    {
        // Hata mesajları URL ve sorgu parametresi içerebilir.
        _logger?.LogWarning(
            "Villa V11 | Tarayıcı | {Step} | {Type} | {Stack}",
            step, error.GetType().Name, error.StackTrace);
    }

    public VillaBrowserService(
        IConfiguration configuration,
        VillaGuvenliWebService web,
        IHttpClientFactory factory,
        ILogger<VillaBrowserService>? logger = null)
    {
        _configuration = configuration;
        _web = web;
        _logger = logger;
        _http = factory.CreateClient("VillaWeb");
    }

    public bool Enabled =>
        _configuration.GetValue<bool>("VillaOtomasyon:Browser:Enabled");

    public async Task<(string Text, string PriceText, string CalendarText, string NetworkText, string CalendarNetworkText, List<string> Warnings)> ReadAsync(
        string url, bool info, bool calendar, CancellationToken ct, bool prices = true)
    {
        var warnings = new List<string>();

        if (!Enabled)
            return ("", "", "", "", "", new() { "Playwright dinamik analiz kapalı." });

        if (!await Slots.WaitAsync(0, ct))
            return ("", "", "", "", "", new() { "Playwright meşgul; statik analiz korundu." });

        try
        {
            return await ReadCoreAsync(url, info, calendar, ct, prices);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
               (ex is PlaywrightException or System.TimeoutException or OperationCanceledException or
                HttpRequestException or InvalidOperationException or IOException))
        {
            LogBrowserFailure("tarayıcı oturumu", ex);
            warnings.Add("V11: Dinamik analiz tamamlanamadı. Statik kaynakla devam edildi.");
            return ("", "", "", "", "", warnings);
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<(string Text, string PriceText, string CalendarText, string NetworkText, string CalendarNetworkText, List<string> Warnings)> ReadCoreAsync(
        string url, bool info, bool calendar, CancellationToken ct, bool prices)
    {
        var origin = _web.ValidateUrl(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var seconds = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:TimeoutSeconds", 90), 20, 180);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token = timeout.Token;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var maxBytes = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:MaxTotalMiB", 96), 16, 256) * 1024L * 1024L;
        var maxResource = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:MaxResourceMiB", 12), 2, 32) * 1024 * 1024;
        var sourceChars = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:BrowserChars", 360_000), 60_000, 1_200_000);
        var data = new ConcurrentQueue<(string Kind, string Label, string Text)>();
        var diagnostics = new ConcurrentDictionary<string, int>();
        var pins = new ConcurrentDictionary<string, byte>();
        var priceSnapshots = new List<string>();
        var datedCalendar = new List<string>();
        var seen = new ConcurrentDictionary<string, byte>();
        long totalBytes = 0;
        long capturedBytes = 0;
        int allowed = 0, skipped = 0, active = 0;
        var debug = _configuration.GetValue<bool>("VillaOtomasyon:Browser:Debug");
        var parallel = new SemaphoreSlim(8, 8);

        void Record(IRequest request, string reason)
        {
            if (!debug || !Uri.TryCreate(request.Url, UriKind.Absolute, out var uri))
                return;

            var key = $"{request.Method} {uri.IdnHost} {request.ResourceType}: {reason}";
            if (diagnostics.Count < 100 || diagnostics.ContainsKey(key))
                diagnostics.AddOrUpdate(key, 1, (_, n) => n + 1);
        }

        void Capture(string kind, string label, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return;
            // SHA ile aynı response'ları tek kez tut; içerik anahtar kelime filtresi yok.
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
            if (!seen.TryAdd(kind + hash, 0))
                return;
            var cleaned = VillaGuvenliWebService.Redact(raw);
            var clipped = VillaGuvenliWebService.Clip(cleaned, Math.Min(sourceChars, 600_000));
            if (Interlocked.Add(ref capturedBytes, clipped.Length) <= 16_000_000)
                data.Enqueue((kind, label, clipped));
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
            Interlocked.Increment(ref active);
            var locked = false;
            try
            {
                var request = route.Request;
                if (info)
                {
                    var marker = VillaKaynakVeri.MapEvidence(request.Url, origin);
                    if (marker != null)
                        pins.TryAdd(marker, 0);
                }

                // İstek adedi limiti YOK. Yalnızca salt-okunur, herkese açık
                // kaynaklar; süre ve gerçek byte bütçesi korunur.
                if (token.IsCancellationRequested || Interlocked.Read(ref totalBytes) >= maxBytes ||
                    request.Method != "GET" ||
                    request.ResourceType is "image" or "media" or "font")
                {
                    Interlocked.Increment(ref skipped);
                    Record(request, "binary / GET dışı / süre veya byte sınırı");
                    await route.AbortAsync();
                    return;
                }

                var target = VillaGuvenliWebService.ValidatePublicUrl(request.Url);
                await parallel.WaitAsync(token);
                locked = true;
                using var perRequest = CancellationTokenSource.CreateLinkedTokenSource(token);
                perRequest.CancelAfter(TimeSpan.FromSeconds(20));
                Interlocked.Increment(ref allowed);

                // Browser'dan yalnızca normal Accept/Origin aktarılır.
                // Cookie, authorization, özel header, POST gövdesi aktarılmaz.
                request.Headers.TryGetValue("accept", out var accept);
                request.Headers.TryGetValue("origin", out var corsOrigin);
                if (corsOrigin != origin.GetLeftPart(UriPartial.Authority))
                    corsOrigin = null;

                var fetched = await VillaGuvenliWebService.GetPublicAsync(
                    _http, target, perRequest.Token, origin, corsOrigin, accept);
                using var response = fetched.Response;
                var bytes = await VillaGuvenliWebService.ReadLimitedAsync(response.Content, maxResource, perRequest.Token);
                if (Interlocked.Add(ref totalBytes, bytes.Length) > maxBytes)
                {
                    await route.AbortAsync();
                    return;
                }

                var media = response.Content.Headers.ContentType?.MediaType ?? "";
                var kind = request.ResourceType is "xhr" or "fetch" ? "NETWORK" :
                    request.ResourceType == "script" ? "SCRIPT" :
                    request.ResourceType == "document" ? "DOCUMENT" :
                    request.ResourceType == "stylesheet" ? "STYLE" : "OTHER";
                if (response.IsSuccessStatusCode &&
                    !media.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !media.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
                    !media.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                    (kind is "NETWORK" or "SCRIPT" or "DOCUMENT" or "STYLE" ||
                    media.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                    media.StartsWith("text/", StringComparison.OrdinalIgnoreCase)))
                {
                    // Anahtar kelime, aynı host, özel JSON şeması zorunluluğu yok.
                    var raw = Encoding.UTF8.GetString(bytes);
                    var otherHtml = kind == "NETWORK" &&
                        media.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(fetched.Url.AbsolutePath.TrimEnd('/'),
                            origin.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
                    // Next/SPA link prefetch can include entire unrelated listings / login pages.
                    // Responses still reach the browser; they do not pollute the analysis.
                    if (!otherHtml && !(kind == "NETWORK" &&
                        Regex.IsMatch(fetched.Url.AbsolutePath, @"/(?:api/)?(?:auth|login|account)(?:/|$)", RegexOptions.IgnoreCase)))
                        Capture(kind, VillaGuvenliWebService.DescribeUrl(fetched.Url) + " " + media, raw);
                }
                Record(request, $"HTTP {(int)response.StatusCode}");

                var headers = new Dictionary<string, string>();
                foreach (var name in new[] { "Content-Security-Policy", "X-Content-Type-Options",
                    "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials",
                    "Access-Control-Expose-Headers", "Cross-Origin-Resource-Policy" })
                {
                    if (response.Headers.TryGetValues(name, out var values))
                        headers[name] = string.Join(", ", values);
                }

                await route.FulfillAsync(new()
                {
                    Status = (int)response.StatusCode,
                    ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream",
                    Headers = headers,
                    BodyBytes = bytes
                });
            }
            catch (Exception)
            {
                Interlocked.Increment(ref skipped);
                Record(route.Request, "URL / bağlantı / boyut / okuma hatası");
                try { await route.AbortAsync(); } catch { }
            }
            finally
            {
                if (locked)
                    parallel.Release();
                Interlocked.Decrement(ref active);
            }
        });

        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(4500);
        var warnings = new List<string>();

        async Task CapturePriceRows()
        {
            if (!prices) return;
            var rows = await page.EvaluateAsync<string>(PriceRowsSnapshot).WaitAsync(token);
            if (!string.IsNullOrWhiteSpace(rows))
                priceSnapshots.Add("PRICE ROWS\n" + VillaGuvenliWebService.Redact(rows));
        }

        async Task Snapshot(string label)
        {
            try
            {
                // Fiyat dönemi metnini DOM'un görünür satır sonlarıyla ayrı tut.
                // Takvimi ilerletirken metin tablosu yeniden AI'a karışmasın.
                if (prices && (label is "initial" or "price expanded" or "final"))
                {
                    await CapturePriceRows();
                    var priceVisible = await page.EvaluateAsync<string>(
                        "() => (document.body?.innerText || '').slice(0, 1500000)").WaitAsync(token);
                    priceSnapshots.Add("VISIBLE PRICE\n" + VillaGuvenliWebService.Redact(priceVisible));
                    // innerText gizli satırları dışlar; DOM metnini de bağımsız tut.
                    // Script/stylesheet kodunu fiyat tablosu zannetmemek için bunları ayır.
                    var priceDom = await page.EvaluateAsync<string>(PriceDomSnapshot).WaitAsync(token);
                    if (!string.IsNullOrWhiteSpace(priceDom))
                        priceSnapshots.Add("DOM PRICE\n" + VillaGuvenliWebService.Redact(priceDom));
                }

                if (calendar)
                {
                    var compact = await page.EvaluateAsync<string>(DatedCalendarSnapshot).WaitAsync(token);
                    if (!string.IsNullOrWhiteSpace(compact) && !datedCalendar.Contains(compact))
                        datedCalendar.Add(VillaGuvenliWebService.Redact(compact));
                }

                var html = await page.EvaluateAsync<string>(
                    "() => document.documentElement.outerHTML.slice(0, 8000000)").WaitAsync(token);
                var visible = VillaGuvenliWebService.DescribeHtml(html, origin, 65_000);
                Capture("DOM", label + " visible", visible);
                Capture("DOM", label + " full HTML", html);

                var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
                foreach (var script in document.QuerySelectorAll("script:not([src])"))
                {
                    Capture("INLINE", label + " inline script", script.TextContent);
                    if (info)
                        try
                        {
                            foreach (var pin in VillaKaynakVeri.ScriptMapEvidence(script.TextContent))
                                pins.TryAdd(pin, 0);
                        }
                        catch (RegexMatchTimeoutException) { }
                }

                // Takvim hücrelerinin tüm semantik sınıf/attribute'ları,
                // metinlerinden bağımsız olarak modele verilir.
                if (calendar)
                {
                    var snapshot = await page.EvaluateAsync<string>(CalendarSnapshot).WaitAsync(token);
                    Capture("CALENDAR", label, snapshot);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is PlaywrightException or System.TimeoutException)
            {
                LogBrowserFailure("görüntü / " + label, ex);
                warnings.Add("V11: Bazı sayfa görüntüleri alınamadı. Önceki veriler korundu.");
            }
        }

        var stage = "sayfa açılışı";
        try
        {
            await page.GotoAsync(origin.AbsoluteUri, new()
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = Math.Min(seconds * 1000, 25_000)
            }).WaitAsync(token);

            stage = "ilk yükleme";
            // NetworkIdle'a sonsuza kadar bağlı kalma. İlan, API ve lazy load için bekle.
            await Task.Delay(2000, token);
            for (var i = 0; i < 5; i++)
            {
                await page.EvaluateAsync<int>("() => { window.scrollBy(0, Math.max(600, innerHeight * .85)); return 0; }").WaitAsync(token);
                await Task.Delay(500, token);
            }

            // Sayfayı en sona kadar kaydır; lazy-load harita ve takvim tetiklensin.
            await page.EvaluateAsync<int>("() => { window.scrollTo(0, document.body.scrollHeight); return 0; }").WaitAsync(token);
            await Task.Delay(1200, token);
            await Snapshot("initial");

            stage = "fiyat kartları";
            // Sadece fiyat bölümüne ait, etiketinden anlaşılan genişletme
            // düğmesi. Rezervasyon formu, bağlantı veya genel submit tıklanmaz.
            for (var i = 0; prices && i < 3 && watch.Elapsed.TotalSeconds < seconds - 20; i++)
            {
                var expanded = await page.EvaluateAsync<bool>(ExpandPriceSection).WaitAsync(token);
                if (!expanded) break;
                await Task.Delay(650, token);
                await Snapshot("price expanded");
            }

            // Fiyat slider/paginasyonu: sadece açık dönem kartlarının bulunduğu
            // kapsayıcıda ileri düğmesi veya yatay kaydırma. Her adımdan sonra
            // kart metinleri ayrı toplanır; eski ve yeni aylar karışmaz.
            if (prices)
            {
                var moves = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:PriceMoves", 12), 0, 24);
                var visited = new HashSet<string>();
                for (var i = 0; i < moves && watch.Elapsed.TotalSeconds < seconds - 20; i++)
                {
                    var before = await page.EvaluateAsync<string>(PriceRowsSnapshot).WaitAsync(token);
                    var moved = await page.EvaluateAsync<bool>(AdvancePriceSection).WaitAsync(token);
                    if (!moved) break;
                    await Task.Delay(450, token);
                    var after = await page.EvaluateAsync<string>(PriceRowsSnapshot).WaitAsync(token);
                    if (!string.IsNullOrWhiteSpace(after))
                        priceSnapshots.Add("PRICE ROWS\n" + VillaGuvenliWebService.Redact(after));
                    // Gizli slaytlar DOM'da zaten varsa metin değişmeyebilir.
                    // Aynı durum tekrar tekrar görülürse sonsuz carousel dolaşma.
                    if (before == after && !visited.Add(after)) break;
                    if (visited.Contains(after) && before != after) break;
                    visited.Add(after);
                }
            }

            if (calendar)
            {
                stage = "takvim açılışı";
                // Lazy / collapsed calendars: only safe expand controls, never booking or submit.
                for (var attempt = 0; attempt < 2 && watch.Elapsed.TotalSeconds < seconds - 12; attempt++)
                {
                    if (!await page.EvaluateAsync<bool>(ExpandCalendarSection).WaitAsync(token)) break;
                    await Task.Delay(700, token);
                    await Snapshot("calendar expanded");
                }

                var months = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:CalendarMonths", 12), 1, 24);
                var selector = ".fc .fc-next-button:visible, .ui-datepicker .ui-datepicker-next:visible, " +
                    ".flatpickr-calendar .flatpickr-next-month:visible, .daterangepicker th.next.available:visible, " +
                    ".rdrNextButton:visible:not([type=submit]), [class*='calendar' i] button[aria-label='Next month']:visible, " +
                    "[class*='calendar' i] button[aria-label='Sonraki ay']:visible, " +
                    ".dp__arrow_right:visible, .rdp-button_next:visible, .rdp-nav_button_next:visible, " +
                    "[data-calendar] button[aria-label*='next month' i]:visible, " +
                    "[class*='takvim' i] button[aria-label*='sonraki' i]:visible, " +
                    "[class*='calendar' i] button[title*='next month' i]:visible, " +
                    "[class*='calendar' i] button[title*='sonraki ay' i]:visible";

                for (var month = 1; month < months && watch.Elapsed.TotalSeconds < seconds - 6; month++)
                {
                    stage = $"takvim ilerletme / adım {month}";
                    var next = page.Locator(selector).First;
                    try
                    {
                        // React DateRange takviminde yalnız ilgili ay düğmesini
                        // bir kez tetikle. Ay başlığı değişmeden yeniden tıklama.
                        var moved = await page.EvaluateAsync<string>(AdvanceDateRangeMonth).WaitAsync(token);
                        if (moved == "stop") break;
                        if (moved == "unchanged")
                        {
                            await Snapshot("calendar unchanged " + month);
                            warnings.Add($"V11: Takvimde {month}. adımda ay değişmedi. Okunan günler korundu.");
                            break;
                        }
                        if (moved == "skip" && await next.CountAsync().WaitAsync(token) > 0 &&
                            await next.IsEnabledAsync(new() { Timeout = 5000 }).WaitAsync(token))
                        {
                            if (await next.EvaluateAsync<bool>(
                                "b => !!b.form && b.type !== 'button'").WaitAsync(token)) break;
                            // Tıklama gerçekleşmiş olabilir. Aynı ayı tekrar ilerletme.
                            await next.ClickAsync(new() { Timeout = 5000 }).WaitAsync(token);
                        }
                        else if (moved == "skip" &&
                            !await page.EvaluateAsync<bool>(AdvanceCalendarSection).WaitAsync(token))
                            break;
                        await Task.Delay(750, token);
                        await Snapshot("calendar month " + month);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested &&
                        ex is System.TimeoutException or PlaywrightException)
                    {
                        LogBrowserFailure(stage, ex);
                        var reason = ex is System.TimeoutException
                            ? "bekleme süresi doldu"
                            : "ay değiştirilemedi";
                        warnings.Add($"V11: Takvimde {month}. adımda {reason}. " +
                            "Okunan aylar korundu. Sonraki aylar eksik olabilir.");
                        break;
                    }
                }
            }

            stage = "son görüntü";
            for (var i = 0; i < 8 && Volatile.Read(ref active) > 0; i++)
                await Task.Delay(250, token);
            await Snapshot("final");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is System.TimeoutException or OperationCanceledException or PlaywrightException)
        {
            LogBrowserFailure(stage, ex);
            warnings.Add($"V11: Tarayıcı {stage} aşamasında durdu. Toplanan verilerle devam edildi.");
        }

        ct.ThrowIfCancellationRequested();

        // Ayrı kategorilere pay ayır: bir büyük JS dosyası JSON verilerini silmesin.
        var records = data.ToArray();
        var result = new StringBuilder();
        foreach (var pin in pins.Keys.Take(50))
            result.AppendLine(pin);
        var remaining = Math.Max(0, sourceChars - result.Length);
        var used = new Dictionary<int, int>();
        foreach (var group in new[] { ("NETWORK", 40), ("CALENDAR", 12), ("DOM", 14),
            ("DOCUMENT", 7), ("INLINE", 13), ("SCRIPT", 12), ("STYLE", 1), ("OTHER", 1) })
        {
            var indices = Enumerable.Range(0, records.Length).Where(i => records[i].Kind == group.Item1).ToArray();
            AddGroup(result, records, indices, remaining * group.Item2 / 100, used);
        }

        // Boş kategorilerin bütçesi diğer kaynaklara geçer; aynı response yeniden eklenmez.
        var unused = Math.Max(0, sourceChars - result.Length);
        AddGroup(result, records, Enumerable.Range(0, records.Length).Where(i => !used.ContainsKey(i)).ToArray(),
            unused, used);

        // Eğer bir kategori az veri ürettiyse, kalan token alanını daha önce
        // kırpılmış kaynakların orta bölümlerine ayır. Veriyi tekrar etme.
        foreach (var index in used.Keys.OrderBy(i => records[i].Kind == "NETWORK" ? 0 :
                     records[i].Kind == "INLINE" ? 1 : 2).ToArray())
        {
            var left = sourceChars - result.Length;
            var item = records[index];
            var shown = used[index];
            if (left < 200 || shown >= item.Text.Length)
                continue;
            var start = Math.Max(0, (shown - 40) / 2);
            var middleLength = item.Text.Length - 2 * start;
            var label = "\n--- EXTRA MIDDLE " + item.Kind + " " +
                VillaGuvenliWebService.Clip(item.Label, 250) + " ---\n";
            if (left <= label.Length + 100)
                continue;
            result.Append(label);
            result.AppendLine(VillaGuvenliWebService.Clip(
                item.Text.Substring(start, middleLength), left - label.Length - 1));
        }

        if (records.Length > used.Count || records.Sum(x => (long)x.Text.Length) > result.Length)
            warnings.Add("Bazı büyük ağ kaynakları model bağlam bütçesine göre kısaltıldı.");
        if (Interlocked.Read(ref totalBytes) >= maxBytes)
            warnings.Add("Tarayıcı toplam byte bütçesi doldu; kısmi kaynaklar kullanıldı.");
        warnings.Add($"V11: {allowed} HTTP GET denemesi, {records.Length} benzersiz metin kaynağı toplandı. Veri çıkarımı önizlemedir.");
        if (debug)
        {
            warnings.Add($"DEBUG: ağ={records.Count(x => x.Kind == "NETWORK")}, script={records.Count(x => x.Kind == "SCRIPT")}, DOM={records.Count(x => x.Kind == "DOM")}, takvim={records.Count(x => x.Kind == "CALENDAR")}, atlanan={skipped}, byte={totalBytes}.");
            foreach (var item in diagnostics.OrderByDescending(x => x.Value).Take(35))
                warnings.Add($"DEBUG: {item.Key} ({item.Value})");
        }

        // Aynı DOM'a ait initial/final ayrı tutulur, fiyat satırları ortadan
        // kırpılmasın. Dated calendar ayrı bütçesi nedeniyle genel JS ile yarışmaz.
        var focused = priceSnapshots.Where(x => x.StartsWith("PRICE ROWS\n", StringComparison.Ordinal))
            .SelectMany(x => x["PRICE ROWS\n".Length..].Split("\n--- PRICE ROW ---\n", StringSplitOptions.RemoveEmptyEntries))
            .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        var priceParts = new List<string>();
        if (focused.Count > 0)
            priceParts.Add("PRICE ROWS\n" + string.Join("\n--- PRICE ROW ---\n", focused));
        priceParts.AddRange(priceSnapshots.Where(x => !x.StartsWith("PRICE ROWS\n", StringComparison.Ordinal)).Distinct());
        var priceText = string.Join("\n\n--- PRICE SNAPSHOT ---\n", priceParts);
        warnings.Add($"V11: {focused.Count} benzersiz dönem kartı metni ayrıldı.");
        var calendarBudget = Math.Clamp(
            _configuration.GetValue("VillaOtomasyon:Source:CalendarChars", 600_000), 60_000, 600_000);
        var calendarText = new StringBuilder();
        // Aynı gün ve aynı kanıt ay geçişlerinde tekrarlanır. Ay görüntüsünü
        // blok halinde kesmek yerine tekrarları kaldırıp tarih sırasına koy.
        var lines = datedCalendar.SelectMany(x => x.Split('\n'))
            .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        var dateLines = lines.Where(x => Regex.IsMatch(x, @"^\d{4}-\d{2}-\d{2}\s*\|"))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var line in lines.Where(x => !Regex.IsMatch(x, @"^\d{4}-\d{2}-\d{2}\s*\|")).Take(100))
        {
            if (calendarText.Length + line.Length + 1 > calendarBudget / 5) break;
            calendarText.AppendLine(line);
        }
        var included = 0;
        foreach (var line in dateLines)
        {
            if (calendarText.Length + line.Length + 1 > calendarBudget) continue;
            calendarText.AppendLine(line);
            included++;
        }
        if (included < dateLines.Count)
            warnings.Add($"V11: tarihli takvim bağlamı doldu; {dateLines.Count - included} hücre kanıtı atlandı.");
        warnings.Add($"V11: {included}/{dateLines.Count} benzersiz takvim satırı yerel incelemeye alındı.");

        if (debug)
            foreach (var record in records.Where(x => x.Kind == "NETWORK").Take(25))
                warnings.Add($"DEBUG AĞ KAYNAĞI: {VillaGuvenliWebService.Clip(VillaGuvenliWebService.Redact(record.Label), 220)}; {record.Text.Length} karakter (yakalanan metin).");

        var network = new StringBuilder();
        var networkUsed = new Dictionary<int, int>();
        AddGroup(network, records, Enumerable.Range(0, records.Length).Where(i => records[i].Kind == "NETWORK").ToArray(),
            Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:NetworkChars", 180_000), 30_000, 600_000),
            networkUsed);

        var calendarNetwork = new StringBuilder();
        var calendarUsed = new Dictionary<int, int>();
        var jsonIndices = Enumerable.Range(0, records.Length)
            .Where(i => (records[i].Kind is "NETWORK" or "INLINE") &&
                (records[i].Label.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                    records[i].Text.TrimStart().StartsWith('{') ||
                    records[i].Text.TrimStart().StartsWith('[')) &&
                !Regex.IsMatch(records[i].Label, @"(?:/api/auth/|cookie|analytics|telemetry)", RegexOptions.IgnoreCase) &&
                Regex.IsMatch(records[i].Text,
                    @"book(?:ed|ing)|reserv(?:ed|ation)|occup(?:ied|ancy)|block(?:ed|edDates)|dolu|bloke|rezervasyon|availability|unavailable",
                    RegexOptions.IgnoreCase)).ToArray();
        AddGroup(calendarNetwork, records, jsonIndices,
            Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:NetworkChars", 180_000), 30_000, 600_000),
            calendarUsed);
        warnings.Add($"V11: {jsonIndices.Length} takvimle ilişkili JSON ağ kaynağı ayrıldı.");
        warnings.Add($"V11: {datedCalendar.Count} ayrı tarihli takvim görüntüsü, {priceSnapshots.Count} fiyat metni görüntüsü.");
        return (result.ToString(), priceText, calendarText.ToString(), network.ToString(), calendarNetwork.ToString(), warnings);
    }

    private static void AddGroup(StringBuilder output,
        (string Kind, string Label, string Text)[] records, int[] indices,
        int budget, Dictionary<int, int> used)
    {
        if (indices.Length == 0 || budget < 100)
            return;

        // Küçük kaynakları tam al; büyük olanlara adil pay ver.
        var start = output.Length;
        var pending = indices.Length;
        foreach (var index in indices.OrderBy(i => records[i].Text.Length))
        {
            var left = budget - (output.Length - start);
            if (left < 150)
                break;
            var item = records[index];
            var label = "\n--- " + item.Kind + " " + VillaGuvenliWebService.Clip(item.Label, 300) + " ---\n";
            var share = Math.Min(left, Math.Max(200, left / Math.Max(1, pending)));
            pending--;
            if (share <= label.Length + 50)
                continue;
            output.Append(label);
            output.AppendLine(VillaGuvenliWebService.Clip(item.Text, share - label.Length - 1));
            used[index] = Math.Min(item.Text.Length, share - label.Length - 1);
        }
    }

    // Sınıflar ve lejant ham kanıttır: bu JS tek başına doluluk kararı vermez.
    // Özellikle React Date Range'de gün sayısı ay/yıl ile eşleştirilir.
    private const string PriceDomSnapshot = """
        () => {
          const body = document.body;
          if (!body) return '';
          const walk = document.createTreeWalker(body, NodeFilter.SHOW_TEXT);
          const rows = [];
          let size = 0;
          while (walk.nextNode()) {
            const n = walk.currentNode;
            if (n.parentElement?.closest('script,style,noscript,template,svg,head')) continue;
            const v = (n.nodeValue || '').trim();
            if (!v) continue;
            if (size + v.length + 1 > 1500000) break;
            rows.push(v); size += v.length + 1;
          }
          return rows.join('\n');
        }
        """;

    // Genel HTML fiyat kartı keşfi: tarih aralığı + para birimi/tutar.
    // textContent içerir: CSS gizli slaytlar da okunabilir.
    private const string PriceRowsSnapshot = """
        () => {
          const month = '(?:Ocak|Oca|Şubat|Şub|Mart|Mar|Nisan|Nis|Mayıs|May|Haziran|Haz|Temmuz|Tem|Ağustos|Ağu|Eylül|Eyl|Ekim|Eki|Kasım|Kas|Aralık|Ara|January|February|March|April|May|June|July|August|September|October|November|December)';
          const d = '(?:[0-9]{1,2}\\s+' + month + '(?:\\s+20[0-9]{2})?|20[0-9]{2}-[0-9]{1,2}-[0-9]{1,2}|[0-9]{1,2}[./][0-9]{1,2}[./]20[0-9]{2})';
          const rx = new RegExp(d + '\\s*(?:[-–—~]|to|ile)\\s*' + d, 'giu');
          const money = /₺\s*[0-9]|[0-9][0-9.,]*\s*(?:TRY|TL|EUR|USD|GBP)\b|[€$£]\s*[0-9]/i;
          const cache = new WeakMap();
          const read = el => {
            if(cache.has(el)) return cache.get(el);
            const w = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
            const parts = [];
            while (w.nextNode()) {
              const n = w.currentNode;
              if (n.parentElement?.closest('script,style,noscript,template,svg,del,s,strike')) continue;
              const t=(n.nodeValue||'').trim();
              if(t) parts.push(t);
            }
            const value=parts.join(' ').replace(/\s+/g,' ').trim();
            cache.set(el,value);
            return value;
          };
          const candidates = new Set();
          const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
          let inspected=0;
          while(w.nextNode() && inspected++<25000) {
            const n=w.currentNode, t=n.nodeValue||'';
            if(!/[0-9]|₺|TRY|TL|gecelik|haftalık|nightly|weekly/i.test(t)) continue;
            let el=n.parentElement;
            if(!el || el.closest('script,style,noscript,template,svg,form,del,s,strike')) continue;
            for(let i=0;el && i<7;i++,el=el.parentElement) {
              if(el===document.body || el===document.documentElement) break;
              if((el.textContent||'').length>5000) break;
              const text=read(el);
              const ranges=[...text.matchAll(rx)];
              if(ranges.length===1 && money.test(text) &&
                 /20[0-9]{2}/.test(ranges[0][0])) {
                candidates.add(el);
                if (/haftalık|weekly/i.test(text) && /gecelik|nightly/i.test(text)) break;
              }
              if(ranges.length>1) break;
            }
          }
          // Aynı kart farklı text node'larından keşfedilmişse en küçük
          // kapsayıcıyı seç; haftalık/gecelik ikisini taşıyan üst kartı tercih et.
          const selected=[...candidates].filter(el=>![...candidates].some(other=>
            other!==el && other.contains(el) &&
            /haftalık|weekly/i.test(read(other)) && /gecelik|nightly/i.test(read(other)) &&
            !(/haftalık|weekly/i.test(read(el)) && /gecelik|nightly/i.test(read(el)))));
          // Gecelik ve kısa kalış tutarı aynı satırdaysa sütun başlığına
          // göre ayır. Mobil kartlarda tarihten sonraki etiketi kullan.
          const nightlyRow = el => {
            const original = read(el);
            const range = [...original.matchAll(rx)][0]?.[0];
            if (!range || /haftalık|weekly|çıkış|hariç|checkout|exclusive/i.test(original))
              return original;

            const tr = el.closest('tr');
            const table = tr?.closest('table');
            const header = table?.tHead?.rows?.[0] || table?.rows?.[0];
            if (tr && header && header !== tr && tr.cells.length === header.cells.length) {
              const index = [...header.cells].findIndex(cell =>
                /^(gecelik( fiyat[ıi]?)?|nightly( price)?)$/i.test(read(cell)));
              if (index >= 0) {
                const value = read(tr.cells[index]);
                if (/^(?:₺\s*\d[\d.,]*|\d[\d.,]*\s*(?:TL|TRY))$/i.test(value))
                  return range + ' Gecelik ' + value;
              }
            }

            const tail = original.slice(original.indexOf(range) + range.length);
            const mobile = tail.match(/^\s*gecelik(?: fiyat[ıi]?)?\s*:?\s*(₺\s*\d[\d.,]*|\d[\d.,]*\s*(?:TL|TRY))\s+(?:(?:min|minimum|en az)\s+)?\d+\s+gece\b/i);
            return mobile ? range + ' Gecelik ' + mobile[1] : original;
          };
          const rows=[...new Set(selected.map(nightlyRow))].filter(x=>x.length<3500);
          return rows.slice(0,300).join('\n--- PRICE ROW ---\n');
        }
        """;

    private const string AdvancePriceSection = """
        () => {
          const norm=s=>String(s||'').toLocaleLowerCase('tr-TR').replace(/\s+/g,' ').trim();
          const dateRange=/(?:[0-9]{1,2}\s+(?:ocak|oca|şubat|şub|mart|mar|nisan|nis|mayıs|may|haziran|haz|temmuz|tem|ağustos|ağu|eylül|eyl|ekim|eki|kasım|kas|aralık|ara|january|february|march|april|may|june|july|august|september|october|november|december)(?:\s+20[0-9]{2})?|20[0-9]{2}-[0-9]{1,2}-[0-9]{1,2})\s*[-–—~]/i;
          const priceScope=el=>{
            if(!el || el===document.body || el===document.documentElement) return false;
            const t=norm(el.innerText || el.textContent || '');
            return t.length<30000 && dateRange.test(t) &&
              /haftalık|gecelik|weekly|nightly/.test(t) && /₺|\btry\b|\btl\b/.test(t);
          };
          const selector='button,[role="button"],.swiper-button-next,.slick-next,[data-slide="next"],[data-bs-slide="next"],[aria-label*="next" i],[aria-label*="sonraki" i]';
          for(const b of document.querySelectorAll(selector)){
            if(b.closest('form,a,.rdrCalendarWrapper,.ui-datepicker,.flatpickr-calendar,[data-calendar]') ||
                !b.getClientRects().length || b.disabled || b.getAttribute('type')==='submit' ||
                b.getAttribute('aria-disabled')==='true' || /disabled/.test(String(b.className))) continue;
            const tag=norm([b.innerText,b.getAttribute('aria-label'),b.getAttribute('title'),b.className,b.getAttribute('data-slide'),b.getAttribute('data-bs-slide')].join(' '));
            if(!/\b(next|sonraki|ileri)\b|swiper-button-next|slick-next|carousel-next|[›»→]/.test(tag)) continue;
            if(/calendar|takvim|rdrnext|month|\bay\b/.test(tag)) continue;
            let p=b.parentElement;
            for(let i=0;p && i<5;i++,p=p.parentElement){
              if(priceScope(p)){ b.click(); return true; }
            }
          }
          // Düğmesiz, yatay taşan fiyat listesi.
          for(const el of document.querySelectorAll('div,section,ul')){
            if(!el.getClientRects().length || el.closest('form') || el.clientWidth<100 ||
               el.scrollWidth-el.clientWidth<40 || !priceScope(el)) continue;
            const css=getComputedStyle(el);
            if(!/auto|scroll/.test(css.overflowX)) continue;
            if(el.scrollLeft+el.clientWidth>=el.scrollWidth-5) continue;
            el.scrollLeft=Math.min(el.scrollWidth-el.clientWidth,el.scrollLeft+Math.max(100,el.clientWidth-30));
            return true;
          }
          return false;
        }
        """;

    private const string ExpandPriceSection = """
        () => {
          const norm = s => String(s || '').toLocaleLowerCase('tr-TR').trim().replace(/\s+/g,' ');
          const exact = /^(tüm fiyatlar|bütün fiyatlar|diğer fiyatlar|diğer dönemleri gör|diğer dönemleri göster|tüm dönemleri gör|tüm dönemleri göster|show all periods|view all periods|fiyat listesini göster|tüm fiyatları (gör|göster)|bütün fiyatları (gör|göster)|daha fazla fiyat (gör|göster)|fiyatları (gör|göster)|show all prices|view all prices|show more prices|all prices|daha fazla göster|tümünü göster|show more|show all)$/;
          for (const b of document.querySelectorAll('button,[role="button"]')) {
            if (b.tagName === 'A' || b.closest('form,a') || b.disabled ||
                b.getAttribute('type') === 'submit' || b.getAttribute('aria-expanded') === 'true' ||
                b.dataset.nastariaPriceExpanded || !b.getClientRects().length) continue;
            const label = norm(b.innerText || b.getAttribute('aria-label'));
            if (!exact.test(label)) continue;
            // Bir genel "daha fazla" düğmesi yalnız fiyat tablosunun yanında geçerli.
            let p = b.parentElement, isPrice = false;
            for (let i = 0; p && i < 4; i++, p = p.parentElement) {
              if (p === document.body || p === document.documentElement) break;
              const t = norm(p.innerText || '');
              if (/(haftalık|gecelik|nightly|weekly)/.test(t) &&
                  /₺|\btry\b|\btl\b/.test(t)) { isPrice = true; break; }
            }
            if (!isPrice) continue;
            b.dataset.nastariaPriceExpanded = '1';
            b.click();
            return true;
          }
          return false;
        }
        """;

    private const string ExpandCalendarSection = """
        () => {
          const norm=s=>String(s||'').toLocaleLowerCase('tr-TR').replace(/\s+/g,' ').trim();
          const labels=/^(müsaitlik takvimi|rezervasyon takvimi|takvimi göster|takvimi gör|takvimi aç|müsaitliği gör|availability calendar|show calendar|view calendar|view availability)$/;
          for(const b of document.querySelectorAll('button,[role="button"]')){
            if(!b.getClientRects().length || b.closest('form,a') || b.disabled ||
               b.getAttribute('type')==='submit' || b.getAttribute('aria-expanded')==='true' ||
               b.dataset.nastariaCalendarOpen)continue;
            if(!labels.test(norm(b.innerText||b.getAttribute('aria-label')||b.getAttribute('title'))))continue;
            b.dataset.nastariaCalendarOpen='1'; b.click(); return true;
          }
          return false;
        }
        """;

    private const string AdvanceDateRangeMonth = """
        async () => {
          const visible = el => el.getClientRects().length > 0 &&
            getComputedStyle(el).visibility !== 'hidden';
          const calendars = [...document.querySelectorAll('.rdrCalendarWrapper')]
            .filter(root => visible(root) && root.querySelectorAll('.rdrDay').length >= 14);
          if (calendars.length !== 1) return 'skip';

          const root = calendars[0];
          const button = root.querySelector('button.rdrNextButton');
          if (!button || !visible(button) || button.disabled ||
              button.getAttribute('aria-disabled') === 'true' ||
              button.getAttribute('type') === 'submit' || button.closest('a') ||
              (button.form && button.type !== 'button')) return 'stop';

          const heading = () => [...root.querySelectorAll('.rdrMonthName')]
            .filter(visible).map(el => el.textContent.trim()).filter(Boolean).join('|');
          const before = heading();
          if (!before) return 'skip';

          button.click();
          for (let i = 0; i < 12; i++) {
            await new Promise(resolve => setTimeout(resolve, 150));
            const current = heading();
            if (current && current !== before) return 'moved';
          }
          return 'unchanged';
        }
        """;

    private const string AdvanceCalendarSection = """
        () => {
          const norm=s=>String(s||'').toLocaleLowerCase('tr-TR').replace(/\s+/g,' ').trim();
          const root='[data-calendar],[class*="calendar" i],[class*="takvim" i],[class*="datepicker" i],[class*="availability" i],[class*="rdp" i],[role="grid"]';
          for(const b of document.querySelectorAll('button,[role="button"]')){
            if(!b.getClientRects().length || b.disabled || b.getAttribute('aria-disabled')==='true' ||
               b.getAttribute('type')==='submit' || b.closest('a') ||
               (b.form && b.type!=='button'))continue;
            const container=b.closest(root);
            if(!container)continue;
            // A real day grid must accompany a generic arrow; not a price carousel.
            if(container.querySelectorAll('[data-date],[data-day],[role="gridcell"],td,button').length<14 &&
               !container.parentElement?.querySelector('[role="grid"],table,.rdrDays,.rdp-month_grid')) continue;
            const label=norm([b.innerText,b.getAttribute('aria-label'),b.getAttribute('title'),b.className].join(' '));
            if(/(?:next.?month|sonraki.?ay|ileri.?ay|calendar.?next|next.?calendar|next.?button|chevron.?right|arrow.?right)/i.test(label) &&
               !/price|fiyat|reserve|rezervasyon|submit/i.test(label)){b.click();return true;}
          }
          return false;
        }
        """;

    private const string DatedCalendarSnapshot = """
        () => {
          const norm = s => String(s || '').toLocaleLowerCase('tr-TR')
            .normalize('NFD').replace(/[\u0300-\u036f]/g,'').replace(/ı/g,'i').trim();
          const names = ['ocak','subat','mart','nisan','mayis','haziran','temmuz','agustos','eylul','ekim','kasim','aralik'];
          const en = ['january','february','march','april','may','june','july','august','september','october','november','december'];
          const trShort = ['oca','sub','mar','nis','may','haz','tem','agu','eyl','eki','kas','ara'];
          const pad = n => String(n).padStart(2,'0');
          const date = (y,m,d) => {
            y=Number(y);m=Number(m);d=Number(d);
            if(y<1900||y>2200||m<1||m>12||d<1||d>31) return null;
            const t=new Date(Date.UTC(y,m-1,d));
            return t.getUTCFullYear()===y && t.getUTCMonth()===m-1 && t.getUTCDate()===d
              ? y+'-'+pad(m)+'-'+pad(d) : null;
          };
          const monthNo = s => {
            const n=norm(s); let i=names.indexOf(n);
            if(i<0)i=trShort.indexOf(n);
            if(i<0)i=en.indexOf(n);
            if(i<0)i=en.findIndex(x=>x.slice(0,3)===n);
            return i<0?null:i+1;
          };
          const monthYear = s => {
            const words=norm(s).split(/[^a-z0-9]+/).filter(Boolean);
            const y=words.find(x=>/^(19|20|21|22)\d{2}$/.test(x));
            const m=words.map(monthNo).find(x=>x!==null);
            return y&&m?[Number(y),m]:null;
          };
          const parseDate = s => {
            const v=String(s||'');
            if((v.match(/\d{4}-\d{1,2}-\d{1,2}/g)||[]).length>1 ||
              /[–—~]/.test(v))return null;
            let a=v.match(/\b(\d{4})-(\d{1,2})-(\d{1,2})\b|^(\d{4})-(\d{1,2})-(\d{1,2})T/);
            if(a)return date(a[1]||a[4],a[2]||a[5],a[3]||a[6]);
            a=norm(v).match(/\b(\d{1,2})[.\/-](\d{1,2})[.\/-](\d{4})\b/);
            if(a)return date(a[3],a[2],a[1]);
            const p=monthYear(v);
            if(!p)return null;
            const d=norm(v).split(/[^a-z0-9]+/).find(x=>/^\d{1,2}$/.test(x));
            return d?date(p[0],p[1],d):null;
          };
          const roots=[...document.querySelectorAll(
            '.rdrMonth,.ui-datepicker-group,.ui-datepicker,.flatpickr-calendar,.fc,.daterangepicker .calendar-table,.rdp-month,.dp__calendar,[role="grid"],[data-calendar],[class*="calendar" i],[class*="availability" i],[class*="takvim" i]'
          )].filter(x=>x.getClientRects().length);
          // Custom takvim: kütüphane/class adı gerekmeksizin bir ay başlığı
          // ve çok sayıda gün hücresi bulunan en yakın kapsayıcıyı bul.
          const discovered=[];
          for(const h of document.querySelectorAll('h2,h3,h4,header,caption,div,span')){
            if(discovered.length>=30)break;
            if(h.children.length>3 || (h.textContent||'').trim().length>32 || !h.getClientRects().length)continue;
            const t=(h.innerText||'').trim();
            if(t.length>32 || !monthYear(t) || !/^[^0-9]*[0-9]{4}$|^[0-9]{4}[^0-9]*$/.test(t))continue;
            let box=h.parentElement;
            for(let i=0;box && i<5;i++,box=box.parentElement){
              if(box===document.body)break;
              const days=[...box.querySelectorAll('button,td,[role="gridcell"],[data-date],[data-day],div,span')]
                .filter(x=>x.children.length===0 && x.getClientRects().length &&
                  /^([1-9]|[12][0-9]|3[01])$/.test((x.innerText||'').trim()));
              if(new Set(days.map(x=>x.innerText.trim())).size>=20){discovered.push(box);break;}
            }
          }
          for(const x of discovered)if(!roots.includes(x))roots.push(x);
          const specific=roots.filter(x=>discovered.includes(x) || x.matches('.rdrMonth,.ui-datepicker-group,.ui-datepicker,.flatpickr-calendar,.fc,.daterangepicker .calendar-table,.rdp-month,.dp__calendar'));
          // Tercih: gerçek ay kapsayıcıları. Diğer bağımsız takvimler
          // varsa onları da tut; yalnız nav/header alt elemanını seçme.
          const selected=roots.filter(x=>!specific.some(y=>y!==x&&x.contains(y)) &&
            (specific.includes(x) || !roots.some(y=>y!==x&&y.contains(x)&&
              y.querySelector('button,td,[data-date],[role="gridcell"]'))));
          for (const root of specific) if(!selected.includes(root))selected.push(root);
          const results=[];
          const legend=[];
          const uniq=new Set();
          for(const root of selected.slice(0,30)){
            const h=root.querySelector('.rdrMonthName,.ui-datepicker-title,.flatpickr-current-month,.fc-toolbar-title,th.month,[class*="monthName" i],[class*="month-title" i],.rdp-month_caption,.dp__month_year_row,[class*="month-year" i],[class*="monthLabel" i],caption');
            let heading=h?.innerText||'';
            if(h){
              for(const input of h.querySelectorAll('input,select')) heading+=' '+(input.value||'');
            }
            let my=monthYear(heading);
            if(!my) {
              const headers=[...root.querySelectorAll('h2,h3,h4,header,[class*="month" i],[class*="header" i],caption')]
                .map(x=>(x.innerText||'').trim()).filter(x=>x.length<45)
                .map(monthYear).filter(Boolean);
              const unique=[...new Set(headers.map(x=>x.join('-')))];
              if(unique.length===1)my=headers[0];
            }
            let candidates=[...root.querySelectorAll('.rdrDay,.flatpickr-day,td,[data-date],[data-day],[data-full-date],[data-value],[data-timestamp],time[datetime],[role="gridcell"],button,[class*="calendar-day" i],[class*="calendarDay" i],.dp__cell_inner,.rdp-day')];
            if(discovered.includes(root)){
              for(const x of root.querySelectorAll('div,span')){
                if(x.children.length || !/^([1-9]|[12][0-9]|3[01])$/.test((x.innerText||'').trim()))continue;
                const parent=x.parentElement;
                if(parent && parent!==root && !candidates.includes(parent) &&
                   parent.children.length<=6 && (parent.innerText||'').length<90)
                  candidates.push(parent);
              }
            }
            // Üst hücre zaten seçildiyse alt hücreyi tekrar okuma.
            candidates=candidates.filter(x=>x.getClientRects().length && getComputedStyle(x).visibility!=='hidden' && getComputedStyle(x).opacity!=='0')
              .filter(x=>!candidates.some(y=>y!==x&&y.contains(x) &&
                y.matches('td,[role="gridcell"],.rdrDay,.flatpickr-day')));
            for(const el of candidates.slice(0,250)){
              const cls=String(el.className||'');
              if(/rdrDayPassive|flatpickr-day.*(prevMonthDay|nextMonthDay)|ui-datepicker-other-month|fc-day-other/i.test(cls))continue;
              let iso=null;
              for(const attr of ['data-date','data-day','data-full-date','data-value','datetime','aria-label','title']){
                iso=parseDate(el.getAttribute(attr));
                if(iso)break;
              }
              const num=el.querySelector('.rdrDayNumber,[class*="day-number" i],[class*="dayNumber" i]')?.innerText||el.querySelector('a')?.innerText||el.innerText||'';
              const day=String(num).trim().match(/^\s*(\d{1,2})(?:\s|$)/);
              if(!iso && day && el.hasAttribute('data-year') && el.hasAttribute('data-month') && el.closest('.ui-datepicker'))
                iso=date(el.getAttribute('data-year'),Number(el.getAttribute('data-month'))+1,day[1]);
              if(!iso && my && day && !/[-–—~]/.test(num) &&
                  !/(?:prev|next|outside|other.month|passive|adjacent)/i.test(cls))
                iso=date(my[0],my[1],day[1]);
              if(!iso)continue;
              const attributes=[...el.attributes].filter(a=>a.name==='title'||a.name==='aria-label'||a.name==='aria-disabled'||a.name.startsWith('data-'))
                .map(a=>a.name+'='+a.value.slice(0,140)).join(';');
              const children=[...el.querySelectorAll('[class],[title],[aria-label],[data-tooltip],[data-tooltip-content],[data-original-title],[data-status],[data-state],[data-booked],[data-occupied]')]
                .filter(x=>x.getClientRects().length && getComputedStyle(x).visibility!=='hidden' &&
                  getComputedStyle(x).opacity!=='0').slice(0,24)
                .map(x=>[...['title','aria-label','data-tooltip','data-tooltip-content','data-original-title','data-status','data-state','data-booked','data-occupied']
                  .map(k=>x.getAttribute(k)?k+'='+x.getAttribute(k).slice(0,120):''),
                  typeof x.className==='string'?x.className:''].filter(Boolean).join(';'))
                .filter(Boolean).join(';').slice(0,700);
              const style=getComputedStyle(el);
              const marks=[...el.querySelectorAll('span,div')].filter(x=>x.getClientRects().length &&
                getComputedStyle(x).visibility!=='hidden' && getComputedStyle(x).opacity!=='0').slice(0,24).map(x=>{
                const cs=getComputedStyle(x);
                return cs.backgroundColor==='rgba(0, 0, 0, 0)'&&cs.backgroundImage==='none'?'':String(x.className||'')+':'+cs.backgroundColor+':'+cs.backgroundImage.slice(0,120);
              }).filter(Boolean).join(';').slice(0,700);
              const row=[iso,cls,el.disabled?'disabled':'',attributes,
                  children,(el.innerText||'').trim().replace(/\s+/g,' ').slice(0,90),
                  'bg='+style.backgroundColor+'; image='+style.backgroundImage.slice(0,120)+'; children='+marks]
                  .map(part=>part.replace(/[|\r\n]+/g,' ').replace(/\s+/g,' ').trim()).join(' | ');
              if(!uniq.has(row)){uniq.add(row);results.push(row);}
            }
          }
          for(const el of document.querySelectorAll('span,small,li,label,div')){
            if(el.children.length>4 || (el.textContent||'').length>90 ||
               !el.getClientRects().length || el.closest('button,td,[role="gridcell"],[data-date]') ||
               getComputedStyle(el).visibility==='hidden' || getComputedStyle(el).opacity==='0')continue;
            const t=(el.innerText||'').replace(/[|\r\n]+/g,' ').trim();
            if(t.length>0&&t.length<55&&/^(dolu|kapalı|kapali|müsait|musait|rezerve|boş|giriş|çıkış|check.?in|check.?out|booked|available|unavailable|reserved|occupied|blocked)/i.test(t)){
              const parent=el.parentElement;
              const swatches=[el,...el.querySelectorAll('span,i,div,svg'),...(parent && (parent.innerText||'').trim()===t ?
                [...parent.querySelectorAll('span,i,div,svg')].slice(0,8):[])];
              const colors=[...new Set(swatches.slice(0,16).filter(x=>x.getClientRects().length &&
                getComputedStyle(x).visibility!=='hidden' && getComputedStyle(x).opacity!=='0' &&
                getComputedStyle(x).backgroundImage==='none')
                .map(x=>getComputedStyle(x).backgroundColor))].join(';');
              legend.push('LEGEND ITEM | '+t+' | '+String(el.className||'')+' | '+colors);
            }
          }
          return [...new Set(legend)].slice(0,50).join('\n')+'\nISO DATE | CLASS | STATUS | ATTRIBUTES | CHILD CLASSES | TEXT | COLOR\n'+results.join('\n');
        }
        """;

    private const string CalendarSnapshot = """
        () => {
          const roots = [...document.querySelectorAll(
            '.fc,.ui-datepicker,.flatpickr-calendar,.daterangepicker,.rdrCalendarWrapper,[data-calendar],[class*="calendar" i],[class*="availability" i],[class*="takvim" i],[id*="calendar" i]'
          )].filter(x=>x.getClientRects().length).slice(0,30);
          return roots.map(x=>x.outerHTML).join('\n').slice(0,300000);
        }
        """;
}
