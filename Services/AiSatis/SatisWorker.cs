using api_kiralama.Services.YapayZeka;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed class SatisWorker(IServiceScopeFactory scopes,
    ILogger<SatisWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var bakim = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (bakim <= DateTime.UtcNow)
                {
                    await Bakim(db, ct);
                    bakim = DateTime.UtcNow.AddMinutes(2);
                }
                var panel = scope.ServiceProvider.GetRequiredService<AiPanel>();
                await panel.Yukle(ct);
                if (!panel.Ayar.Aktif)
                {
                    await Task.Delay(3000, ct);
                    continue;
                }
                var worker = scope.ServiceProvider.GetRequiredService<SatisIsleyici>();
                if (await worker.Siradaki(ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (DbUpdateConcurrencyException) { /* Yeni mesaj veya personel devri. */ }
            catch (Exception ex)
            {
                log.LogError("AI işleme hatası: {Tur}", ex.GetType().Name);
                await Task.Delay(3000, ct);
            }
            await Task.Delay(1000, ct);
        }
    }

    private static async Task Bakim(AppDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        // Kesintide Meta'ya ulaşmış olabilecek gönderimleri tekrar yollama.
        var stuck = await db.Set<AiGorev>().Where(g => g.Durum == "Gonderiliyor" &&
            g.OlusturmaUtc < now.AddMinutes(-5)).Take(100).ToListAsync(ct);
        foreach (var g in stuck) g.Durum = "Belirsiz";
        await db.SaveChangesAsync(ct);
        await db.Set<AiSohbet>().Where(s => s.GuncellemeUtc < now.AddHours(-24) &&
            (s.Bellek != "{}" || s.Oneri != null)).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.Bellek, "{}").SetProperty(x => x.Oneri, (string?)null), ct);
    }
}
