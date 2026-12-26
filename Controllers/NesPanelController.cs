using api_kiralama.Services.Fatura;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace api_kiralama.Controllers;

[ApiController,Route("api/fatura/yonetim"),Authorize(Roles="Admin"),NesHata]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class NesPanelController(NesPanel panel,NesBaglanti client):ControllerBase
{
    string Kim=>User.FindFirstValue(ClaimTypes.NameIdentifier)??"";
    NesPanelKaydi Yonet()
    {
        if(!panel.Yetkili(Kim))throw new FaturaHatasi(403,"NesYetki","NES ayarlarını değiştirme yetkiniz yok.");
        return panel.Getir();
    }
    [HttpGet]
    public IActionResult Get()=>Ok(panel.Goster(Yonet()));

    [HttpPost("kontrol")]
    public async Task<IActionResult> Kontrol(NesDegisiklik d,CancellationToken ct)
        =>await Islem(d,false,ct);
    [HttpPut]
    public async Task<IActionResult> Kaydet(NesDegisiklik d,CancellationToken ct)
        =>await Islem(d,true,ct);

    async Task<IActionResult> Islem(NesDegisiklik d,bool kaydet,CancellationToken ct)
    {
        var k=Yonet();
        NesPanel.Kontrol(d.Ortam);
        if(k.Surum!=d.Surum)throw FaturaHatasi.Cakisma("Ayarlar değişti. Sayfayı yenileyin.");
        var r=k.Profiller.Single(x=>x.Ortam==d.Ortam);
        if(d.Profil?.Satici==null)throw FaturaHatasi.Veri("Profil eksik.");
        var p=d.Profil;
        if(d.AnahtariSil && (d.Aktif||!kaydet||d.Onay!="SIL"||d.Ortam!=k.Ortam))
            throw FaturaHatasi.Veri("Bağlantıyı yalnız seçili ortamda kapatarak silebilirsiniz.");
        var key=d.AnahtariSil?"":string.IsNullOrWhiteSpace(d.ApiKey)?panel.Anahtar(k,r):d.ApiKey.Trim();
        if(!kaydet)return Ok(await client.Sorgula(d.Ortam,key,p.Satici.Kimlik,ct));
        if(d.Ortam=="Canli"&&!d.AnahtariSil&&d.Onay!="CANLI")
            throw FaturaHatasi.Veri("Canlı ortam onayı gerekli.");
        if(p.Kdv is not (10 or 20))throw FaturaHatasi.Veri("Geçersiz KDV oranı.");
        if(!d.Aktif && !string.IsNullOrWhiteSpace(d.ApiKey))throw FaturaHatasi.Veri("Yeni anahtarı kaydetmek için entegrasyonu etkinleştirin.");
        if(d.Aktif)
        {
            Dogrula.TarafKontrol(p.Satici,true);
            if(d.Ortam=="Canli"&&p.GonderimAcik&&!panel.MaliOnay)
                throw FaturaHatasi.Cakisma("Sunucuda mali onay kapalı.");
            var data=await client.Sorgula(d.Ortam,key,p.Satici.Kimlik,ct);
            if(p.Satici.Kimlik!=data.Satici.Kimlik||!data.Gondericiler.Contains(p.Gonderici)||
                !data.ArsivSerileri.Contains(p.ArsivSerisi)||!data.FaturaSerileri.Contains(p.FaturaSerisi))
                throw FaturaHatasi.Veri("Satıcı, etiket veya seri geçersiz. NES bilgilerini yenileyin.");
        }
        else d=d with{Profil=r.Oku() with{GelenAktif=p.GelenAktif,GonderimAcik=false}};
        await panel.Kaydet(k,d,Kim,key,d.Aktif,ct);
        return Ok(panel.Goster(k));
    }
}
