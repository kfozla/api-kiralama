using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.Fatura;

public static class NesKayit
{
    public static IServiceCollection AddNesFatura(this IServiceCollection services)
    {
        services.AddSingleton<NesAyar>();
        services.AddScoped<FaturaServisi>();
        services.AddHttpClient<IEBelgeProvider,NesClient>(c =>
        {
            c.Timeout = TimeSpan.FromSeconds(35);
            c.MaxResponseContentBufferSize = 24 * 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect=false,UseCookies=false
        });
        services.AddHostedService<FaturaDurumWorker>();
        return services;
    }
}

public sealed class NesHataAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext ctx)
    {
        if (ctx.Exception is not FaturaHatasi e) return;
        ctx.Result=new ObjectResult(new { kod=e.Kod, message=e.Message }) { StatusCode=e.Status };
        ctx.ExceptionHandled=true;
    }
}

public sealed class FaturaDurumWorker(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<FaturaDurumWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if(!config.GetValue<bool>("Nes:Aktif") || !config.GetValue("Nes:DurumTakibi",true)) return;
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        while(await timer.WaitForNextTickAsync(stop))
        {
            try
            {
                long[] ids;
                using(var scope=scopes.CreateScope())
                {
                    scope.ServiceProvider.GetRequiredService<NesAyar>().Hazir();
                    var servis=scope.ServiceProvider.GetRequiredService<FaturaServisi>();
                    var simdi=DateTime.UtcNow;
                    ids=await servis.Kayitlar.AsNoTracking().Where(x=>x.SorguUtc<=simdi)
                        .OrderBy(x=>x.SorguUtc).Take(20).Select(x=>x.Id).ToArrayAsync(stop);
                }
                foreach(var id in ids)
                {
                    stop.ThrowIfCancellationRequested();
                    using var scope=scopes.CreateScope();
                    try { await scope.ServiceProvider.GetRequiredService<FaturaServisi>().Sorgula(id,"Sistem",stop); }
                    catch(FaturaHatasi hata)
                    {
                        log.LogWarning("NES sorgu {Id} {Kod}",id,hata.Kod);
                        if(hata.Kod is "Nes429" or "Nes401" or "Nes403") break;
                    }
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { break; }
            catch(Exception ex) { log.LogWarning("NES durum kontrolü tamamlanamadı. {Tip}",ex.GetType().Name); }
        }
    }
}
