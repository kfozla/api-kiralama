using api_kiralama.Data;
using api_kiralama.Services;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Controllers;

[Authorize, ApiController, Route("api/emlak-tanim")]
public sealed class EmlakTanimController(AppDbContext db, EmlakTanimService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct, [FromQuery] bool form = false) => Ok(new
    {
        gruplar = await db.Set<OzellikGrubu>().AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct),
        tanimlar = await db.Set<EmlakTanim>().AsNoTracking().OrderBy(x => x.Sira).ThenBy(x => x.Id).ToListAsync(ct),
        yerler = form ? new List<CevreYeri>() : await db.Set<CevreYeri>().AsNoTracking().OrderBy(x => x.Ad).ToListAsync(ct)
    });

    [HttpGet("mesafeler")]
    public async Task<IActionResult> Mesafe([FromQuery] double? lat, [FromQuery] double? lng, CancellationToken ct)
    {
        if (lat is not (>= -90 and <= 90) || lng is not (>= -180 and <= 180))
            return BadRequest(new { message = "Koordinatları kontrol edin." });
        return Ok(await service.Mesafeler(lat.Value, lng.Value, ct));
    }

    private async Task<IActionResult> Save(object value, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return Ok(value); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { message = "Kayıt değişti. Sayfayı yenileyin." }); }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlConnector.MySqlException { Number: 1062 or 1451 or 1452 })
        { return Conflict(new { message = "Aynı kayıt var veya başka bir kayıtla bağlantılı. Listeyi yenileyin." }); }
    }

    [HttpPost("grup")]
    public async Task<IActionResult> Grup(GrupForm form, CancellationToken ct)
    {
        var ad = form.Ad.Trim();
        if (ad.Length < 2) return BadRequest(new { message = "Grup adı en az iki karakter olmalı." });
        var groups = db.Set<OzellikGrubu>();
        OzellikGrubu row;
        if (form.Id is int id)
        {
            var found = await groups.FindAsync([id], ct);
            if (found == null) return NotFound();
            row = found;
        }
        else
        {
            var max = await groups.MaxAsync(x => (int?)x.Id, ct);
            row = new OzellikGrubu { Id = Math.Max(3, max ?? 3) + 1 };
            groups.Add(row);
        }
        row.Ad = ad;
        return await Save(row, ct);
    }
    public record GrupForm(int? Id, [Required, MaxLength(80)] string Ad);

    [HttpPost("tanim")]
    public async Task<IActionResult> Tanim(EmlakTanim item, CancellationToken ct)
    {
        item.Ad = item.Ad.Trim();
        item.Aciklama = item.Aciklama.Trim();
        if (item.Tur is not ("kural" or "hizmet" or "mesafe") || item.Ad.Length < 2 ||
           item.Sira is < 0 or > 99999 || item.Ikon.Length == 0 ||
           item.Adet is < 1 or > 10 || (item.Tur != "mesafe" && !item.Uygun(item.Durum)))
            return BadRequest(new { message = "Ad, tür, durum, sıra veya gösterim sayısını kontrol edin." });
        if (item.Tur == "mesafe") { item.Goster = false; item.Durum = ""; item.Aciklama = ""; }
        if (item.Id == 0) db.Add(item);
        else
        {
            var row = await db.Set<EmlakTanim>().FindAsync([item.Id], ct);
            if (row == null || row.Tur != item.Tur) return NotFound();
            if (!item.Aktif && await WebFiltresi(item.Id,ct))
                return Conflict(new { message="Önce kategori ve özel liste filtrelerinden bu tanımı kaldırın." });
            db.Entry(row).CurrentValues.SetValues(item);
        }
        return await Save(item, ct);
    }

    [HttpPost("yer")]
    public async Task<IActionResult> Yer(YerForm input, CancellationToken ct)
    {
        if (input.Ad.Trim().Length < 2 || input.Latitude is not (>= -90 and <= 90) || input.Longitude is not (>= -180 and <= 180)
            || !await db.Bolgeler.AnyAsync(b => b.Id == input.BolgeId, ct)
            || !await db.Set<EmlakTanim>().AnyAsync(t => t.Id == input.TanimId && t.Tur == "mesafe", ct))
            return BadRequest(new { message = "Yer adı, konumu, türü ve bölgesi gerekli." });
        var row = input.Id == 0 ? new CevreYeri() : await db.Set<CevreYeri>().FindAsync([input.Id], ct);
        if (row == null) return NotFound();
        row.Ad = input.Ad.Trim(); row.TanimId = input.TanimId; row.BolgeId = input.BolgeId;
        row.Latitude = input.Latitude.Value; row.Longitude = input.Longitude.Value; row.Aktif = input.Aktif;
        if (row.Id == 0) db.Add(row);
        return await Save(row, ct);
    }
    public record YerForm(int Id, [Required, MaxLength(120)] string Ad, int BolgeId, int TanimId, double? Latitude, double? Longitude, bool Aktif);

    private async Task<bool> WebFiltresi(int id,CancellationToken ct) =>
        (await db.Set<WebKayit>().AsNoTracking().Where(x=>x.Tur=="kategori" || x.Tur=="liste").ToListAsync(ct))
            .Select(x=>x.Oku().Filtre).Any(f=>f.Kural==id || f.Mesafe==id);

    [HttpDelete("{tur}/{id:int}")]
    public async Task<IActionResult> Delete(string tur, int id, CancellationToken ct)
    {
        object? row;
        switch (tur)
        {
            case "grup":
                if (id <= 3 || await db.EmlakOzellikleri.AnyAsync(o => o.Kategori == id, ct))
                    return Conflict(new { message = "Temel gruplar ve kullanılan gruplar silinemez." });
                row = await db.Set<OzellikGrubu>().FindAsync([id], ct);
                break;
            case "tanim":
                if(await WebFiltresi(id,ct)) return Conflict(new { message="Bu tanım bir web sitesi filtresinde kullanılıyor." });
                if (await db.Set<VillaTercih>().AnyAsync(t => t.TanimId == id, ct) ||
                   await db.Set<CevreYeri>().AnyAsync(y => y.TanimId == id, ct))
                    return Conflict(new { message = "Kullanılan tanımı silmek yerine pasifleştirebilirsiniz." });
                row = await db.Set<EmlakTanim>().FindAsync([id], ct);
                break;
            case "yer": row = await db.Set<CevreYeri>().FindAsync([id], ct); break;
            default: return NotFound();
        }
        if (row == null) return NotFound();
        db.Remove(row);
        return await Save(new { id }, ct);
    }
}
