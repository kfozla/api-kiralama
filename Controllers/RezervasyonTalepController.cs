using System.ComponentModel.DataAnnotations;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController, Authorize, Route("api/rezervasyon-talepleri")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RezervasyonTalepController(TalepService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Liste(CancellationToken ct,
        [RegularExpression("^(yeni|islendi|iptal|hepsi)$")] string durum = "yeni", [MaxLength(100)] string? ara = null,
        [Range(1, 100000)] int sayfa = 1, [Range(1, 50)] int adet = 15) =>
        Ok(await service.Liste(durum, ara, sayfa, adet, ct));

    [HttpPost("{id:int}/isleme-al")]
    public Task<IActionResult> Al(int id, [FromServices] RezervasyonService rezervasyon, CancellationToken ct) =>
        Islem(id, rezervasyon, ct);

    [HttpPost("{id:int}/iptal")]
    public Task<IActionResult> Iptal(int id, CancellationToken ct) => Islem(id, null, ct);

    async Task<IActionResult> Islem(int id, RezervasyonService? rezervasyon, CancellationToken ct)
    {
        try { return Ok(await service.Islem(id, rezervasyon, ct)); }
        catch (SiteHatasi e) { return StatusCode(e.Http, new { e.Kod, message = e.Message }); }
        catch (ArgumentException e) { return Conflict(new { message = e.Message }); }
        catch (InvalidOperationException)
        {
            return Conflict(new { message = "Müsaitlik, fiyat veya villa bilgileri değişmiş olabilir. Takvimi ve fiyatları kontrol edin." });
        }
    }
}
