using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Services.VillaOtomasyon;
using api_kiralama.Services.YapayZeka;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController, Authorize(Roles = "Admin"), Route("api/yapay-zeka")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class YapayZekaController(AiPanel panel, AppDbContext db, IHttpClientFactory factory) : ControllerBase
{
    private long Kim => long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
    private ObjectResult Hata(string message, int status = 400) => StatusCode(status, new { message });
    private ObjectResult Yetki() => Hata("Yapay zekâ ayarlarını yalnızca sunucuda tanımlı yönetici düzenleyebilir.", 403);
    private ObjectResult Eski() => Hata("Ayarlar değişti. Sayfayı yenileyip tekrar deneyin.", 409);

    [HttpGet]
    public async Task<IActionResult> Oku(CancellationToken ct)
    {
        if (!panel.Yetkili(Kim)) return Yetki();
        await panel.Yukle(ct);
        return Ok(panel.Goster());
    }

    [HttpGet("sohbetler")]
    public async Task<IActionResult> Sohbetler([FromQuery] string? q, CancellationToken ct)
    {
        if (!panel.Yetkili(Kim)) return Yetki();
        q = q?.Trim() ?? "";
        if (q.Length > 80) return Hata("Arama metni çok uzun.");
        var wa = await db.WhatsAppConversations.AsNoTracking()
            .Where(x => x.WhatsAppAccount.IsActive && (q == "" ||
                (x.CustomerName ?? "").Contains(q) || x.CustomerWaId.Contains(q)))
            .OrderByDescending(x => x.LastMessageAtUtc).Take(20)
            .Select(x => new { x.Id, Ad = x.CustomerName ?? x.CustomerWaId }).ToListAsync(ct);
        var ig = await db.InstagramConversations.AsNoTracking()
            .Where(x => x.InstagramAccount.IsActive && (q == "" ||
                (x.CustomerName ?? "").Contains(q) || (x.CustomerUsername ?? "").Contains(q)))
            .OrderByDescending(x => x.LastMessageAtUtc).Take(20)
            .Select(x => new { x.Id, Ad = x.CustomerUsername ?? x.CustomerName ?? "Instagram" }).ToListAsync(ct);
        return Ok(wa.Select(x => new { key = "wa:" + x.Id, x.Ad })
            .Concat(ig.Select(x => new { key = "ig:" + x.Id, x.Ad })));
    }

    [HttpPut]
    public Task<IActionResult> Kaydet(AiDegisiklik d, CancellationToken ct) => Islem(d, "kaydet", ct);

    [HttpPost("kontrol/{tip}")]
    public Task<IActionResult> Kontrol(string tip, AiDegisiklik d, CancellationToken ct) =>
        tip is "openai" or "drive" ? Islem(d, tip, ct) : Task.FromResult<IActionResult>(NotFound());

    private static bool GecerliModel(string? value) => value != null &&
        Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z") && !value.StartsWith("sk-");
    private static bool GecerliKey(string? value) => value == null ||
        value.Length <= 2048 && value.All(c => c >= '!' && c <= '~');

    private async Task<IActionResult> Islem(AiDegisiklik d, string tip, CancellationToken ct)
    {
        if (!panel.Yetkili(Kim)) return Yetki();
        await panel.Yukle(ct);
        if (d.Surum != panel.Surum) return Eski();
        var t = d.Tercih with
        {
            Model = d.Tercih.Model.Trim(),
            VillaModel = AiPanel.Temiz(d.Tercih.VillaModel),
            SeoModel = AiPanel.Temiz(d.Tercih.SeoModel),
            SatisModel = AiPanel.Temiz(d.Tercih.SatisModel),
            Site = AiPanel.Temiz(d.Tercih.Site)?.TrimEnd('/')
        };
        try
        {
            var open = AiPanel.Temiz(d.OpenAiKey);
            var drive = AiPanel.Temiz(d.DriveKey);
            if ((d.OpenAiSil && open != null) || (d.DriveSil && drive != null))
                return Hata("Silme ve değiştirme aynı anda yapılamaz.");
            if (!GecerliKey(open) || !GecerliKey(drive))
                return Hata("Anahtarı başına Bearer eklemeden girin.");
            if (tip != "drive" && !d.OpenAiSil) open ??= panel.OpenAiKey;
            if (tip != "openai" && !d.DriveSil) drive ??= panel.DriveKey;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            if (tip == "drive")
            {
                if (drive == null || string.IsNullOrWhiteSpace(d.Klasor))
                    return Hata("Drive anahtarını ve herkese açık bir Drive klasör bağlantısını girin.");
                var (id, resource) = VillaDriveService.Folder(d.Klasor);
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://www.googleapis.com/drive/v3/files/{id}?fields=id,mimeType&supportsAllDrives=true");
                req.Headers.Add("X-Goog-Api-Key", drive);
                if (resource != null) req.Headers.Add("X-Goog-Drive-Resource-Keys", id + "/" + resource);
                using var http = factory.CreateClient("VillaDrive");
                using var response = await http.SendAsync(req, timeout.Token);
                if (!response.IsSuccessStatusCode) return Hata($"Drive klasörü okunamadı (HTTP {(int)response.StatusCode}). Erişim iznini ve anahtarı kontrol edin.", 422);
                using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (!data.RootElement.TryGetProperty("mimeType", out var mime) ||
                    mime.GetString() != "application/vnd.google-apps.folder") return Hata("Paylaşılan adres bir klasör olmalı.");
                return Ok(new { message = "Drive klasörüne erişim doğrulandı. Fotoğraf aktarılmadı." });
            }
            var models = new[] { t.Model, t.VillaModel ?? t.Model, t.SeoModel ?? t.Model, t.SatisModel ?? t.Model }.Distinct().ToArray();
            if (!models.All(GecerliModel)) return Hata("Geçerli OpenAI model kimliği girin.");
            if (tip == "openai")
            {
                if (open == null) return Hata("Önce bir OpenAI anahtarı girin.");
                using var http = factory.CreateClient("VillaOpenAI");
                foreach (var model in models)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models/" + Uri.EscapeDataString(model));
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", open);
                    using var response = await http.SendAsync(req, timeout.Token);
                    if (!response.IsSuccessStatusCode) return Hata($"Model erişimi doğrulanamadı ({model}, HTTP {(int)response.StatusCode}). Anahtarı ve model okuma iznini kontrol edin.", 422);
                }
                return Ok(new { message = "Model bilgilerine erişim doğrulandı. Üretim ve araç çağrıları denenmedi." });
            }

            if ((d.OpenAiSil || d.DriveSil) && d.SilOnay != "SIL") return Hata("Anahtar silme onayı gerekli.");
            if (t.Aktif && open == null) return Hata("Satış asistanı için OpenAI anahtarı gerekli.");
            if (!t.Aktif) t = t with { Canli = false };
            if (t.Canli && d.Onay != "CANLI") return Hata("Canlı gönderimi onaylayın.");
            if (t.Kapsam is not ("Tum" or "Secili" or "Yok")) return Hata("Sohbet kapsamını seçin.");
            if (t.Kapsam != "Secili") t = t with { Sohbetler = [] };
            else
            {
                if (t.Sohbetler.Length == 0 || t.Sohbetler.Any(x => x == null ||
                    !Regex.IsMatch(x, @"\A(wa|ig):[1-9][0-9]{0,18}\z") || !long.TryParse(x[3..], out _)))
                    return Hata("En az bir geçerli sohbet seçin.");
                t = t with { Sohbetler = t.Sohbetler.Distinct().ToArray() };
                var added = t.Sohbetler.Except(panel.Ayar.Sohbetler).ToArray();
                var wa = added.Where(x => x.StartsWith("wa:")).Select(x => long.Parse(x[3..])).ToArray();
                var ig = added.Where(x => x.StartsWith("ig:")).Select(x => long.Parse(x[3..])).ToArray();
                if ((wa.Length > 0 && await db.WhatsAppConversations.CountAsync(x =>
                        x.WhatsAppAccount.IsActive && wa.Contains(x.Id), ct) != wa.Length) ||
                    (ig.Length > 0 && await db.InstagramConversations.CountAsync(x =>
                        x.InstagramAccount.IsActive && ig.Contains(x.Id), ct) != ig.Length))
                    return Hata("Seçilen sohbet artık aktif değil.");
            }
            if (t.Site != null && (!Uri.TryCreate(t.Site, UriKind.Absolute, out var u) ||
                u.Scheme != "https" || u.UserInfo != "" || u.Query != "" || u.Fragment != "" ||
                u.IsLoopback || t.Site.Any(char.IsWhiteSpace) || t.Site.Contains('\\')))
                return Hata("Müşteri sitesi için sorgu veya kullanıcı bilgisi içermeyen bir HTTPS adresi girin.");
            if (t.Canli && t.Site == null) return Hata("Canlı gönderim için müşteri site adresini girin.");
            await panel.Kaydet(t, Kim, open, drive, ct);
            return Ok(panel.Goster());
        }
        catch (DbUpdateConcurrencyException) { return Eski(); }
        catch (DbUpdateException) when (d.Surum == 0) { return Hata("İlk kayıt yapılamadı. Sayfayı yenileyip veritabanını kontrol edin.", 409); }
        catch (CryptographicException) { return Hata("Kayıtlı anahtar açılamadı. Sunucudaki Data Protection dosyalarını kontrol edin veya anahtarı yenileyin.", 409); }
        catch (ArgumentException) { return Hata("Klasör bağlantısını ve girilen bilgileri kontrol edin."); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        { return Hata("Sağlayıcı yanıtı alınamadı. Bağlantıyı tekrar deneyin.", 502); }
    }
}
