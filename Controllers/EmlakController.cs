using api_kiralama.Models;
using api_kiralama.Dtos;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class EmlakController : ControllerBase
{
    private readonly EmlakService _service;
    private readonly EmlakTakvimService _takvimService;

    public EmlakController(EmlakService service, EmlakTakvimService takvimService)
    {
        _service = service;
        _takvimService = takvimService;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var result = await _service.GetAllAsync();
        return Ok(result);
    }
    [HttpGet("paged")]
    public async Task<IActionResult> GetPaged(
        [FromQuery] EmlakPagedRequest request)
    {
        var result = await _service.GetPagedAsync(request);
        return Ok(result);
    }
    
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? query,
        [FromQuery] int limit = 10)
    {
        var result = await _service.SearchAsync(
            query ?? "",
            limit
        );

        return Ok(result);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var result = await _service.GetByIdAsync(id);

        if (result == null)
            return NotFound("Emlak bulunamadı.");

        return Ok(result);
    }
    [HttpGet("{id:int}/takvim")]
    public async Task<IActionResult> GetTakvim(
        int id,
        [FromQuery] int yil,
        [FromQuery] int ay)
    {
        try
        {
            var result = await _takvimService.GetTakvimAsync(
                id, yil, ay);

            if (result == null)
                return NotFound("Emlak bulunamadı.");

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("filter")]
    public async Task<IActionResult> Filter(
        [FromQuery] int? bolgeId,
        [FromQuery] EmlakTipi? emlakTipi,
        [FromQuery] int? minKapasite,
        [FromQuery] List<int>? ozellikIds)
    {
        var result = await _service.FilterAsync(
            bolgeId, emlakTipi, minKapasite, ozellikIds);

        return Ok(result);
    }

    [HttpPost]
    public async Task<IActionResult> Add(
        [FromBody] EmlakRequest request)
    {
        try
        {
            var result = await _service.AddAsync(request);

            return CreatedAtAction(
                nameof(GetById),
                new { id = result.Id },
                result
            );
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id,
        [FromBody] EmlakRequest request)
    {
        try
        {
            bool updated = await _service.UpdateAsync(id, request);

            if (!updated)
                return NotFound("Emlak bulunamadı.");

            return NoContent();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        bool deleted = await _service.DeleteAsync(id);

        if (!deleted)
            return NotFound("Emlak bulunamadı.");

        return NoContent();
    }
    [HttpPatch("{id:int}/yayin-durumu")]
    [Authorize]
    public async Task<IActionResult> UpdateYayinDurumu(
        int id,
        [FromBody] EmlakYayinDurumuRequest request)
    {
        var result = await _service.UpdateYayinDurumuAsync(id, request.Yayinda);

        if (!result)
            return NotFound(new { message = "Emlak bulunamadı." });

        return Ok(new
        {
            message = request.Yayinda
                ? "Emlak yayına alındı."
                : "Emlak yayından kaldırıldı.",
            yayinda = request.Yayinda
        });
    }
    
    
    [HttpGet("advanced-search")]
    public async Task<IActionResult> AdvancedSearch(
        [FromQuery] AdvancedSearchRequest request)
    {
        if (request.Giris.HasValue != request.Cikis.HasValue)
        {
            return BadRequest(new
            {
                message = "Giriş ve çıkış tarihleri birlikte girilmelidir."
            });
        }

        if (request.Giris.HasValue &&
            request.Cikis!.Value <= request.Giris.Value)
        {
            return BadRequest(new
            {
                message = "Çıkış tarihi giriş tarihinden sonra olmalıdır."
            });
        }

        if (request.MinKapasite is <= 0 ||
            request.MinYatakOdasi is < 0 ||
            request.MinBanyo is < 0 ||
            request.BolgeId is <= 0 ||
            request.OzellikIds?.Any(id => id <= 0) == true)
        {
            return BadRequest(new
            {
                message = "Filtre değerleri geçersiz."
            });
        }
        if (request.KisaKonaklamaGeceleri?.Count > 0)
        {
            if (!request.Giris.HasValue ||
                !request.Cikis.HasValue)
            {
                return BadRequest(new
                {
                    message = "Boşluk araması için tarih aralığı zorunludur."
                });
            }

            var nights = request.KisaKonaklamaGeceleri;

            if (nights.Any(x => x < 2 || x > 4))
            {
                return BadRequest(new
                {
                    message = "Yalnızca 2, 3 veya 4 gece seçilebilir."
                });
            }

            if (request.Cikis.Value.DayNumber -
                request.Giris.Value.DayNumber > 366)
            {
                return BadRequest(new
                {
                    message = "Boşluk araması en fazla 366 günlük olabilir."
                });
            }
        }

        if (request.FiyatTuru is not ("gecelik" or "toplam"))
            return BadRequest(new { message = "Fiyat türü gecelik veya toplam olmalıdır." });
        if (request.MaxFiyat is decimal limit)
        {
            if (limit <= 0 || decimal.Round(limit, 2) != limit)
                return BadRequest(new { message = "En yüksek fiyat pozitif ve en fazla iki ondalık basamaklı olmalıdır." });
            if (!request.Giris.HasValue || !request.Cikis.HasValue)
                return BadRequest(new { message = "Fiyat filtresi için giriş ve çıkış tarihlerini seçin." });
        }

        var emlaklar = await _service.AdvancedSearchAsync(request);

        return Ok(emlaklar);
    }
    [HttpGet("kisa-konaklama-firsatlari")]
    public async Task<IActionResult> GetKisaKonaklamaFirsatlari(
        [FromQuery] KisaKonaklamaFirsatRequest request)
    {
        try
        {
            var result = await _service
                .GetKisaKonaklamaFirsatlariAsync(request);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
    }

}