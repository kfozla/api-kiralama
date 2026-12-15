using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

// Computes reminders from LIVE reservation dates, so changing dates before the
// scheduled day automatically moves the reminder to the new day.
public sealed class SmsReminderWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SmsReminderWorker> _logger;
    private static readonly TimeZoneInfo Turkey = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public SmsReminderWorker(IServiceScopeFactory scopes, ILogger<SmsReminderWorker> logger)
    { _scopes = scopes; _logger = logger; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The scanner runs every minute and catches up during the configured local day.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ScanAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "SMS reminder worker error"); }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var automation = scope.ServiceProvider.GetRequiredService<SmsAutomationService>();
        var settings = await db.Set<SmsAyarlari>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (settings?.Aktif != true) return;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Turkey);
        var localDate = DateOnly.FromDateTime(localNow);
        var localClock = localNow.TimeOfDay;

        // Only process the exact configured date, never yesterday's reminders.
        if (settings.GirisHatirlatmaAktif && localClock >= settings.GirisHatirlatmaSaat)
            await EnqueueForDate(db, automation, localDate.AddDays(settings.GirisHatirlatmaGunOnce), true, ct);
        if (settings.CikisHatirlatmaAktif && localClock >= settings.CikisHatirlatmaSaat)
            await EnqueueForDate(db, automation, localDate.AddDays(settings.CikisHatirlatmaGunOnce), false, ct);
    }

    private async Task EnqueueForDate(AppDbContext db, SmsAutomationService automation, DateOnly target, bool checkIn, CancellationToken ct)
    {
        // Exact property mapping corresponds to the reservation fields exposed to your frontend.
        // If backend uses a different name for phone/name, adjust this projection only.
        var query = db.Rezervasyonlar.AsNoTracking()
            .Where(r => r.Durum == RezervasyonDurumu.Onaylandi || r.Durum == RezervasyonDurumu.Tamamlandi);
        query = checkIn ? query.Where(r => r.GirisTarihi == target) : query.Where(r => r.CikisTarihi == target);
        int lastId = 0;
        while (true)
        {
            var rows = await query.Where(r => r.Id > lastId).OrderBy(r => r.Id)
                .Select(r => new {
                    r.Id, r.EmlakId, r.Telefon, r.MusteriAd, r.MusteriSoyad,
                    r.GirisTarihi, r.CikisTarihi
                }).Take(200).ToListAsync(ct);
            if (rows.Count == 0) break;
            foreach (var r in rows)
            {
                var info = new SmsRezervasyonBilgisi(r.Id, r.Telefon ?? "",
                    ($"{r.MusteriAd} {r.MusteriSoyad}").Trim(), $"Villa #{r.EmlakId}",
                    r.GirisTarihi, r.CikisTarihi);
                try { await automation.QueueReminderAsync(info, checkIn, target, ct); }
                catch (DbUpdateException ex) { _logger.LogWarning(ex, "SMS reminder duplicate or DB conflict, reservation={Id}", r.Id); db.ChangeTracker.Clear(); }
            }
            lastId = rows[^1].Id;
            if (rows.Count < 200) break;
        }
    }
}
