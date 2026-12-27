using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController, Authorize(Roles = "Admin"), Route("api/entegrasyonlar/meta")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MetaAyarController(MetaPanel panel) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Oku(CancellationToken ct) => Isle(null, false, ct);

    [HttpPut]
    public Task<IActionResult> Kaydet([FromBody] MetaForm form, CancellationToken ct) => Isle(form, true, ct);

    [HttpPost("whatsapp-kontrol")]
    public Task<IActionResult> Kontrol([FromBody] MetaForm form, CancellationToken ct) => Isle(form, false, ct);

    private ObjectResult Hata(int status, string message) => StatusCode(status, new { message });
    private ObjectResult Eski() => Hata(409, "Meta ayarları değişti. Güncel bilgileri yeniden yükleyin.");

    private async Task<IActionResult> Isle(MetaForm? form, bool yaz, CancellationToken ct)
    {
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || !panel.Yetkili(id))
            return Hata(403, "Bu işlem için sunucuda yetkilendirilmiş yönetici hesabı gerekir.");
        try
        {
            var a = await panel.Oku(ct);
            if (form == null) return Ok(panel.Goster(a));
            if (form.Surum != a.Surum) return Eski();
            var b = panel.Hazirla(a, form);
            if (!yaz)
            {
                var numara = await panel.Dogrula(b, ct);
                return Ok(new { numara, b.PhoneNumberId });
            }
            await panel.Kaydet(a, b, id, ct, !string.IsNullOrWhiteSpace(form.ManuelToken));
            return Ok(panel.Goster(b));
        }
        catch (MetaHata ex) { return Hata(422, ex.Message); }
        catch (DbUpdateConcurrencyException) { return Eski(); }
        catch (DbUpdateException) { return Hata(409, "Kayıt tamamlanamadı. Ayarları yeniden yükleyin."); }
        catch (CryptographicException)
        { return Hata(503, "Meta ayarları açılamadı. Sunucudaki Data Protection anahtarlarını kontrol edin."); }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException or FormatException)
        { return Hata(502, "Meta yanıtı doğrulanamadı. Bağlantıyı kontrol edin."); }
    }
}
