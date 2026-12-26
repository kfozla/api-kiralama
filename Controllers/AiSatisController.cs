using api_kiralama.Services.YapayZeka;
using System.Security.Cryptography;
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services.AiSatis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ServiceFilter(typeof(AiPanel))]
[ApiController, Authorize, Route("api/ai-satis")]
public sealed class AiSatisController(
    AppDbContext db, SatisAyarServisi settings, SatisMotoru motor,
    IDataProtectionProvider protection, INiyetOkuyucu ai) : ControllerBase
{
    [HttpGet("ayarlar")]
    public async Task<IActionResult> Ayarlar(CancellationToken ct)
    {
        var (ayar, degisim) = await settings.Oku(ct);
        return Ok(new { ayar, degisim, settings.Acik, settings.Canli, settings.ModelHazir, settings.LinkHazir });
    }

    [HttpPut("ayarlar"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> Kaydet(SatisAyarlari ayar, CancellationToken ct)
    {
        if (ayar.WhatsApp == "Otomatik" || ayar.Instagram == "Otomatik")
        {
            if (!settings.Canli || !settings.Acik || !settings.ModelHazir)
                return BadRequest("Otomatik mod için Yapay Zekâ Ayarları sayfasında asistanı, canlı gönderimi ve modeli doğrulayın.");
            if (ayar.LinkPaylas && !settings.LinkHazir)
                return BadRequest("Geçerli HTTPS müşteri sitesi gereklidir.");
        }
        var row = await db.Set<AiSatisAyar>().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (row == null)
        {
            row = new AiSatisAyar { Id = 1 };
            db.Add(row);
        }
        row.Ayarlar = JsonSerializer.Serialize(ayar);
        row.DegisimUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(ayar);
    }

    // Oturum test amaçlı, süreli ve imzalı. Kalıcı konuşma ya da teklif üretilmez.
    [HttpPost("test"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> Test(Deneme input, CancellationToken ct)
    {
        if (input.Kanal is not ("wa" or "ig")) return BadRequest("wa veya ig bekleniyor.");
        var protector = protection.CreateProtector("AiSatis.Test.v1", input.Kanal,
            User.Identity?.Name ?? "admin").ToTimeLimitedDataProtector();
        var h = new Hafiza();
        try
        {
            if (!string.IsNullOrEmpty(input.Oturum))
                h = JsonSerializer.Deserialize<Hafiza>(protector.Unprotect(input.Oturum))!;
        }
        catch (CryptographicException) { return BadRequest("Test oturumu geçersiz veya süresi dolmuş."); }
        var (ayar, _) = await settings.Oku(ct);
        ayar.RezervasyonAc = true;
        Yanit cevap;
        try
        {
            cevap = await motor.Isle(h, input.Mesaj.Trim(), input.Kanal == "wa" ? "905550000000" : null, ayar, ct);
        }
        catch (AiLimitHatasi ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return StatusCode(502, new { message = "Model veya portföy kontrolü tamamlanamadı.",
                tur = ex.GetType().Name, durum = (ex as HttpRequestException)?.StatusCode });
        }
        h.TestGecmisi.Add(new Satir(true, input.Mesaj.Trim()));
        h.TestGecmisi.Add(new Satir(false, cevap.Metin));
        h.TestGecmisi = SohbetGecmisi.Modele(h.TestGecmisi).ToList();
        var bitti = cevap.Kaydet || cevap.Devir != null;
        return Ok(new
        {
            test = true,
            yanit = cevap.Kaydet ? "Simülasyon başarılı. Canlı modda bekleyen talep açılırdı." : cevap.Metin,
            teklifOnizleme = cevap.Link, rezervasyonOnizleme = cevap.Kaydet, cevap.Devir,
            asama = cevap.Kaydet ? "Beklemede" : cevap.Devir != null ? "Personel" : h.Asama,
            h.Giris, h.Cikis, h.Kisi, h.Secenekler, ai.Token,
            oturum = bitti ? null : protector.Protect(JsonSerializer.Serialize(h), TimeSpan.FromMinutes(20))
        });
    }

    [HttpGet("sohbet/{kanal}/{id:long}")]
    public async Task<IActionResult> Sohbet(string kanal, long id, CancellationToken ct)
    {
        if (kanal is not ("wa" or "ig") || id <= 0) return BadRequest();
        var k = new Kanal(kanal == "wa", id);
        if (await k.Alici(db, ct) == null) return NotFound();
        var s = await db.Set<AiSohbet>().AsNoTracking().SingleOrDefaultAsync(x => x.Anahtar == k.Key, ct);
        bool personel = await k.PersonelYazdi(db, s?.DevirUtc, ct);
        var h = JsonSerializer.Deserialize<Hafiza>(s?.Bellek ?? "{}")!;
        var gecmis = await k.Isler(db).OrderByDescending(g => g.Id).Take(25)
            .Select(g => new { g.Id, g.Durum, g.OlusturmaUtc, g.CevapId, g.Hata, g.TeklifId, g.RezervasyonId })
            .ToListAsync(ct);
        var (ayar, _) = await settings.Oku(ct);
        return Ok(new
        {
            k.Key, izinli = settings.Izinli(k.Key), mod = ayar.Mod(k.Wa),
            manuel = personel || s?.Manuel == true, sebep = personel ? "Personel yazdı" : s?.Sebep,
            oneri = personel ? null : s?.Oneri, h.Asama, h.Giris, h.Cikis, h.Kisi, h.Butce,
            h.BolgeId, h.OzellikIds, h.Secim, h.Secenekler, h.KayitId, gecmis
        });
    }

    [HttpPut("sohbet/{kanal}/{id:long}/devir")]
    public async Task<IActionResult> Devir(string kanal, long id, DevirIstegi istek, CancellationToken ct)
    {
        if (kanal is not ("wa" or "ig") || id <= 0) return BadRequest();
        var k = new Kanal(kanal == "wa", id);
        if (await k.Alici(db, ct) == null) return NotFound();
        var s = await db.Set<AiSohbet>().SingleOrDefaultAsync(x => x.Anahtar == k.Key, ct);
        if (s == null)
        {
            s = new AiSohbet { Anahtar = k.Key };
            db.Add(s);
        }
        s.Manuel = istek.Manuel!.Value;
        s.Sebep = s.Manuel ? "Personel devraldı" : null;
        s.Surum = Guid.NewGuid();
        s.Bellek = Hafiza.DevirBellek(s);
        s.GuncellemeUtc = DateTime.UtcNow;
        s.DevirUtc = s.GuncellemeUtc;
        s.Oneri = null;
        await db.SaveChangesAsync(ct);
        return Ok(new { k.Key, s.Manuel });
    }

    [HttpGet("ozet"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> Ozet(CancellationToken ct, [FromQuery] int gun = 7)
    {
        var basla = DateTime.UtcNow.AddDays(-Math.Clamp(gun, 1, 90));
        var q = db.Set<AiGorev>().Where(g => g.OlusturmaUtc >= basla && g.Durum != "Personel");
        return Ok(new
        {
            basla,
            teklifler = await q.CountAsync(x => x.TeklifId != null, ct),
            talepler = await q.CountAsync(x => x.RezervasyonId != null, ct),
            token = await q.SumAsync(x => (long)x.Token, ct),
            durumlar = await q.GroupBy(x => x.Durum).Select(g => new { durum = g.Key, adet = g.Count() }).ToListAsync(ct)
        });
    }
}
