using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class EmlakIcalController : ControllerBase
{
    private readonly EmlakIcalService _service;

    public EmlakIcalController(
        EmlakIcalService service)
    {
        _service = service;
    }

    [HttpGet("emlak/{emlakId:int}")]
    public async Task<IActionResult> GetByEmlak(
        int emlakId,
        CancellationToken ct)
    {
        var list = await _service
            .GetByEmlakIdAsync(emlakId, ct);

        return Ok(list);
    }

    [HttpPost]
    public async Task<IActionResult> Add(
        [FromBody] EmlakIcalBaglantiRequest request,
        CancellationToken ct)
    {
        try
        {
            var result = await _service.AddAsync(
                request, ct);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new
            {
                message = ex.Message
            });
        }
    }

    [HttpPost("{baglantiId:int}/sync")]
    public async Task<IActionResult> Sync(
        int baglantiId,
        CancellationToken ct)
    {
        try
        {
            var result = await _service.SyncAsync(
                baglantiId, ct);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
        catch (Exception ex) when (
            ex is FormatException ||
            ex is NotSupportedException ||
            ex is InvalidOperationException ||
            ex is HttpRequestException)
        {
            return UnprocessableEntity(new
            {
                message = ex.Message
            });
        }
    }

    [HttpDelete("{baglantiId:int}")]
    public async Task<IActionResult> Delete(
        int baglantiId,
        CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(
            baglantiId, ct);

        return deleted
            ? NoContent()
            : NotFound();
    }
}