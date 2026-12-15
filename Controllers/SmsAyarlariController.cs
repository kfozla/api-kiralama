using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace api_kiralama.Controllers;

public sealed record SmsAyarUpdate(bool Aktif, bool OnayOtomatikGonder, string OnayMesajSablonu);

[ApiController]
[Authorize] // IMPORTANT: apply your real ADMIN permission policy/role here
[Route("api/sms-ayarlari")]
public sealed class SmsAyarlariController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly SmsAutomationService _automation;
    private readonly NetgsmOptions _netgsm;
    public SmsAyarlariController(AppDbContext db, SmsAutomationService automation, IOptions<NetgsmOptions> netgsm)
    { _db = db; _automation = automation; _netgsm = netgsm.Value; }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var a = await _automation.GetSettingsAsync(ct);
        return Ok(new { a.Aktif, a.OnayOtomatikGonder, a.OnayMesajSablonu,
            ortam = _netgsm.Sandbox ? "sandbox" : "production", sender = _netgsm.Sender,
            productionAllowed = _netgsm.ProductionAllowed });
    }

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] SmsAyarUpdate request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OnayMesajSablonu) || request.OnayMesajSablonu.Length > 1800)
            return BadRequest("SMS sablonu 1-1800 karakter olmalidir.");
        var a = await _automation.GetSettingsAsync(ct);
        a.Aktif = request.Aktif;
        a.OnayOtomatikGonder = request.OnayOtomatikGonder;
        a.OnayMesajSablonu = request.OnayMesajSablonu;
        a.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { a.Aktif, a.OnayOtomatikGonder, a.OnayMesajSablonu });
    }

    [HttpGet("gonderimler")]
    public async Task<IActionResult> Logs([FromQuery] int take = 50, CancellationToken ct = default)
    {
        var items = await _db.Set<SmsGonderim>().AsNoTracking()
            .OrderByDescending(x => x.Id).Take(Math.Clamp(take, 1, 100))
            .Select(x => new { x.Id, x.RezervasyonId, x.Durum, x.JobId, x.Hata, x.OlusturulmaUtc, x.TamamlanmaUtc,
                telefonSon4 = x.Telefon.Length >= 4 ? x.Telefon.Substring(x.Telefon.Length-4) : "" })
            .ToListAsync(ct);
        return Ok(items);
    }
}
