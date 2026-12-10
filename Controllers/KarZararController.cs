using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/muhasebe/kar-zarar")]
public sealed class KarZararController : ControllerBase
{
    private readonly KarZararService _service;

    public KarZararController(KarZararService service)
    {
        _service = service;
    }

    // GET /api/muhasebe/kar-zarar?yil=2026&ay=12
    [HttpGet]
    public async Task<IActionResult> Monthly(
        [FromQuery] int? yil,
        [FromQuery] int? ay,
        CancellationToken ct)
    {
        var now = MuhasebeTarihHelper.BuAy();

        var selectedYear = yil ?? now.Year;
        var selectedMonth = ay ?? now.Month;

        if (selectedYear < 1 || selectedYear > 9998 ||
            selectedMonth < 1 || selectedMonth > 12)
        {
            return BadRequest("Geçersiz yıl veya ay.");
        }

        var result = await _service.GetMonthlyAsync(
            selectedYear, selectedMonth, ct);

        return Ok(result);
    }

    // GET /api/muhasebe/kar-zarar/yillik?yil=2026
    [HttpGet("yillik")]
    public async Task<IActionResult> Yearly(
        [FromQuery] int? yil,
        CancellationToken ct)
    {
        var year = yil ?? MuhasebeTarihHelper.BuAy().Year;

        if (year < 1 || year > 9998)
            return BadRequest("Geçersiz yıl.");

        var result = await _service.GetYearlyAsync(
            year, ct);

        return Ok(result);
    }
}