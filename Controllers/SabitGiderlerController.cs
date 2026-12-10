
using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/muhasebe/sabit-giderler")]
public sealed class SabitGiderlerController : ControllerBase
{
    private readonly SabitGiderService _service;

    public SabitGiderlerController(
        SabitGiderService service)
    {
        _service = service;
    }

    // GET /api/muhasebe/sabit-giderler
    [HttpGet]
    public async Task<IActionResult> GetAll(
        CancellationToken ct)
    {
        return Ok(await _service.GetAllAsync(ct));
    }

    // GET /api/muhasebe/sabit-giderler/1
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

    // POST /api/muhasebe/sabit-giderler
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] SabitGiderCreateRequest request,
        CancellationToken ct)
    {
        if (request.BaslangicAyi == default ||
            string.IsNullOrWhiteSpace(request.Ad) ||
            string.IsNullOrWhiteSpace(request.Kategori) ||
            request.Tutar <= 0)
        {
            return BadRequest("Geçersiz sabit gider.");
        }

        var result = await _service.CreateAsync(
            request, ct);

        return CreatedAtAction(
            nameof(Get),
            new { id = result.Id },
            result);
    }

    // PUT /api/muhasebe/sabit-giderler/1
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id,
        [FromBody] SabitGiderUpdateRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Ad) ||
            string.IsNullOrWhiteSpace(request.Kategori))
        {
            return BadRequest("Geçersiz sabit gider.");
        }

        var result = await _service.UpdateAsync(
            id, request, ct);

        return result == null
            ? NotFound()
            : Ok(result);
    }

    // PUT /api/muhasebe/sabit-giderler/1/tutar
    [HttpPut("{id:int}/tutar")]
    public async Task<IActionResult> UpdateAmount(
        int id,
        [FromBody] SabitGiderTutarUpdateRequest request,
        CancellationToken ct)
    {
        if (request.Tutar <= 0)
            return BadRequest("Tutar sıfırdan büyük olmalı.");

        try
        {
            var result = await _service.UpdateAmountAsync(
                id, request.Tutar, ct);

            return result == null
                ? NotFound()
                : Ok(new
                {
                    message = "Yeni tutar sonraki aktif aydan itibaren geçerli.",
                    account = result
                });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    
// DELETE /api/muhasebe/sabit-giderler/1
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(
        int id,
        CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(id, ct);

        if (!deleted)
            return NotFound(new
            {
                message = "Sabit gider bulunamadı."
            });

        return NoContent();
    }

}
