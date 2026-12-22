using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace api_kiralama.Services.VillaOtomasyon;

public static class VillaOtomasyonRegistration
{
    public static IServiceCollection AddVillaOtomasyon(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
            options.AddFixedWindowLimiter("villa-ai", limiter =>
            {
                limiter.PermitLimit = 6;
                limiter.Window = TimeSpan.FromMinutes(1);
                limiter.QueueLimit = 0;
            }));

        services.AddHttpClient("VillaWeb", client =>
                client.Timeout = TimeSpan.FromSeconds(40))
            .ConfigurePrimaryHttpMessageHandler(VillaGuvenliWebService.CreateHandler)
            .RemoveAllLoggers();

        services.AddHttpClient("VillaOpenAI", client =>
                client.Timeout = TimeSpan.FromSeconds(110))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            }).RemoveAllLoggers();

        services.AddHttpClient("VillaDrive", client =>
                client.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            }).RemoveAllLoggers();

        services.AddScoped<VillaGuvenliWebService>();
        services.AddScoped<VillaBrowserService>();
        services.AddScoped<VillaAiAnalizService>();
        services.AddScoped<VillaOtomasyonService>();
        services.AddScoped<VillaDriveService>();
        services.AddSingleton<VillaDriveKuyruk>();
        services.AddHostedService<VillaDriveAktarWorker>();
        return services;
    }
}