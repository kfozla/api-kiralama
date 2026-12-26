using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Controllers;

[ApiController, Authorize(Roles="Admin"), Route("api/sms-ayarlari/netgsm")]
[ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
public sealed class NetgsmController(NetgsmPanel panel) : ControllerBase
{
    private long Kim => long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var id) ? id : 0;
    private ObjectResult Hata(string message, int status=400) => StatusCode(status,new { message });
    private ObjectResult Yetki() => Hata("Netgsm ayarları için tanımlı yönetici hesabı gerekir.",403);
    private ObjectResult Eski() => Hata("Bağlantı ayarları değişti. Sayfayı yenileyin.",409);

    [HttpGet]
    public async Task<IActionResult> Oku(CancellationToken ct)
    {
        if (!panel.Yetkili(Kim)) return Yetki();
        return Ok(panel.Goster(await panel.Oku(ct)));
    }

    [HttpPost("kontrol")]
    public Task<IActionResult> Kontrol(NetgsmForm f,CancellationToken ct) => Isle(f,"kontrol",ct);
    [HttpPost("test-sms")]
    public Task<IActionResult> Test(NetgsmForm f,CancellationToken ct) => Isle(f,"test",ct);
    [HttpPut]
    public Task<IActionResult> Kaydet(NetgsmForm f,CancellationToken ct) => Isle(f,"kaydet",ct);
    [HttpPost("kes")]
    public Task<IActionResult> Kes(NetgsmForm f,CancellationToken ct) => Isle(f,"kes",ct);
    [HttpPost("sil")]
    public Task<IActionResult> Sil(NetgsmForm f,CancellationToken ct) => Isle(f,"sil",ct);

    private async Task<IActionResult> Isle(NetgsmForm f,string op,CancellationToken ct)
    {
        if (!panel.Yetkili(Kim)) return Yetki();
        if (f.Sandbox is not bool sandbox || f.Surum == null) return Hata("Ortam ve sürüm zorunlu.");
        if (op=="test" && (!sandbox || f.Onay!="TEST"))
            return Hata("Test SMS'i için Sandbox ve TEST onayı gerekli.");
        if (op=="kaydet" && !sandbox && f.CanliGonderim && (!panel.Izin || f.Onay!="CANLI"))
            return Hata("Gerçek SMS için sunucu izni ve CANLI onayı gerekli.",409);
        try
        {
            var a = await panel.Oku(ct);
            if (a.Surum != f.Surum) return Eski();
            if (op is "kes" or "sil")
            {
                if (op=="kes" && (!a.Bagli || sandbox!=a.Sandbox || f.Onay!="KES"))
                    return Hata("Yalnızca etkin bağlantı kapatılabilir.");
                if (op=="sil")
                {
                    if (f.Onay!="SIL") return Hata("Silme onayı gerekli.");
                    if (sandbox)
                    {
                        a.TestSifreli=null;
                        a.TestKullanici="";
                        a.TestDogrulamaUtc=null;
                    }
                    else
                    {
                        a.CanliSifreli=null;
                        a.CanliDogrulamaUtc=null;
                    }
                }
                if (sandbox==a.Sandbox) a.Bagli=a.CanliGonderim=false;
                await panel.Kaydet(a,Kim,ct);
                return Ok(panel.Goster(a));
            }
            panel.Uygula(a,f);
            var client=panel.Istemci(a,sandbox);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var basliklar=await client.Basliklar(limit.Token);
            if (op=="kontrol")
            {
                List<NetgsmBakiye>? bakiye=null;
                try { bakiye=await client.Bakiye(limit.Token); }
                catch (Exception ex) when (!ct.IsCancellationRequested &&
                    ex is NetgsmHata or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
                { /* Bakiye okunamaması başlık seçimini engellemez. */ }
                return Ok(new { basliklar,bakiye });
            }
            var baslik=sandbox ? a.TestBaslik : a.CanliBaslik;
            if (!basliklar.Any(b=>b.Uygun && b.Ad==baslik))
                return Hata("Bağlantıyı test edin ve kullanılabilir bir gönderici başlığı seçin.",422);
            if (op=="test")
            {
                var r=await client.TestSms(limit.Token);
                if (!r.Accepted) return Hata(r.Error ?? "Sandbox denemesi kabul edilmedi.",422);
                return Ok(new { r.JobId, message="Sandbox denemeyi kabul etti. Gerçek SMS gönderilmedi." });
            }
            a.Sandbox=sandbox;
            a.Bagli=true;
            a.CanliGonderim=!sandbox && f.CanliGonderim;
            if (sandbox) a.TestDogrulamaUtc=DateTime.UtcNow;
            else a.CanliDogrulamaUtc=DateTime.UtcNow;
            await panel.Kaydet(a,Kim,ct);
            return Ok(panel.Goster(a));
        }
        catch (DbUpdateConcurrencyException) { return Eski(); }
        catch (DbUpdateException) when (f.Surum==0) { return Hata("İlk kayıt tamamlanamadı. Veritabanını kontrol edip sayfayı yenileyin.",409); }
        catch (NetgsmHata ex) { return Hata(ex.Message,422); }
        catch (CryptographicException) { return Hata("Kayıtlı bilgi çözülemedi. Anahtar dizinini kontrol edin veya yeni bilgi girin.",409); }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or FormatException)
        { return Hata("Netgsm yanıtı alınamadı veya doğrulanamadı. İşlem sonucunu kontrol edin.",502); }
    }
}
