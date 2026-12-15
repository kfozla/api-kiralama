using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace api_kiralama.Controllers;

public sealed record SmsAyarUpdate(
    bool Aktif, bool OnayOtomatikGonder, string OnayMesajSablonu,
    bool IptalOtomatikGonder, string IptalMesajSablonu,
    bool GirisHatirlatmaAktif, int GirisHatirlatmaGunOnce, string GirisHatirlatmaSaat, string GirisMesajSablonu,
    bool CikisHatirlatmaAktif, int CikisHatirlatmaGunOnce, string CikisHatirlatmaSaat, string CikisMesajSablonu);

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
        return Ok(new { a.Aktif, a.OnayOtomatikGonder, a.OnayMesajSablonu, a.IptalOtomatikGonder, a.IptalMesajSablonu,
            a.GirisHatirlatmaAktif, a.GirisHatirlatmaGunOnce, girisHatirlatmaSaat = a.GirisHatirlatmaSaat.ToString(@"hh\:mm"), a.GirisMesajSablonu,
            a.CikisHatirlatmaAktif, a.CikisHatirlatmaGunOnce, cikisHatirlatmaSaat = a.CikisHatirlatmaSaat.ToString(@"hh\:mm"), a.CikisMesajSablonu,
            ortam = _netgsm.Sandbox ? "sandbox" : "production", sender = _netgsm.Sender,
            productionAllowed = _netgsm.ProductionAllowed });
    }

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] SmsAyarUpdate request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OnayMesajSablonu) || request.OnayMesajSablonu.Length > 1800)
            return BadRequest("SMS sablonu 1-1800 karakter olmalidir.");
        if (!ValidText(request.IptalMesajSablonu) || !ValidText(request.GirisMesajSablonu) || !ValidText(request.CikisMesajSablonu))
            return BadRequest("Tum SMS sablonlari 1-1800 karakter olmalidir.");
        if (request.GirisHatirlatmaGunOnce < 0 || request.GirisHatirlatmaGunOnce > 30 ||
            request.CikisHatirlatmaGunOnce < 0 || request.CikisHatirlatmaGunOnce > 30)
            return BadRequest("Hatirlatma gunu 0-30 arasinda olmalidir.");
        if (!TimeSpan.TryParseExact(request.GirisHatirlatmaSaat, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var girisSaat) ||
            !TimeSpan.TryParseExact(request.CikisHatirlatmaSaat, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var cikisSaat) ||
            girisSaat >= TimeSpan.FromDays(1) || cikisSaat >= TimeSpan.FromDays(1))
            return BadRequest("Saat HH:mm biciminde olmalidir.");
        var a = await _automation.GetSettingsAsync(ct);
        a.IptalOtomatikGonder = request.IptalOtomatikGonder;
        a.IptalMesajSablonu = request.IptalMesajSablonu;
        a.GirisHatirlatmaAktif = request.GirisHatirlatmaAktif;
        a.GirisHatirlatmaGunOnce = request.GirisHatirlatmaGunOnce;
        a.GirisHatirlatmaSaat = girisSaat;
        a.GirisMesajSablonu = request.GirisMesajSablonu;
        a.CikisHatirlatmaAktif = request.CikisHatirlatmaAktif;
        a.CikisHatirlatmaGunOnce = request.CikisHatirlatmaGunOnce;
        a.CikisHatirlatmaSaat = cikisSaat;
        a.CikisMesajSablonu = request.CikisMesajSablonu;
        a.Aktif = request.Aktif;
        a.OnayOtomatikGonder = request.OnayOtomatikGonder;
        a.OnayMesajSablonu = request.OnayMesajSablonu;
        a.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return await Get(ct);
    }

    private static bool ValidText(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 1800;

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
