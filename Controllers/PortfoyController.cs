using api_kiralama.DTOs;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/portfoy")]
public sealed class PortfoyController : ControllerBase
{
    private readonly PortfoyExcelService _service;
    public PortfoyController(PortfoyExcelService service) => _service = service;

    [HttpGet("saglik")]
    public async Task<IActionResult> Health(CancellationToken ct)
        => Ok(await _service.HealthAsync(ct));

    [HttpGet("emlaklar")]
    public async Task<IActionResult> List([FromQuery] string? ara, [FromQuery] int sayfa = 1,
        [FromQuery] int sayfaBoyutu = 20, CancellationToken ct = default)
        => Ok(await _service.ListAsync(ara,sayfa,sayfaBoyutu,ct));

    [HttpPost("export")]
    public async Task<IActionResult> Export([FromBody] PortfoyExportRequest? request,
        CancellationToken ct)
    {
        // If an explicit list was sent empty, do not accidentally export everything.
        if(request?.EmlakIds is {Count:0})return BadRequest(new{message="Villa secimi bos."});
        var bytes=await _service.ExportAsync(request?.EmlakIds,ct);
        return File(bytes,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Goksoft_Portfoy_{DateTime.UtcNow:yyyyMMdd_HHmmss}.xlsx");
    }

    [HttpGet("import/sablon")]
    public IActionResult Template() => File(_service.Template(),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "Goksoft_Portfoy_Sablonu.xlsx");

    [HttpPost("import/onizleme")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Preview(
        IFormFile file,
        CancellationToken ct)
    {
        return Ok(await _service.PreviewAsync(file, ct));
    }

    [HttpPost("import/onayla")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Confirm(
        IFormFile file,
        [FromForm] string sha256,
        CancellationToken ct)
    {
        return Ok(await _service.ConfirmAsync(file, sha256, ct));
    }
}
