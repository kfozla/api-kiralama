using api_kiralama.Services.YapayZeka;
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Services.VillaOtomasyon;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ServiceFilter(typeof(AiPanel))]
[ApiController]
[Authorize]
[Route("api/villa-otomasyon")]
public class VillaOtomasyonController : ControllerBase
{
    private readonly VillaAiAnalizService _ai;
    private readonly VillaOtomasyonService _service;
    private readonly VillaDriveService _drive;
    private readonly VillaDriveKuyruk _queue;
    private readonly AppDbContext _context;
    private readonly ILogger<VillaOtomasyonController> _logger;

    public VillaOtomasyonController(
        VillaAiAnalizService ai, VillaOtomasyonService service,
        VillaDriveService drive, VillaDriveKuyruk queue,
        AppDbContext context, ILogger<VillaOtomasyonController> logger)
    {
        _ai = ai;
        _service = service;
        _drive = drive;
        _queue = queue;
        _context = context;
        _logger = logger;
    }

    private async Task<IActionResult> RunAsync(Func<Task<object>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(new { message = "Kayıt bulunamadı." }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (HttpRequestException)
        {
            return StatusCode(502, new { message = "Dış kaynak bağlantısı başarısız." });
        }
        catch (JsonException)
        {
            return UnprocessableEntity(new { message = "Dış kaynaktan beklenen veri alınamadı." });
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(504, new { message = "Dış kaynak zaman aşımına uğradı." });
        }
        catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // API anahtarları veya kaynak bağlantıları loglanmaz.
            _logger.LogError("Villa otomasyon hatası: {Type}", ex.GetType().Name);
            return StatusCode(500, new { message = "Otomasyon işlemi tamamlanamadı." });
        }
    }

    [EnableRateLimiting("villa-ai")]
    [HttpPost("web/analiz")]
    public Task<IActionResult> Analyze(VillaWebAnalizRequest request, CancellationToken ct)
        => RunAsync(async () => await _ai.AnalyzeAsync(request, ct));

    [HttpPost("emlak")]
    public Task<IActionResult> Create(VillaOtomasyonOlusturRequest request, CancellationToken ct)
        => RunAsync(async () => await _service.CreateAsync(request, ct));

    [HttpGet("emlak/{id:int}/kaynaklar")]
    public Task<IActionResult> Sources(int id, CancellationToken ct)
        => RunAsync(() => _service.SourcesAsync(id, ct));

    [HttpPost("emlak/{id:int}/fiyat/onizleme")]
    public Task<IActionResult> PreviewPrices(int id, VillaFiyatAktarRequest request, CancellationToken ct)
        => RunAsync(() => _service.PreviewPricesAsync(id, request, ct));

    [HttpPost("emlak/{id:int}/fiyat/uygula")]
    public Task<IActionResult> ApplyPrices(int id, VillaFiyatAktarRequest request, CancellationToken ct)
        => RunAsync(() => _service.ApplyPricesAsync(id, request, ct));

    [HttpPost("emlak/{id:int}/bloke/onizleme")]
    public Task<IActionResult> PreviewBlocks(int id, VillaBlokeAktarRequest request, CancellationToken ct)
        => RunAsync(() => _service.PreviewBlocksAsync(id, request, ct));

    [HttpPost("emlak/{id:int}/bloke/uygula")]
    public Task<IActionResult> ApplyBlocks(int id, VillaBlokeAktarRequest request, CancellationToken ct)
        => RunAsync(() => _service.ApplyBlocksAsync(id, request, ct));

    [HttpPost("drive/onizleme")]
    public Task<IActionResult> DrivePreview(VillaDriveRequest request, CancellationToken ct)
        => RunAsync(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var items = await _drive.ListAsync(request.DriveUrl, timeout.Token);
            return new { dosyalar = items.Select(x => x.File), toplam = items.Count };
        });

    [HttpPost("emlak/{id:int}/drive/aktar")]
    public Task<IActionResult> DriveApply(int id, VillaDriveAktarRequest request, CancellationToken ct)
        => RunAsync(async () =>
        {
            if (!await _context.Emlaklar.AnyAsync(e => e.Id == id && !e.IsDeleted, ct))
                throw new KeyNotFoundException();

            VillaDriveService.Folder(request.DriveUrl);
            if (request.DosyaIds == null || request.DosyaIds.Count is < 1 or > 99 ||
                request.DosyaIds.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("1–99 fotoğraf seçin.");

            return _queue.Add(id, request);
        });

    [HttpGet("drive/is/{id:guid}")]
    public IActionResult Job(Guid id)
    {
        var state = _queue.Get(id);
        return state == null ? NotFound() : Ok(state);
    }
}
