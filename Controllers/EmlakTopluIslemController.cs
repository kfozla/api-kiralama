using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController, Authorize, Route("api/emlak/toplu-islemler")]

public class EmlakTopluIslemController : ControllerBase
{
    private readonly EmlakTopluFiyatService _fiyatService;
    private readonly EmlakTopluDuzenlemeService _duzenlemeService;
    private readonly EmlakTopluTakvimService _takvimService;

    public EmlakTopluIslemController(EmlakTopluFiyatService fiyat, EmlakTopluDuzenlemeService duzenleme, EmlakTopluTakvimService takvim)
    {
        _fiyatService = fiyat;
        _duzenlemeService = duzenleme;
        _takvimService = takvim;
    }

    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (ArgumentException e)
        {
            return BadRequest(new
            {
                message = e.Message
            });
        }
        catch (InvalidOperationException e)
        {
            return Conflict(new
            {
                message = e.Message
            });
        }
    }

    [HttpPost("fiyat/onizleme")]
    public Task<IActionResult> FiyatPreview(TopluFiyatRequest r, CancellationToken ct) => Run(() => _fiyatService.PreviewAsync(r, ct));

    [HttpPost("fiyat/uygula")]
    public Task<IActionResult> FiyatApply(TopluFiyatRequest r, CancellationToken ct) => Run(() => _fiyatService.ApplyAsync(r, ct));

    [HttpPost("duzenle/onizleme")]
    public Task<IActionResult> DuzenlePreview(TopluDuzenlemeRequest r, CancellationToken ct) => Run(() => _duzenlemeService.PreviewAsync(r, ct));

    [HttpPost("duzenle/uygula")]
    public Task<IActionResult> DuzenleApply(TopluDuzenlemeRequest r, CancellationToken ct) => Run(() => _duzenlemeService.ApplyAsync(r, ct));

    [HttpPost("takvim/onizleme")]
    public Task<IActionResult> TakvimPreview(TopluTakvimRequest r, CancellationToken ct) => Run(() => _takvimService.PreviewAsync(r, ct));

    [HttpPost("takvim/uygula")]
    public Task<IActionResult> TakvimApply(TopluTakvimRequest r, CancellationToken ct) => Run(() => _takvimService.ApplyAsync(r, ct));
}
