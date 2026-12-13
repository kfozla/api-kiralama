using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class EmlakIndirimController : ControllerBase
{
    private readonly EmlakIndirimService _service;
    public EmlakIndirimController(EmlakIndirimService service) => _service = service;

    [HttpGet("emlak/{emlakId:int}")]
    public async Task<IActionResult> GetByEmlak(int emlakId) =>
        Ok(await _service.GetByEmlakIdAsync(emlakId));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var item = await _service.GetByIdAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Add([FromBody] EmlakIndirimRequest request)
    {
        try
        {
            var item = await _service.AddAsync(request);
            return CreatedAtAction(nameof(GetById), new { id = item.Id }, item);
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] EmlakIndirimRequest request)
    {
        try
        {
            return await _service.UpdateAsync(id, request) ? NoContent() : NotFound();
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id) =>
        await _service.DeleteAsync(id) ? NoContent() : NotFound();
    
    [HttpGet("aktif")]
    public async Task<IActionResult> GetActive(
        [FromQuery] AktifEmlakIndirimRequest request)
    {
        try
        {
            var result = await _service.GetActivePagedAsync(request);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}