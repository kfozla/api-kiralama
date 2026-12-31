using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services.YapayZeka;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

public sealed class AiButceForm
{
    [Required] public int? Surum { get; init; }
    [Required] public decimal? LimitUsd { get; init; }
    [Required] public bool? Durdur { get; init; }
    [Required,MaxLength(64)] public AiTarife[] Tarifeler { get; init; } = null!;
}

[ApiController,Authorize(Roles="Admin"),Route("api/yapay-zeka/kullanim")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class AiMaliyetController(AppDbContext db,AiPanel panel,AiSayac sayac) : ControllerBase
{
    private long Kim=>long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var id)?id:0;
    private IActionResult Yetki()=>StatusCode(403,new {message="Kullanım ve bütçe için yetkili yönetici hesabı gerekiyor."});
    private static string Donem(DateTime d)=>d.ToString("yyyy-MM",CultureInfo.InvariantCulture);

    [HttpGet]
    public async Task<IActionResult> Rapor([FromQuery] string? ay,CancellationToken ct)
    {
        if(!panel.Yetkili(Kim))return Yetki();
        var now=sayac.Yerel;
        var current=new DateTime(now.Year,now.Month,1);
        var selected=current;
        if(!string.IsNullOrEmpty(ay) && (!DateTime.TryParseExact(ay+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out selected) || selected>current || selected.Year<2000))
            return BadRequest(new { message="Geçerli bir ay seçin." });
        var period=AiSayac.Ay(selected);
        await panel.Yukle(ct);
        var b=await db.Set<AiButce>().AsNoTracking().SingleAsync(x=>x.Id==1,ct);
        var prices=AiTarife.Oku(b);
        var used=await db.Set<AiKullanim>().AsNoTracking().Where(x=>x.Ay==period)
            .GroupBy(x=>new { x.Gun,x.Model,x.Kaynak,x.Durum })
            .Select(g=>new {
                g.Key.Gun,g.Key.Model,g.Key.Kaynak,g.Key.Durum,
                Adet=g.Count(),Giris=g.Sum(x=>(long)x.Giris),Onbellek=g.Sum(x=>(long)x.Onbellek),
                Cikis=g.Sum(x=>(long)x.Cikis),Tutar=g.Sum(x=>x.Tutar),Ayrilan=g.Sum(x=>x.Ayrilan)
            }).ToListAsync(ct);
        var rows=used.Select(x=>new {
            x.Gun,x.Model,x.Kaynak,x.Durum,x.Adet,x.Giris,x.Onbellek,x.Cikis,
            tutar=AiTarife.Usd(x.Tutar),ayrilan=AiTarife.Usd(x.Ayrilan)
        }).ToList();
        var models=new[]{panel.VillaModel,panel.SatisModel,panel.SeoModel}.Where(AiTarife.GecerliModel).Distinct().ToArray();
        return Ok(new {
            ay=Donem(selected),buAy=Donem(current),bugun=now.Day,gunSayisi=DateTime.DaysInMonth(selected.Year,selected.Month),
            satirlar=rows,modeller=models,
            eksik=used.Where(x=>x.Durum=="Fiyatsiz" || x.Durum=="Belirsiz").Select(x=>x.Model)
                .Concat(models).Distinct().Where(m=>AiTarife.Bul(prices,m)==null).ToArray(),
            toplam=new { giris=rows.Sum(x=>x.Giris), onbellek=rows.Sum(x=>x.Onbellek), cikis=rows.Sum(x=>x.Cikis),
                tutar=rows.Sum(x=>x.tutar),ayrilan=rows.Sum(x=>x.ayrilan),adet=rows.Sum(x=>x.Adet) },
            butce=new { b.Surum,limitUsd=b.LimitSent/100m,b.Durdur,tarifeler=prices,b.Degistiren,b.DegisimUtc }
        });
    }

    [HttpPut("butce")]
    public async Task<IActionResult> Kaydet(AiButceForm f,CancellationToken ct)
    {
        if(!panel.Yetkili(Kim))return Yetki();
        if(f.LimitUsd is not decimal limit || limit<0 || limit>1000000m || decimal.Round(limit,2)!=limit ||
            f.Durdur is not bool stop || (stop && limit==0))
            return BadRequest(new {message="Aylık sınırı USD olarak en fazla iki ondalıkla girin. Otomatik durdurma için pozitif sınır gerekir."});
        if(f.Tarifeler==null || f.Tarifeler.Any(x=>x==null || !x.Gecerli()) ||
            f.Tarifeler.Select(x=>x.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=f.Tarifeler.Length)
            return BadRequest(new {message="Model adları benzersiz olmalı. Giriş ve çıkış fiyatları pozitif, önbellek fiyatı girişten küçük veya eşit olmalı. En fazla dört ondalık kullanın."});

        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var b=await AiSayac.Kilitle(db,ct);
        if(b.Surum!=f.Surum)return Conflict(new {message="Bütçe başka bir oturumda değişti. Sayfayı yenileyin."});
        b.Tarifeler=JsonSerializer.Serialize(f.Tarifeler);
        b.LimitSent=(long)(limit*100);
        b.Durdur=stop;
        b.DegisimUtc=DateTime.UtcNow;
        b.Degistiren=Kim;
        b.Surum++;
        var prices=AiTarife.Oku(b);
        // Daha önce fiyatı hesaplanan hiçbir kayda dokunulmaz.
        var month=AiSayac.Ay(sayac.Yerel);
        var missing=await db.Set<AiKullanim>().Where(x=>x.Ay==month && x.Durum=="Fiyatsiz")
            .Select(x=>x.Model).Distinct().ToListAsync(ct);
        var filled=0;
        foreach(var model in missing)
        {
            if(AiTarife.Bul(prices,model) is not {} price) continue;
            var g=(long)(price.Giris*10000);
            var o=(long)(price.Onbellek*10000);
            var c=(long)(price.Cikis*10000);
            filled+=await db.Set<AiKullanim>().Where(x=>x.Ay==month && x.Durum=="Fiyatsiz" && x.Model==model)
                .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.GirisFiyati,g)
                    .SetProperty(x=>x.OnbellekFiyati,o).SetProperty(x=>x.CikisFiyati,c)
                    .SetProperty(x=>x.Tutar,x=>(x.Giris-x.Onbellek)*g+x.Onbellek*o+x.Cikis*c)
                    .SetProperty(x=>x.Durum,"Olculdu"),ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { b.Surum, fiyatlanan=filled });
    }
}
