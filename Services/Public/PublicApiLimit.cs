using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace api_kiralama.Services;

public static class PublicApiLimit
{
    public static void Ekle(RateLimiterOptions options)
    {
        foreach (var (policy, limit) in new[] { ("katalog", 240), ("site-form", 6) })
        {
            options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
                $"{policy}:{context.Connection.RemoteIpAddress}", _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = limit,
                    QueueLimit = 0
                }));
        }
    }
}
