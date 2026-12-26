using System.Security.Claims;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services.Fatura;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController, Route("api/fatura"), Authorize(Roles="Admin"), NesHata]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class FaturaController(AppDbContext db,FaturaServisi servis,NesAyar ayar,IEBelgeProvider nes) : ControllerBase
{
    string Kim => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "Admin";

    [HttpGet("ayarlar")]
    public IActionResult Ayarlar([FromServices] NesPanel panel) => Ok(new {
        ayar.AnahtarAcmaHatasi,ayar.GelenAktif,ayar.DurumTakibi,yonetebilir=panel.Yetkili(Kim),
        ayar.Aktif,ayar.Ortam,ayar.YazmaAcik,ayar.Kdv,ayar.ArsivSerisi,ayar.FaturaSerisi,
        anahtarVar=!string.IsNullOrWhiteSpace(ayar.ApiKey), gondericiVar=!string.IsNullOrWhiteSpace(ayar.Gonderici),
        satici=ayar.Satici.Isim,paraBirimi="TRY",kdvDahil=true
    });

    [HttpPost("mukellef-sorgula")]
    public async Task<IActionResult> Mukellef(KimlikIstek v,CancellationToken ct) => Ok(await nes.Sorgula(v.Kimlik,ct));

    [HttpGet("rezervasyon/{id:int}/oneri")]
    public async Task<IActionResult> Oneri(int id,CancellationToken ct)
    {
        var r=await servis.RezervasyonBul(id,ct);
        var aktif=await servis.Kayitlar.AsNoTracking().SingleOrDefaultAsync(f=>f.AktifRezervasyonId==id,ct);
        return Ok(new {
            ayar.Ortam,rezervasyonId=id,istekId=Guid.NewGuid(),r.GirisTarihi,r.CikisTarihi,
            r.ToplamFiyat,r.KomisyonTutari, kdvOrani=ayar.Kdv,hesap=Dogrula.Ayir(r.KomisyonTutari,ayar.Kdv),
            alici=ayar.Canli ? new Taraf { Ad=r.MusteriAd,Soyad=r.MusteriSoyad,Eposta=r.Email }
                : new Taraf { Ad="Deneme",Soyad="Misafir",Eposta="test@example.invalid" },
            hizmetTarihi=(DateOnly?)null, aktif
        });
    }

    [HttpGet("bekleyenler")]
    public async Task<IActionResult> Bekleyenler(CancellationToken ct,int sayfa=1,int boyut=30)
    {
        SayfaKontrol(sayfa,boyut);
        var query=db.Rezervasyonlar.AsNoTracking().Where(r=>
            (r.Durum==RezervasyonDurumu.Onaylandi || r.Durum==RezervasyonDurumu.Tamamlandi) && r.KomisyonTutari>0 &&
            !db.Set<FaturaKaydi>().Any(f=>f.Ortam==ayar.Ortam && f.AktifRezervasyonId==r.Id));
        return Ok(new { ayar.Ortam,toplam=await query.CountAsync(ct),
            kayitlar=await query.OrderByDescending(r=>r.Id).Skip((sayfa-1)*boyut).Take(boyut)
                .Select(r=>new {r.Id,r.EmlakId,r.GirisTarihi,r.CikisTarihi,r.KomisyonTutari,r.OnayTarihiUtc}).ToListAsync(ct) });
    }

    static void SayfaKontrol(int sayfa,int boyut)
    {
        if(sayfa is <1 or >1000000 || boyut is <1 or >100) throw FaturaHatasi.Veri("Sayfa 1'den başlar, sayfa boyutu 1–100 olmalı.");
    }

    [HttpGet]
    public async Task<IActionResult> Liste(CancellationToken ct,int sayfa=1,int boyut=30,int? rezervasyonId=null,
        string? asama=null,DateOnly? baslangic=null,DateOnly? bitis=null,string? ara=null)
    {
        SayfaKontrol(sayfa,boyut);
        var q=servis.Kayitlar.AsNoTracking();
        if(rezervasyonId.HasValue) q=q.Where(x=>x.RezervasyonId==rezervasyonId);
        if(!string.IsNullOrEmpty(asama)) q=q.Where(x=>x.Asama==asama);
        if(baslangic.HasValue) q=q.Where(x=>x.Tarih>=baslangic.Value);
        if(bitis.HasValue) q=q.Where(x=>x.Tarih<=bitis.Value);
        if(!string.IsNullOrWhiteSpace(ara))
        {
            Guid.TryParse(ara,out var ettn);
            q=q.Where(x=>x.ETTN==ettn || x.AliciAdi.Contains(ara) || (x.Numara!=null && x.Numara.Contains(ara)));
        }
        var liste=await q.OrderByDescending(x=>x.Id).Skip((sayfa-1)*boyut).Take(boyut)
            .Select(x=>new { x.Id,x.RezervasyonId,x.Tarih,x.AliciAdi,x.Asama,x.Belge,x.ETTN,x.Numara,
                x.Matrah,x.Kdv,x.Toplam,x.RaporDurumu,x.NesDurumu,x.Yanit,x.Surum,x.HataKodu }).ToArrayAsync(ct);
        return Ok(new {ayar.Ortam,toplam=await q.CountAsync(ct),kayitlar=liste});
    }

    [HttpGet("ozet")]
    public async Task<IActionResult> Ozet(CancellationToken ct,DateOnly? baslangic=null,DateOnly? bitis=null)
    {
        var bugun=Dogrula.Bugun;
        var ilk=baslangic??new DateOnly(bugun.Year,bugun.Month,1);
        var son=bitis??bugun;
        if(ilk>son) throw FaturaHatasi.Veri("Tarih aralığı geçersiz.");
        var q=servis.Kayitlar.AsNoTracking().Where(x=>x.Tarih>=ilk && x.Tarih<=son);
        var durumlar=await q.GroupBy(x=>x.Asama).Select(g=>new {asama=g.Key,adet=g.Count()}).ToArrayAsync(ct);
        var kesin=q.Where(x=>x.Asama==Durum.Iletildi || x.Asama==Durum.Raporlandi || x.Asama==Durum.Imzali);
        var belge=await kesin.GroupBy(x=>x.Ortam).Select(g=>new {
            adet=g.Count(),matrah=g.Sum(x=>x.Matrah),kdv=g.Sum(x=>x.Kdv),toplam=g.Sum(x=>x.Toplam)
        }).FirstOrDefaultAsync(ct);
        return Ok(new {ayar.Ortam,ilk,son,durumlar,belge=belge??new {adet=0,matrah=0m,kdv=0m,toplam=0m}});
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detay(long id,CancellationToken ct)
    {
        var f=await servis.Bul(id,ct);
        var anlik=FaturaServisi.Veri(f);
        var gecmis=await db.Set<FaturaIslem>().AsNoTracking().Where(x=>x.FaturaId==id).OrderByDescending(x=>x.Id)
            .Take(100).ToArrayAsync(ct);
        var r=f.RezervasyonId==null ? null : await db.Rezervasyonlar.AsNoTracking()
            .SingleOrDefaultAsync(x=>x.Id==f.RezervasyonId,ct);
        return Ok(new { fatura=f,anlik,gecmis,
            rezervasyonKontrol=r!=null && (!Dogrula.Uygun(r) || r.KomisyonTutari!=f.Toplam),
            yediGunUyarisi=anlik.Istek.HizmetTarihi.AddDays(7)<Dogrula.Bugun && Durum.Degisebilir(f.Asama) });
    }

    [HttpPost("taslak")]
    public async Task<IActionResult> Taslak(TaslakIstek t,CancellationToken ct) => Ok(await servis.Taslak(t,Kim,ct));
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Duzenle(long id,TaslakDuzenle d,CancellationToken ct) =>
        Ok(await servis.Taslak(d.Taslak,Kim,ct,id,d.Surum));
    [HttpPost("{id:long}/vazgec")]
    public async Task<IActionResult> Vazgec(long id,SurumIstek d,CancellationToken ct)
    { await servis.Vazgec(id,d.Surum,Kim,ct); return NoContent(); }
    [HttpPost("{id:long}/onizle")]
    public async Task<IActionResult> Onizle(long id,SurumIstek d,CancellationToken ct) =>
        Ok(await servis.Onizle(id,d.Surum,Kim,ct));
    [HttpPost("{id:long}/gonder")]
    public async Task<IActionResult> Gonder(long id,GonderIstek d,CancellationToken ct) =>
        Ok(await servis.Gonder(id,d,Kim,ct));
    [HttpPost("{id:long}/durum")]
    public async Task<IActionResult> Sorgula(long id,CancellationToken ct) => Ok(await servis.Sorgula(id,Kim,ct));
    [HttpPost("{id:long}/iptal")]
    public async Task<IActionResult> Iptal(long id,GonderIstek d,CancellationToken ct) => Ok(await servis.Iptal(id,d,Kim,ct));
    [HttpPost("{id:long}/eposta")]
    public async Task<IActionResult> Eposta(long id,GonderIstek d,CancellationToken ct)
    { await servis.Eposta(id,d,Kim,ct); return Accepted(); }

    [HttpGet("{id:long}/pdf"),HttpGet("{id:long}/xml")]
    public async Task<IActionResult> Dosya(long id,CancellationToken ct)
    {
        var f=await servis.Bul(id,ct);
        if(Durum.Degisebilir(f.Asama) || f.Asama==Durum.Vazgecildi)
            throw FaturaHatasi.Cakisma("Taslak için önizleme kullanın.");
        return await Indir(f.Belge,f.ETTN,ct);
    }

    [HttpGet("gelen")]
    public async Task<IActionResult> Gelen(CancellationToken ct,int sayfa=1,int boyut=20)
    { SayfaKontrol(sayfa,boyut); return Ok(await nes.Gelen(sayfa,boyut,ct)); }
    [HttpGet("gelen/{ettn:guid}")]
    public async Task<IActionResult> GelenDetay(Guid ettn,CancellationToken ct) => Ok(await nes.GelenDetay(ettn,ct));
    [HttpGet("gelen/{ettn:guid}/pdf"),HttpGet("gelen/{ettn:guid}/xml")]
    public Task<IActionResult> GelenDosya(Guid ettn,CancellationToken ct) => Indir(NesClient.GelenTip,ettn,ct);
    async Task<IActionResult> Indir(string belge,Guid ettn,CancellationToken ct)
    {
        var tur=Request.Path.Value!.TrimEnd('/').EndsWith("/pdf",StringComparison.OrdinalIgnoreCase) ? "pdf" : "xml";
        return File(await nes.Dosya(belge,ettn,tur,ct), "application/"+tur, $"{ettn:D}.{tur}");
    }
    [HttpPost("gelen/{ettn:guid}/yanit")]
    public async Task<IActionResult> Yanit(Guid ettn,GelenYanitIstek y)
    { ayar.Onayla(y.Onay,y.Karar); await nes.Yanit(ettn,y); return Accepted(); }
}
