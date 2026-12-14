using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class RaporController : ControllerBase
{
    private readonly RaporService _rapor;
    private readonly RaporExcelService _excel;

    public RaporController(RaporService rapor, RaporExcelService excel)
    {
        _rapor = rapor;
        _excel = excel;
    }

    [HttpPost("olustur")]
    public async Task<IActionResult> Create([FromBody] RaporOlusturRequest request, CancellationToken ct)
    {
        try
        {
            var result = await _rapor.CreateAsync(request, ct);
            return Ok(new { id = result.Id, rapor = result.Data });
        }
        catch (ArgumentException e) { return BadRequest(new { message = e.Message }); }
    }

    [HttpGet("gecmis")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await _rapor.ListAsync(ct));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var result = await _rapor.GetAsync(id, ct);
        return result == null ? NotFound() : Ok(result);
    }

    [HttpGet("{id:int}/excel")]
    public async Task<IActionResult> Excel(int id, CancellationToken ct)
    {
        var report = await _rapor.GetAsync(id, ct);
        if (report == null) return NotFound();
        var bytes = _excel.Generate(report);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Goksoft_Rapor_{id}.xlsx");
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct) =>
        await _rapor.DeleteAsync(id, ct) ? NoContent() : NotFound();
}