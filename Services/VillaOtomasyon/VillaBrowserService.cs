using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace api_kiralama.Services.VillaOtomasyon;

// Her analizde geniş kapsamlı, herkese açık web kaynaklarını toplar.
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

    public async Task<(string Text, string PriceText, string CalendarText, string NetworkText, List<string> Warnings)> ReadAsync(
        string url, bool info, bool calendar, CancellationToken ct)
    {
        var warnings = new List<string>();

        if (!Enabled)
            return ("", "", "", "", new() { "Playwright dinamik analiz kapalı." });

        if (!await Slots.WaitAsync(0, ct))
            return ("", "", "", "", new() { "Playwright meşgul; statik analiz korundu." });

        try
        {
            return await ReadCoreAsync(url, info, calendar, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
               (ex is PlaywrightException or OperationCanceledException or
                HttpRequestException or InvalidOperationException or IOException))
        {
            warnings.Add("Playwright dinamik analiz tamamlanamadı; ilk analiz korundu. Chromium kurulumu, sandbox ve süre sınırını kontrol edin.");
            return ("", "", "", "", warnings);
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<(string Text, string PriceText, string CalendarText, string NetworkText, List<string> Warnings)> ReadCoreAsync(
        string url, bool info, bool calendar, CancellationToken ct)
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

        async Task Snapshot(string label)
        {
            try
            {
                // Fiyat dönemi metnini DOM'un görünür satır sonlarıyla ayrı tut.
                // Takvimi ilerletirken metin tablosu yeniden AI'a karışmasın.
                if (label is "initial" or "price expanded" or "final")
                {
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
            catch (PlaywrightException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        try
        {
            await page.GotoAsync(origin.AbsoluteUri, new()
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = Math.Min(seconds * 1000, 25_000)
            }).WaitAsync(token);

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

            // Sadece fiyat bölümüne ait, etiketinden anlaşılan genişletme
            // düğmesi. Rezervasyon formu, bağlantı veya genel submit tıklanmaz.
            for (var i = 0; i < 3 && watch.Elapsed.TotalSeconds < seconds - 12; i++)
            {
                var expanded = await page.EvaluateAsync<bool>(ExpandPriceSection).WaitAsync(token);
                if (!expanded) break;
                await Task.Delay(650, token);
                await Snapshot("price expanded");
            }

            if (calendar)
            {
                var months = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Browser:CalendarMonths", 12), 1, 24);
                var selector = ".fc .fc-next-button:visible, .ui-datepicker .ui-datepicker-next:visible, " +
                    ".flatpickr-calendar .flatpickr-next-month:visible, .daterangepicker th.next.available:visible, " +
                    ".rdrNextButton:visible, [class*='calendar' i] button[aria-label='Next month']:visible, " +
                    "[class*='calendar' i] button[aria-label='Sonraki ay']:visible";

                for (var month = 1; month < months && watch.Elapsed.TotalSeconds < seconds - 6; month++)
                {
                    var next = page.Locator(selector).First;
                    if (await next.CountAsync() == 0 || !await next.IsEnabledAsync())
                        break;
                    try
                    {
                        await next.ClickAsync(new() { Timeout = 1600 });
                        await Task.Delay(750, token);
                        await Snapshot("calendar month " + month);
                    }
                    catch (PlaywrightException) { break; }
                }
            }

            for (var i = 0; i < 8 && Volatile.Read(ref active) > 0; i++)
                await Task.Delay(250, token);
            await Snapshot("final");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            warnings.Add("Tarayıcı süre sınırına ulaştı; toplanmış veriler analiz ediliyor.");
        }
        catch (PlaywrightException)
        {
            warnings.Add("Bazı dinamik sayfa işlemleri tamamlanamadı; toplanmış veriler analiz ediliyor.");
        }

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
        warnings.Add($"V7: {allowed} HTTP GET denemesi, {records.Length} benzersiz metin kaynağı toplandı. Veri çıkarımı önizlemedir.");
        if (debug)
        {
            warnings.Add($"DEBUG: ağ={records.Count(x => x.Kind == "NETWORK")}, script={records.Count(x => x.Kind == "SCRIPT")}, DOM={records.Count(x => x.Kind == "DOM")}, takvim={records.Count(x => x.Kind == "CALENDAR")}, atlanan={skipped}, byte={totalBytes}.");
            foreach (var item in diagnostics.OrderByDescending(x => x.Value).Take(35))
                warnings.Add($"DEBUG: {item.Key} ({item.Value})");
        }

        // Aynı DOM'a ait initial/final ayrı tutulur, fiyat satırları ortadan
        // kırpılmasın. Dated calendar ayrı bütçesi nedeniyle genel JS ile yarışmaz.
        var priceText = string.Join("\n\n--- PRICE SNAPSHOT ---\n", priceSnapshots.Distinct());
        var calendarBudget = Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:CalendarChars", 220_000), 60_000, 600_000);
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
            if (calendarText.Length + line.Length + 1 > calendarBudget) break;
            calendarText.AppendLine(line);
            included++;
        }
        if (included < dateLines.Count)
            warnings.Add($"V7: tarihli takvim bağlamı doldu; {dateLines.Count - included} hücre kanıtı atlandı.");
        warnings.Add($"V7: {included}/{dateLines.Count} benzersiz tarihli takvim satırı modele hazırlanmış durumda.");

        var network = new StringBuilder();
        var networkUsed = new Dictionary<int, int>();
        AddGroup(network, records, Enumerable.Range(0, records.Length).Where(i => records[i].Kind == "NETWORK").ToArray(),
            Math.Clamp(_configuration.GetValue("VillaOtomasyon:Source:NetworkChars", 180_000), 30_000, 600_000),
            networkUsed);

        warnings.Add($"V7: {datedCalendar.Count} ayrı tarihli takvim görüntüsü, {priceSnapshots.Count} fiyat metni görüntüsü.");
        return (result.ToString(), priceText, calendarText.ToString(), network.ToString(), warnings);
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

    private const string ExpandPriceSection = """
        () => {
          const norm = s => String(s || '').toLocaleLowerCase('tr-TR').trim().replace(/\s+/g,' ');
          const exact = /^(tüm fiyatları (gör|göster)|bütün fiyatları (gör|göster)|daha fazla fiyat (gör|göster)|fiyatları (gör|göster)|show all prices|view all prices|show more prices|all prices|daha fazla göster|tümünü göster|show more|show all)$/;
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
            '.rdrMonth,.ui-datepicker-group,.ui-datepicker,.flatpickr-calendar,.fc,.daterangepicker .calendar-table,[data-calendar],[class*="calendar" i],[class*="availability" i],[class*="takvim" i]'
          )].filter(x=>x.getClientRects().length);
          const specific=roots.filter(x=>x.matches('.rdrMonth,.ui-datepicker-group,.ui-datepicker,.flatpickr-calendar,.fc,.daterangepicker .calendar-table'));
          const selected=specific.length?specific:roots.filter(x=>!roots.some(y=>y!==x&&x.contains(y)));
          const results=[];
          const legend=[];
          const uniq=new Set();
          for(const root of selected.slice(0,30)){
            const h=root.querySelector('.rdrMonthName,.ui-datepicker-title,.flatpickr-current-month,.fc-toolbar-title,th.month,[class*="monthName" i],[class*="month-title" i]');
            let heading=h?.innerText||'';
            if(h){
              for(const input of h.querySelectorAll('input,select')) heading+=' '+(input.value||'');
            }
            const my=monthYear(heading);
            let candidates=[...root.querySelectorAll('.rdrDay,.flatpickr-day,td[data-date],td, [data-date], [data-day], time[datetime]')];
            // Üst hücre zaten seçildiyse alt hücreyi tekrar okuma.
            candidates=candidates.filter(x=>!candidates.some(y=>y!==x&&y.contains(x)));
            for(const el of candidates.slice(0,250)){
              const cls=String(el.className||'');
              if(/rdrDayPassive|flatpickr-day.*(prevMonthDay|nextMonthDay)|ui-datepicker-other-month|fc-day-other/i.test(cls))continue;
              let iso=null;
              for(const attr of ['data-date','data-day','data-full-date','datetime','aria-label','title']){
                iso=parseDate(el.getAttribute(attr));
                if(iso)break;
              }
              const num=el.querySelector('.rdrDayNumber')?.innerText||el.querySelector('a')?.innerText||el.innerText||'';
              const day=String(num).trim().match(/^\s*(\d{1,2})(?:\s|$)/);
              if(!iso && day && el.hasAttribute('data-year') && el.hasAttribute('data-month') && el.closest('.ui-datepicker'))
                iso=date(el.getAttribute('data-year'),Number(el.getAttribute('data-month'))+1,day[1]);
              if(!iso && my && day)iso=date(my[0],my[1],day[1]);
              if(!iso)continue;
              const attributes=[...el.attributes].filter(a=>a.name==='title'||a.name==='aria-label'||a.name==='aria-disabled'||a.name.startsWith('data-'))
                .map(a=>a.name+'='+a.value.slice(0,100)).join(';');
              const children=[...el.querySelectorAll('[class],[title],[aria-label]')].slice(0,12)
                .map(x=>[typeof x.className==='string'?x.className:'',x.getAttribute('title')||'',x.getAttribute('aria-label')||''].filter(Boolean).join(':'))
                .filter(Boolean).join(';').slice(0,220);
              const style=getComputedStyle(el);
              const marks=[...el.querySelectorAll('span,div')].slice(0,12).map(x=>{
                const cs=getComputedStyle(x);
                return cs.backgroundColor==='rgba(0, 0, 0, 0)'&&cs.backgroundImage==='none'?'':String(x.className||'')+':'+cs.backgroundColor+':'+cs.backgroundImage.slice(0,120);
              }).filter(Boolean).join(';').slice(0,180);
              const row=[iso,cls,el.disabled?'disabled':'',attributes,
                  children,(el.innerText||'').trim().replace(/\s+/g,' ').slice(0,90),
                  'bg='+style.backgroundColor+'; image='+style.backgroundImage.slice(0,120)+'; children='+marks].join(' | ');
              if(!uniq.has(row)){uniq.add(row);results.push(row);}
            }
          }
          for(const el of document.querySelectorAll('span,small,li,label')){
            const t=(el.innerText||'').trim();
            if(t.length>0&&t.length<70&&/^(dolu|kapalı|kapali|müsait|musait|rezerve|giriş|çıkış|check.?in|check.?out|booked|available|unavailable|reserved)/i.test(t))
              legend.push(t+' | '+String(el.className||'')+' | '+getComputedStyle(el).backgroundColor+' | parent='+String(el.parentElement?.className||''));
          }
          return 'LEGEND: '+[...new Set(legend)].slice(0,50).join('\n')+'\nISO DATE | CLASS | STATUS | ATTRIBUTES | CHILD CLASSES | TEXT | COLOR\n'+results.join('\n');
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
