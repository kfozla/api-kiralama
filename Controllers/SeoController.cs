using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services;
using api_kiralama.Services.Seo;
using api_kiralama.Services.YapayZeka;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController,Authorize,Route("api/seo")]
public sealed class SeoController(AppDbContext db, SeoAi ai, HtmlContentService html,
    EmlakFotografS3Service photos, ILogger<SeoController> logger) : ControllerBase
{
    public record Operation(Guid Surum,string Islem);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var regions=await db.Bolgeler.AsNoTracking().ToDictionaryAsync(x=>x.Id,x=>x.Ad,ct);
        var rows=await db.Emlaklar.AsNoTracking().Where(v=> !v.IsDeleted).OrderByDescending(v=>v.Id)
            .Select(v=>new {
                v.Id,ad=v.EmlakAdı,v.BolgeId,v.Yayinda,
                slug=v.SeoKaydi!.Slug,baslik=v.SeoKaydi.Baslik,aciklama=v.SeoKaydi.Aciklama,
                h1=v.SeoKaydi.H1,indeks=(bool?)v.SeoKaydi.Indeks,surum=(Guid?)v.SeoKaydi.Surum,
                ek=v.SeoKaydi!=null && (v.SeoKaydi.Odak!="" || v.SeoKaydi.Kelimeler!="" ||
                    v.SeoKaydi.Ozet!="" || v.SeoKaydi.Icerik!="" || v.SeoKaydi.OgBaslik!="" ||
                    v.SeoKaydi.OgAciklama!="" || v.SeoKaydi.OgFotografId!=null || v.SeoKaydi.Canonical!="")
            }).ToListAsync(ct);
        return Ok(rows.Select(x=>new {
            x.Id,x.ad,x.BolgeId,bolge=regions.GetValueOrDefault(x.BolgeId),x.Yayinda,x.slug,x.baslik,x.aciklama,x.h1,
            indeks=x.indeks ?? true, x.surum,
            durum=SeoService.StateOf(x.slug,x.baslik,x.aciklama,x.h1,x.ek)
        }));
    }

    [HttpPost("kapaklar")]
    public async Task<IActionResult> Covers(int[] ids,CancellationToken ct)
    {
        if (ids.Length>100) return BadRequest();
        var keys=await db.Emlaklar.AsNoTracking().Where(v=> !v.IsDeleted && ids.Contains(v.Id))
            .Select(v=>new {v.Id,key=db.EmlakFotograflari.Where(x=>x.EmlakId==v.Id)
                .OrderByDescending(x=>x.KapakMi).ThenBy(x=>x.Sira).ThenBy(x=>x.Id)
                .Select(x=>x.DosyaYolu).FirstOrDefault()}).ToListAsync(ct);
        return Ok(keys.ToDictionary(x=>x.Id,x=>photos.GetThumbUrl(x.key)));
    }

    [HttpGet("baglam")]
    public async Task<IActionResult> ContextInfo([FromQuery]int emlakId,CancellationToken ct)
    {
        var brand=await db.IsletmeAyarlari.AsNoTracking().OrderBy(x=>x.Id)
            .Select(x=>new {x.IsletmeAdi,x.WebSitesi}).FirstOrDefaultAsync(ct);
        var list=await db.EmlakFotograflari.AsNoTracking().Where(x=>x.EmlakId==emlakId &&
            db.Emlaklar.Any(v=>v.Id==emlakId && !v.IsDeleted))
            .OrderByDescending(x=>x.KapakMi).ThenBy(x=>x.Sira).ThenBy(x=>x.Id).ToListAsync(ct);
        return Ok(new {brand, fotograflar=list.Select(x=>new {x.Id,x.KapakMi,
            url=photos.GetMediumUrl(x.DosyaYolu),thumb=photos.GetThumbUrl(x.DosyaYolu)})});
    }

    [HttpPost("oneri")]
    public Task<IActionResult> Suggest(SeoFacts facts,CancellationToken ct) =>
        Handle(async ()=>Ok(await ai.Generate(facts,ct)),ct);

    // Her villa ayrı işlem. Bir hatada daha önce tamamlanmış villalar korunur.
    [HttpPost("{id:int}/uygula")]
    public Task<IActionResult> Apply(int id,Operation action,CancellationToken ct) => Handle(async ()=>{
        var query=db.Emlaklar.Include(v=>v.SeoKaydi).AsSplitQuery();
        var useAi=action.Islem is "eksik" or "yenile";
        if (useAi) query=query.Include(v=>v.EmlakOzellikleri);
        var villa=await query.SingleOrDefaultAsync(v=>v.Id==id && !v.IsDeleted,ct);
        if (villa==null) return NotFound(new {message="Villa bulunamadı."});
        if (villa.SeoKaydi is not {} row) return Conflict(new {message="Adresler hazırlanıyor. Listeyi yenileyin."});
        SeoService.Verify(row,action.Surum);
        if (useAi)
        {
            if (action.Islem=="eksik" && new[]{row.Baslik,row.Aciklama,row.H1,row.Odak,row.Kelimeler,row.Ozet,
                row.Icerik,row.OgBaslik,row.OgAciklama}.All(s=>s.Length!=0)) return Ok(new {atlandi=true});
            var generated=await ai.Generate(SeoFacts.From(villa),ct);
            if (!await db.Emlaklar.AsNoTracking().AnyAsync(v=>v.Id==id && !v.IsDeleted &&
                v.UpdatedAt==villa.UpdatedAt,ct)) return Conflict(new {message="Emlak bilgileri değişti. Listeyi yenileyin."});
            SeoService.CopyText(row,generated,action.Islem=="eksik",html);
        }
        else if (action.Islem is "ac" or "kapat")
        {
            row.Indeks=action.Islem=="ac";
            if (!row.Indeks) row.Sitemap=false;
        }
        else return BadRequest(new {message="Geçersiz SEO işlemi."});
        row.Surum=Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        return Ok(new {row.Surum});
    },ct);

    private async Task<IActionResult> Handle(Func<Task<IActionResult>> run,CancellationToken ct)
    {
        try { return await run(); }
        catch (DbUpdateConcurrencyException)
        { return Conflict(new {message="SEO bilgileri değişti. Listeyi yenileyin."}); }
        catch (ArgumentException e) { return BadRequest(new {message=e.Message}); }
        catch (AiLimitHatasi e) { return BadRequest(new {message=e.Message,butce=true}); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("SEO işlemi başarısız ({Type})",e.GetType().Name);
            return StatusCode(502,new {message="SEO işlemi tamamlanamadı. Modeli, bağlantıyı ve kullanım kayıtlarını kontrol edin."});
        }
    }

    [HttpPost("excel")]
    public async Task<IActionResult> Excel(int[] ids,CancellationToken ct)
    {
        if (ids.Length is 0 or >10000) return BadRequest();
        var regions=await db.Bolgeler.ToDictionaryAsync(x=>x.Id,x=>x.Ad,ct);
        var rows=await db.Emlaklar.AsNoTracking().Where(v=> !v.IsDeleted && ids.Contains(v.Id))
            .OrderBy(v=>v.Id).Select(v=>new {v.Id,v.EmlakAdı,v.BolgeId,v.Yayinda,s=v.SeoKaydi}).ToListAsync(ct);
        using var workbook=new XLWorkbook();
        var sheet=workbook.Worksheets.Add("Villa SEO");
        string[] headers=["ID","Emlak","Bölge","Yayın","Durum","Slug","SEO başlığı","Meta açıklaması",
            "H1","Odak","Anahtar kelimeler","Özet","Sosyal başlık","Sosyal açıklama","Canonical","Robots","Site haritası"];
        for (int i=0;i<headers.Length;i++) sheet.Cell(1,i+1).Value=headers[i];
        int r=1;
        foreach (var item in rows)
        {
            var s=item.s ?? new EmlakSeo();
            var state=SeoService.State(s) switch {"tam"=>"Tamamlandı","eksik"=>"Eksik",_=>"Oluşturulmadı"};
            string[] cells=[item.Id.ToString(),item.EmlakAdı,regions.GetValueOrDefault(item.BolgeId) ?? "",
                item.Yayinda?"Yayında":"Taslak",state,s.Slug,s.Baslik,s.Aciklama,s.H1,s.Odak,s.Kelimeler,
                s.Ozet,s.OgBaslik,s.OgAciklama,s.Canonical,(s.Indeks?"index":"noindex")+", "+(s.Takip?"follow":"nofollow"),
                s.Sitemap?"Evet":"Hayır"];
            r++;
            for (int i=0;i<cells.Length;i++) sheet.Cell(r,i+1).Value=cells[i];
        }
        sheet.Row(1).Style.Font.Bold=true;
        sheet.Columns(1,headers.Length).Width=24;
        sheet.Columns(7,8).Width=55;
        sheet.SheetView.FreezeRows(1);
        sheet.RangeUsed()!.SetAutoFilter();
        using var stream=new MemoryStream();
        workbook.SaveAs(stream);
        return File(stream.ToArray(),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","villa-seo.xlsx");
    }
}
