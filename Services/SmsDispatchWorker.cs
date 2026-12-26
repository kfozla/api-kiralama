using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

// Single worker per agency backend. An atomic compare-and-update claim avoids two instances
// sending the same row in parallel; uncertain outcomes are NOT retried automatically.
public sealed class SmsDispatchWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SmsDispatchWorker> _logger;
    public SmsDispatchWorker(IServiceScopeFactory scopeFactory, ILogger<SmsDispatchWorker> logger)
    { _scopeFactory = scopeFactory; _logger = logger; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Deliberate no-op until app can access the new tables; migration must be applied first.
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await DispatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "SMS kuyruk worker hatasi"); }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task DispatchAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sms = scope.ServiceProvider.GetRequiredService<NetgsmPanel>();
        // The master switch is also checked at dispatch time.
        var settings = await db.Set<SmsAyarlari>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (settings?.Aktif != true) return;
        var rows = await db.Set<SmsGonderim>().AsNoTracking()
            .Where(x => x.Durum == "Pending")
            .OrderBy(x => x.Id).Select(x => x.Id).Take(20).ToListAsync(ct);
        foreach (long id in rows)
        {
            var claimed = await db.Set<SmsGonderim>()
                .Where(x => x.Id == id && x.Durum == "Pending")
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.Durum, "Processing")
                    .SetProperty(x => x.IslemeAlinmaUtc, DateTime.UtcNow)
                    .SetProperty(x => x.DenemeSayisi, x => x.DenemeSayisi + 1), ct);
            if (claimed != 1) continue;
            var row = await db.Set<SmsGonderim>().SingleAsync(x => x.Id == id, ct);
            // Validate again at send-time: a cancelled/changed reservation must not
            // receive a stale check-in/check-out reminder, including queued SMS.
            var rez = await db.Rezervasyonlar.AsNoTracking()
                .Where(x => x.Id == row.RezervasyonId)
                .Select(x => new { x.Durum, x.GirisTarihi, x.CikisTarihi })
                .FirstOrDefaultAsync(ct);
            bool valid = rez != null;
            if (valid && row.OlayAnahtari == "REZERVASYON_ONAY_V1")
                valid = rez!.Durum == RezervasyonDurumu.Onaylandi || rez.Durum == RezervasyonDurumu.Tamamlandi;
            if (valid && row.OlayAnahtari == "REZERVASYON_IPTAL_V1")
                valid = rez!.Durum == RezervasyonDurumu.IptalEdildi;
            if (valid && row.OlayAnahtari.StartsWith("GIRIS_"))
                valid = (rez!.Durum == RezervasyonDurumu.Onaylandi || rez.Durum == RezervasyonDurumu.Tamamlandi)
                    && row.OlayAnahtari == "GIRIS_" + rez.GirisTarihi.ToString("yyyyMMdd");
            if (valid && row.OlayAnahtari.StartsWith("CIKIS_"))
                valid = (rez!.Durum == RezervasyonDurumu.Onaylandi || rez.Durum == RezervasyonDurumu.Tamamlandi)
                    && row.OlayAnahtari == "CIKIS_" + rez.CikisTarihi.ToString("yyyyMMdd");
            if (!valid)
            {
                row.Durum = "Failed";
                row.Hata = "Rezervasyon durumu veya hatirlatma tarihi degisti. Gonderim iptal edildi.";
                row.TamamlanmaUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                continue;
            }
            SmsApiResult result;
            try { result = await sms.Gonder(row, ct); }
            catch (Exception ex) { _logger.LogWarning("SMS beklenmeyen belirsiz sonuc, id={SmsId}, hata={Tur}", id, ex.GetType().Name); result = new(false, null, "Beklenmeyen API hatasi; manuel kontrol gerekli", true); }
            row.Durum = result.Blocked ? "Blocked" : result.Accepted ? "Accepted" : (result.Ambiguous ? "Uncertain" : "Failed");
            row.JobId = result.JobId;
            row.Hata = result.Error;
            row.TamamlanmaUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }
}
