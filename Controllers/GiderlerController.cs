
using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/muhasebe/giderler")]
public sealed class GiderlerController : ControllerBase
{
    private readonly GiderService _service;

    public GiderlerController(GiderService service)
    {
        _service = service;
    }

    // GET /api/muhasebe/giderler?yil=2026&ay=12
    [HttpGet]
    public async Task<IActionResult> GetList(
        [FromQuery] int? yil,
        [FromQuery] int? ay,
        [FromQuery] int? emlakId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (yil.HasValue && (yil < 1 || yil > 9998))
            return BadRequest("Geçersiz yıl.");

        if (ay.HasValue &&
            (!yil.HasValue || ay < 1 || ay > 12))
            return BadRequest("Ay için geçerli bir yıl gereklidir.");

        if (emlakId.HasValue && emlakId <= 0)
            return BadRequest("Geçersiz emlak ID.");

        if (page < 1 || page > 1000000 ||
            pageSize < 1 || pageSize > 100)
            return BadRequest("Geçersiz sayfalama.");

        var result = await _service.GetListAsync(
            yil, ay, emlakId, page, pageSize, ct);

        return Ok(result);
    }

    // GET /api/muhasebe/giderler/1
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(
        int id,
        CancellationToken ct)
    {
        var result = await _service.GetAsync(id, ct);

        return result == null
            ? NotFound()
            : Ok(result);
    }

    // POST /api/muhasebe/giderler
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] GiderRequest request,
        CancellationToken ct)
    {
        if (request.Tarih == default)
            return BadRequest("Gider tarihi zorunludur.");

        if (string.IsNullOrWhiteSpace(request.Ad) ||
            string.IsNullOrWhiteSpace(request.Kategori) ||
            request.Tutar <= 0)
        {
            return BadRequest("Geçersiz gider bilgileri.");
        }

        try
        {
            var result = await _service.CreateAsync(request, ct);

            return CreatedAtAction(
                nameof(Get),
                new { id = result.Id },
                result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    // PUT /api/muhasebe/giderler/1
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id,
        [FromBody] GiderRequest request,
        CancellationToken ct)
    {
        if (request.Tarih == default ||
            string.IsNullOrWhiteSpace(request.Ad) ||
            string.IsNullOrWhiteSpace(request.Kategori) ||
            request.Tutar <= 0)
        {
            return BadRequest("Geçersiz gider bilgileri.");
        }

        try
        {
            var result = await _service.UpdateAsync(
                id, request, ct);

            return result == null
                ? NotFound()
                : Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    // DELETE /api/muhasebe/giderler/1
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(
        int id,
        CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(id, ct);

        return deleted
            ? NoContent()
            : NotFound();
    }
}
