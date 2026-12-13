using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class IcalSyncWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<IcalSyncWorker> _logger;

    public IcalSyncWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<IcalSyncWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        // Başlangıçta bir kontrol yap.
        await RunCycleAsync(stoppingToken);

        using var timer = new PeriodicTimer(
            TimeSpan.FromMinutes(1));

        while (await timer.WaitForNextTickAsync(
            stoppingToken))
        {
            await RunCycleAsync(stoppingToken);
        }
    }

    private async Task RunCycleAsync(
        CancellationToken ct)
    {
        List<int> ids;

        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var dueDate = DateTime.UtcNow
                .AddHours(-1);

            ids = await db.EmlakIcalBaglantilar
                .AsNoTracking()
                .Where(x =>
                    x.Aktif &&
                    (x.SonDenemeUtc == null ||
                     x.SonDenemeUtc <= dueDate))
                .OrderBy(x => x.SonDenemeUtc)
                .ThenBy(x => x.Id)
                .Select(x => x.Id)
                .Take(60)
                .ToListAsync(ct);
        }

        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested)
                break;

            try
            {
                using var scope =
                    _scopeFactory.CreateScope();

                var service = scope.ServiceProvider
                    .GetRequiredService<EmlakIcalService>();

                await service.SyncAsync(id, ct);
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "iCal sync error. Id={Id}, Type={Type}",
                    id,
                    ex.GetType().Name);
            }
        }
    }
}