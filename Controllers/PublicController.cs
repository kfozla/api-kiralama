using System.ComponentModel.DataAnnotations;
using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;

namespace api_kiralama.Controllers;

[ApiController, AllowAnonymous, Route("api/public"), EnableRateLimiting("katalog")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(16384)]
public sealed class PublicController(MusteriKatalog site) : ControllerBase, IAsyncActionFilter
{
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.RouteData.Values["action"]?.ToString() is not (nameof(Site) or nameof(Logo))
            && await site.Bakim(context.HttpContext.RequestAborted))
        {
            context.HttpContext.Response.Headers.RetryAfter = "300";
            context.Result = StatusCode(503, new { kod = "Bakim", message = "Site bakımda." });
            return;
        }
        var result = await next();
        if (result.Exception is SiteHatasi e)
        {
            result.ExceptionHandled = true;
            result.Result = StatusCode(e.Http, new { e.Kod, message = e.Message, e.Alternatifler });
        }
    }

    [HttpGet("site")] public Task<object> Site(CancellationToken ct) => site.Site(ct);
    [HttpGet("logo")]
    public async Task<IActionResult> Logo([FromServices] IsletmeAyarlariService ayarlar)
    {
        if (!await site.LogoVar(HttpContext.RequestAborted)) return NotFound();
        var logo = await ayarlar.GetFileAsync(true);
        return logo == null ? NotFound() : File(logo.Value.Data, logo.Value.ContentType);
    }

    [HttpGet("menuler")] public Task<object> Menuler(CancellationToken ct) => site.Menuler(ct);
    [HttpGet("anasayfa")] public Task<object> Ana(CancellationToken ct, string ekran = "hepsi") => site.Anasayfa(ekran, ct);
    [HttpGet("sss")] public Task<object[]> Sorular(CancellationToken ct) => site.Sss(ct);
    [HttpGet("filtreler")] public Task<object> Filtreler(CancellationToken ct) => site.Filtreler(ct);
    [HttpGet("arama-onerileri")]
    public Task<object> Oneriler([Required, MinLength(2), MaxLength(80)] string ara, CancellationToken ct)
        => site.Oneriler(ara, ct);

    [HttpGet("villalar")] public Task<object> Villalar([FromQuery] VillaSorgu q, CancellationToken ct) => site.Ara(q, ct);
    [HttpGet("villalar/{slug}")] public Task<object> Villa([MaxLength(160)] string slug, CancellationToken ct) => site.Villa(slug, ct);
    [HttpGet("takvim/{id:int}")]
    public Task<object> Takvim(int id, DateOnly? giris, DateOnly? cikis, CancellationToken ct) => site.Takvim(id, giris, cikis, ct);
    [HttpPost("fiyat-hesapla")]
    public Task<MusteriFiyati> Fiyat([FromBody] KonaklamaSorgu q, CancellationToken ct) => site.Hesapla(q, ct);

    [HttpGet("yorumlar")]
    public Task<object> Yorumlar(int? villaId, CancellationToken ct, [Range(1, 100000)] int sayfa = 1, [Range(1, 48)] int adet = 10)
        => site.Yorumlar(villaId, sayfa, adet, ct);

    [HttpGet("kategoriler")] public Task<object[]> Kategoriler(CancellationToken ct) => site.Sayfalar("kategori", ct);
    [HttpGet("bolgeler")] public Task<object[]> Bolgeler(CancellationToken ct) => site.Sayfalar("bolge", ct);
    [HttpGet("listeler")] public Task<object[]> Listeler(CancellationToken ct) => site.Sayfalar("liste", ct);
    [HttpGet("blog")] public Task<object[]> Blog(CancellationToken ct) => site.Sayfalar("blog", ct);
    [HttpGet("sayfalar")] public Task<object[]> Sayfalar(CancellationToken ct) => site.Sayfalar("sayfa", ct);
    [HttpGet("kategoriler/{slug}")] public Task<object> Kategori(string slug, CancellationToken ct) => site.Sayfa("kategori", slug, ct);
    [HttpGet("bolgeler/{slug}")] public Task<object> Bolge(string slug, CancellationToken ct) => site.Sayfa("bolge", slug, ct);
    [HttpGet("listeler/{slug}")] public Task<object> Liste(string slug, CancellationToken ct) => site.Sayfa("liste", slug, ct);
    [HttpGet("blog/{slug}")] public Task<object> Yazi(string slug, CancellationToken ct) => site.Sayfa("blog", slug, ct);
    [HttpGet("sayfalar/{slug}")] public Task<object> Sayfa(string slug, CancellationToken ct) => site.Sayfa("sayfa", slug, ct);

    [HttpGet("sitemap")] public Task<object> Sitemap(CancellationToken ct) => site.Sitemap(ct);
    [HttpGet("yonlendirmeler")]
    public Task<object> Yonlendirmeler([MaxLength(160)] string? slug, CancellationToken ct) => site.Yonlendirmeler(slug, ct);

    [HttpPost("rezervasyon-talebi"), EnableRateLimiting("site-form")]
    public async Task<IActionResult> Gonder([FromBody] TalepGirdi f, [FromServices] TalepService service, CancellationToken ct)
    {
        var kod = await service.Gonder(f, ct);
        return Ok(new { kod, message = "Talebiniz alındı. Rezervasyonunuz acente onayından sonra kesinleşir." });
    }

    [HttpPost("iletisim"), EnableRateLimiting("site-form")]
    public async Task<IActionResult> Iletisim([FromBody] IletisimGirdi f, [FromServices] TalepService service, CancellationToken ct)
    {
        await service.Iletisim(f, ct);
        return Ok(new { message = "Mesajınız alındı." });
    }
}
