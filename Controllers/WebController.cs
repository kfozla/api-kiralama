using Amazon.S3;
using Amazon.S3.Model;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using api_kiralama.Services.Seo;
using api_kiralama.Services.YapayZeka;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController, Authorize, Route("api/web")]
public sealed class WebController(AppDbContext db, WebService web) : ControllerBase
{
    async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try { return Ok(await action()); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { message = "Bu kayıt değişmiş. Yenileyip tekrar deneyin." }); }
        catch (DbUpdateException) { return Conflict(new { message = "Kayıt çakıştı. Bağlantıları ve adresi kontrol edip yenileyin." }); }
    }

    [HttpGet("katalog")]
    public async Task<IActionResult> Katalog(CancellationToken ct)
    {
        var bolgeler = await db.Bolgeler.AsNoTracking().OrderBy(x => x.Ad).ToListAsync(ct);
        var ozellikler = await db.EmlakOzellikleri.OrderBy(x => x.OzellikAdi).Select(x => new { x.Id, ad = x.OzellikAdi }).ToListAsync(ct);
        var tanimlar = await db.Set<EmlakTanim>().Where(x => x.Aktif).OrderBy(x => x.Sira).Select(x => new { x.Id, x.Tur, x.Ad }).ToListAsync(ct);
        var isletme = await db.IsletmeAyarlari.OrderBy(x => x.Id).Select(x => new { x.IsletmeAdi, x.Telefon, x.Adres, x.Email, x.WebSitesi, x.TursabUyeligiVar, x.TursabBelgeNo }).FirstOrDefaultAsync(ct);
        var site = (await web.Liste("ayar", ct)).FirstOrDefault();
        var villalar = await db.Emlaklar.AsNoTracking().Where(x => !x.IsDeleted).OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Id, ad = x.EmlakAdı, x.BolgeId, x.Kapasite, x.Yayinda, slug = x.SeoKaydi!.Slug }).ToListAsync(ct);
        var sayfalar = (await db.Set<WebKayit>().AsNoTracking().Where(x => WebService.Sayfalar.Contains(x.Tur)).ToListAsync(ct))
            .Select(x => { var f = x.Oku(); return new { x.Id, x.Tur, f.Ad, f.Seo.Slug, f.Aktif, f.Sira, f.Anasayfa, f.Menu, x.BolgeId, f.Kapak }; }).OrderBy(x => x.Sira);
        var havuzlar = await db.Emlaklar.Where(x => !x.IsDeleted).SelectMany(x => x.HavuzBilgileri!).Select(x => x.HavuzTipi).Distinct().ToListAsync(ct);
        return Ok(new { bolgeler, ozellikler, tanimlar, isletme, site, villalar, sayfalar, havuzlar });
    }

    [HttpGet("{tur}")]
    public async Task<IActionResult> Liste(string tur, CancellationToken ct)
    {
        if (!WebService.Gecerli(tur)) return NotFound();
        var data = await web.Liste(tur, ct);
        var adet = new Dictionary<int, int>();
        if (tur is "kategori" or "liste" or "bolge")
        {
            var e = await WebEslesme.Kur(db, ct);
            var vs = await WebEslesme.Oku(db, ct);
            var k = tur == "liste" ? e.Kategoriler(await web.Liste("kategori", ct), vs) : null;
            foreach (var f in data) adet[f.Id] = e.Sec(f, vs, k).Count(x => x.Dahil);
        }
        return Ok(new { data, adet });
    }

    [HttpPost("eslesme/{tur}")]
    public async Task<IActionResult> Eslesme(string tur, WebForm f, CancellationToken ct)
    {
        if (tur is not ("kategori" or "liste" or "bolge") || f.Uyeler.DistinctBy(x => x.Id).Count() != f.Uyeler.Count) return BadRequest();
        var e = await WebEslesme.Kur(db, ct);
        var vs = await WebEslesme.Oku(db, ct);
        var k = tur == "liste" ? e.Kategoriler(await web.Liste("kategori", ct), vs) : null;
        return Ok(e.Sec(f, vs, k));
    }

    [HttpPost("villa-kategorileri")]
    public async Task<IActionResult> Kategoriler(VillaOlcut v, CancellationToken ct)
    {
        var e = await WebEslesme.Kur(db, ct);
        if (v.Varsayilan && v.Id == 0)
            v = v with
            {
                Kurallar = await db.Set<EmlakTanim>().Where(x => x.Aktif && x.Goster && x.Tur == "kural")
                .Select(x => new KuralOlcut(x.Id, x.Durum)).ToArrayAsync(ct)
            };
        var rows = await web.Liste("kategori", ct);
        return Ok(rows.Select(f =>
        {
            var s = e.Sec(f, [v]).Single();
            return new { f.Id, f.Ad, f.Aktif, f.Surum, f.Filtre.Mod, s.Otomatik, s.Dahil, durum = f.Uyeler.FirstOrDefault(x => x.Id == v.Id)?.Durum ?? "oto" };
        }));
    }

    [HttpPost("{tur}")]
    public Task<IActionResult> Kaydet(string tur, WebForm f, CancellationToken ct) => Run(async () => await web.Kaydet(tur, f, ct));

    [HttpDelete("{tur}/{id:int}")]
    public Task<IActionResult> Sil(string tur, int id, [FromQuery] Guid surum, CancellationToken ct) =>
        Run(async () => { await web.Sil(tur, id, surum, ct); return new { ok = true }; });

    [HttpGet("adresler")]
    public async Task<IActionResult> Adresler(CancellationToken ct) =>
        Ok(await db.Set<SeoAdres>().AsNoTracking().OrderBy(x => x.Slug).ToListAsync(ct));

    public record Yon(string Slug, string Hedef);
    [HttpPost("yonlendir")]
    public Task<IActionResult> Yonlendir(Yon y, CancellationToken ct) => Run(async () =>
    {
        var slug = SeoService.Normalize(y.Slug);
        var table = db.Set<SeoAdres>();
        if (slug.Length is < 1 or > 160 || SeoService.Ayrilmis(slug) || await table.AnyAsync(x => x.Slug == slug, ct))
            throw new ArgumentException("Kaynak adres kullanımda veya geçersiz.");
        var target = await table.SingleOrDefaultAsync(x => x.Slug == y.Hedef, ct);
        if (target == null || (target.WebId is int id && !await db.Set<WebKayit>().AnyAsync(x => x.Id == id && x.Tur != "arsiv", ct))
            || (target.EmlakId is int vid && !await db.Emlaklar.AnyAsync(v => v.Id == vid && !v.IsDeleted, ct)))
            throw new ArgumentException("Hedef bulunamadı.");
        table.Add(new SeoAdres { Slug = slug, EmlakId = target.EmlakId, WebId = target.WebId, Elle = true });
        await db.SaveChangesAsync(ct);
        return new { ok = true };
    });

    [HttpDelete("yonlendir/{slug}")]
    public Task<IActionResult> Kaldir(string slug, CancellationToken ct) => Run(async () =>
    {
        var a = await db.Set<SeoAdres>().SingleOrDefaultAsync(x => x.Slug == slug && x.Elle, ct);
        if (a == null || a.EmlakId != null && await db.Set<EmlakSeo>().AnyAsync(x => x.Slug == slug, ct))
            throw new ArgumentException("Geçmiş veya güncel adres kaldırılamaz.");
        db.Remove(a); await db.SaveChangesAsync(ct); return new { ok = true };
    });

    [HttpPost("seo-oneri/{tur}")]
    public async Task<IActionResult> Oneri(string tur, WebForm form, [FromServices] SeoAi ai, CancellationToken ct)
    {
        if (!WebService.Sayfalar.Contains(tur)) return BadRequest();
        try { return Ok(await ai.Web(tur, form, ct)); }
        catch (AiLimitHatasi e) { return BadRequest(new { message = e.Message }); }
        catch (ArgumentException e) { return BadRequest(new { message = e.Message }); }
        catch (Exception) when (!ct.IsCancellationRequested) { return StatusCode(502, new { message = "SEO önerisi alınamadı. Kaydınız değişmedi." }); }
    }

    [HttpPost("gorseller")]
    public Task<IActionResult> Gorseller(string[] keys, [FromServices] EmlakFotografS3Service photos) => Run(() =>
    {
        if (keys.Length > 100) throw new ArgumentException("En fazla 100 görsel seçin.");
        foreach (var key in keys) WebService.Resim(key);
        return Task.FromResult<object>(keys.Distinct().ToDictionary(x => x, x => photos.GetMediumUrl(x)));
    });

    [HttpPost("yukle"), RequestSizeLimit(11 * 1024 * 1024)]
    public Task<IActionResult> Yukle(IFormFile file, [FromServices] IAmazonS3 s3, [FromServices] IConfiguration config, CancellationToken ct) => Run(async () =>
    {
        if (file.Length is < 1 or > 10485760) throw new ArgumentException("Görsel en fazla 10 MB olmalı.");
        var set = await EmlakFotografOptimizer.CreateAsync(file);
        var bucket = config["AWS:S3:BucketName"];
        var root = $"emlaklar/site/v1/{Guid.NewGuid():N}/";
        var keys = new List<string>();
        try
        {
            foreach (var (name, bytes) in new[] { ("large", set.Large), ("medium", set.Medium), ("thumb", set.Thumb) })
            {
                var key = root + name + ".webp";
                using var stream = new MemoryStream(bytes);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = stream, ContentType = "image/webp" }, ct);
                keys.Add(key);
            }
        }
        catch
        {
            foreach (var key in keys) try { await s3.DeleteObjectAsync(bucket, key, CancellationToken.None); } catch { }
            throw;
        }
        return new { key = keys[0] };
    });

    [HttpPost("vitrin")]
    public async Task<IActionResult> Vitrin(WebParca p, [FromServices] EmlakService emlak, CancellationToken ct)
    {
        if (p.Tip == "sss") return Ok(await db.SikcaSorulanSorular.Where(x => x.AktifMi).OrderBy(x => x.Sira)
            .Select(x => new { ad = x.Soru }).Take(p.Adet).ToListAsync(ct));
        if (p.Tip is "kategoriler" or "bolgeler" or "yazilar" or "yorumlar")
        {
            var tur = p.Tip switch { "kategoriler" => "kategori", "bolgeler" => "bolge", "yazilar" => "blog", _ => "yorum" };
            var data = (await web.Liste(tur, ct)).Where(x => x.Aktif);
            if (tur is "bolge" or "kategori") data = data.Where(x => x.Anasayfa);
            if (tur is "blog" or "yorum") data = data.OrderByDescending(x => x.Tarih).ThenByDescending(x => x.Id);
            return Ok(data.Take(p.Adet).Select(x => new { x.Ad, x.Kapak, x.Ozet }));
        }
        var items = await db.Emlaklar.AsNoTracking().Where(x => x.Yayinda && !x.IsDeleted)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Select(x => new { x.Id, ad = x.EmlakAdı }).ToListAsync(ct);
        var index = items.ToDictionary(x => x.Id);
        IEnumerable<int> ids = items.Select(x => x.Id);
        switch (p.Tip)
        {
            case "manuel": ids = p.Villalar; break;
            case "kategori":
            case "liste":
            case "bolge":
                var f = (await web.Liste(p.Tip, ct)).SingleOrDefault(x => x.Id == p.Hedef && x.Aktif);
                if (f == null) return Ok(Array.Empty<object>());
                var e = await WebEslesme.Kur(db, ct);
                var vs = await WebEslesme.Oku(db, ct);
                var cats = p.Tip == "liste" ? e.Kategoriler(await web.Liste("kategori", ct), vs) : null;
                ids = e.Sec(f, vs, cats).Where(x => x.Dahil).Select(x => x.Id);
                break;
            case "indirim":
                var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
                ids = await db.EmlakIndirimleri.Where(x => x.BitisTarihi > today && x.IndirimYuzdesi > 0)
                    .OrderBy(x => x.BaslangicTarihi).Select(x => x.EmlakId).ToListAsync(ct);
                break;
            case "firsat":
                var matches = new List<int>();
                for (int i = 1; matches.Count < p.Adet; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var gaps = await emlak.GetKisaKonaklamaFirsatlariAsync(new() { PageSize = 100, Page = i });
                    matches.AddRange(gaps.Items.Where(x => index.ContainsKey(x.Id)).Select(x => x.Id));
                    if (i >= gaps.TotalPages) break;
                }
                ids = matches; break;
            case "son": break;
            default: return BadRequest();
        }
        return Ok(ids.Distinct().Where(index.ContainsKey).Take(p.Adet).Select(id => index[id]));
    }
}
