using api_kiralama.Services.Fatura;
using api_kiralama.Services.AiSatis;
using System.Text;
using System.Text.Json.Serialization;
using api_kiralama.Data;
using api_kiralama.Repositories;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

using Amazon;
using Amazon.S3;
using api_kiralama.Hubs;
using api_kiralama.Services.VillaOtomasyon;
using Microsoft.AspNetCore.DataProtection;

namespace api_kiralama;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);


        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode =
                StatusCodes.Status429TooManyRequests;

            options.AddPolicy("login", context =>
            {
                var ip = context.Connection.RemoteIpAddress?
                    .MapToIPv4()
                    .ToString() ?? "unknown";

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"login:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }
                );
            });

            options.AddPolicy("refresh", context =>
            {
                var ip = context.Connection.RemoteIpAddress?
                    .MapToIPv4()
                    .ToString() ?? "unknown";

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"refresh:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }
                );
            });

            PublicApiLimit.Ekle(options);

            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode =
                    StatusCodes.Status429TooManyRequests;

                context.HttpContext.Response.ContentType =
                    "application/json";

                context.HttpContext.Response.Headers.RetryAfter = "60";

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new
                    {
                        message = context.HttpContext.Request.Path.StartsWithSegments("/api/public")
                            ? "Çok fazla istek. Lütfen bir dakika sonra yeniden deneyin."
                            : "Çok fazla giriş denemesi. Lütfen biraz sonra tekrar deneyin."
                    },
                    cancellationToken
                );
            };
        });


        builder.Services.AddSingleton<IAmazonS3>(_ =>
            new AmazonS3Client(RegionEndpoint.EUNorth1));

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        builder.Services.AddScoped<EmlakFotografS3Service>();
        builder.Services.AddScoped<EmlakOzellikS3Service>();
        builder.Services.AddScoped<BankaHesabiS3Service>();

        builder.Services.AddScoped<UserService>();
        builder.Services.AddScoped<JwtService>();
        builder.Services.AddScoped<EmlakSahibiService>();
        builder.Services.AddScoped<EmlakOzellikService>();
        builder.Services.AddScoped<EmlakTanimService>();
        builder.Services.AddScoped<WebService>();
        builder.Services.AddScoped<MusteriKatalog>();
        builder.Services.AddScoped<TalepService>();
        builder.Services.AddScoped<EmlakService>();
        builder.Services.AddScoped<api_kiralama.Services.Seo.SeoService>();
        builder.Services.AddScoped<api_kiralama.Services.Seo.SeoAi>();
        builder.Services.AddHostedService<api_kiralama.Services.Seo.SeoInitializer>();
        builder.Services.AddScoped<BolgeService>();

        builder.Services.AddScoped<UserRepository>();
        builder.Services.AddScoped<EmlakSahibiRepository>();
        builder.Services.AddScoped<EmlakOzellikRepository>();
        builder.Services.AddScoped<EmlakRepository>();
        builder.Services.AddScoped<BolgeRepository>();


        builder.Services.AddScoped<EmlakFiyatRepository>();
        builder.Services.AddScoped<EmlakBlokeTarihRepository>();
        builder.Services.AddScoped<RezervasyonRepository>();
        builder.Services.AddScoped<EmlakTakvimRepository>();
        builder.Services.AddScoped<IsletmeAyarlariRepository>();
        builder.Services.AddScoped<EmlakFotografRepository>();
        builder.Services.AddScoped<AnasayfaBolumRepository>();


        builder.Services.AddScoped<EmlakTakvimLock>();
        builder.Services.AddScoped<EmlakFiyatService>();
        builder.Services.AddScoped<EmlakBlokeTarihService>();
        builder.Services.AddScoped<RezervasyonService>();
        builder.Services.AddScoped<EmlakTakvimService>();
        builder.Services.AddScoped<IsletmeAyarlariService>();
        builder.Services.AddScoped<DashboardService>();
        builder.Services.AddScoped<EmlakFotografService>();


        builder.Services.AddScoped<HtmlContentService>();

        builder.Services.AddScoped<SayfaIcerigiService>();

        builder.Services.AddScoped<SikcaSorulanSoruService>();

        builder.Services.AddScoped<BankaHesabiService>();


        builder.Services.AddScoped<AnasayfaBolumService>();
        
        
        builder.Services.AddScoped<EmlakPaylasimRepository>();
        builder.Services.AddScoped<EmlakPaylasimService>();
        
        builder.Services.AddScoped<MuhasebeRepository>();
        builder.Services.AddScoped<MuhasebeService>();
        
        builder.Services.AddScoped<MetaPanel>();
        builder.Services.AddHttpClient("MetaKontrol", c => c.Timeout = TimeSpan.FromSeconds(12))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();

        builder.Services.AddScoped<WhatsAppWebhookProcessor<AppDbContext>>();
        
        builder.Services.AddHttpClient<WhatsAppMessagingService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        builder.Services.AddScoped<WhatsAppTokenProtector>();
        builder.Services.AddHttpClient<WhatsAppOAuthService>(
            client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
            }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        builder.Services.AddScoped<WhatsAppAccountTokenService>();
        builder.Services.AddHttpClient<WhatsAppAccountHealthService>();
        builder.Services.AddHttpClient<WhatsAppPhoneRegistrationService>();
        
        builder.Services.AddScoped<InstagramWebhookProcessor>();
        builder.Services.AddHttpClient<InstagramProfileService>();
        
        builder.Services.AddHttpClient<InstagramMessagingService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        builder.Services.AddSignalR();
        
        builder.Services.AddDataProtection()
            .SetApplicationName("GoksoftInstagram")
            .PersistKeysToFileSystem(
                new DirectoryInfo(
                    "/var/lib/goksoft/dataprotection-keys"));

        builder.Services.AddScoped<InstagramTokenProtector>();
        builder.Services.AddScoped<InstagramAccountTokenService>();

        builder.Services.AddHttpClient<InstagramOAuthService>(
            client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
            }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        
        builder.Services.AddScoped<GiderService>();
        builder.Services.AddScoped<SabitGiderService>();
        builder.Services.AddScoped<KarZararService>();
        builder.Services.AddScoped<EmlakIndirimRepository>();
        builder.Services.AddScoped<EmlakIndirimService>();
        
        builder.Services.AddScoped<RaporService>();
        builder.Services.AddScoped<RaporExcelService>();
        
        //ical
        
        builder.Services.AddScoped<EmlakIcalService>();

        builder.Services.AddHttpClient("ical", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.UserAgent.ParseAdd(
                    "GoksoftIcalSync/1.0");
            })
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = false
                });

        builder.Services.AddHostedService<IcalSyncWorker>();
        
        //netgsm
        builder.Services.AddHttpClient("Netgsm", c => c.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false
            }).RemoveAllLoggers();
        builder.Services.AddScoped<NetgsmPanel>();
        builder.Services.AddScoped<SmsAutomationService>();
        builder.Services.AddHostedService<SmsDispatchWorker>();
        builder.Services.AddHostedService<SmsReminderWorker>();
        
        
        
        builder.Services.AddScoped<PortfoyExcelService>();
        
        builder.Services.AddScoped<EmlakTopluFiyatService>();
        builder.Services.AddScoped<EmlakTopluDuzenlemeService>();
        builder.Services.AddScoped<EmlakTopluTakvimService>();
        
        builder.Services.AddVillaOtomasyon();
        builder.Services.AddScoped<api_kiralama.Services.YapayZeka.AiPanel>();
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<api_kiralama.Services.YapayZeka.AiSayac>();
        builder.Services.AddNesFatura();




        builder.Services.AddControllers()
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
            });


        // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(c =>
        {


            c.SwaggerDoc("v1", new() { Title = "api_kiralama", Version = "v1" });

            c.AddSecurityDefinition("Bearer",new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
                Scheme = "Bearer",
                BearerFormat = "JWT",
                In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\""
            });

            c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
            {
                {
                    new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Reference = new Microsoft.OpenApi.Models.OpenApiReference
                        {
                            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    new string[] {}
                }
            });

        });
        //JWT
        var jwtSettings = builder.Configuration.GetSection("Jwt");
        var secretKey = jwtSettings["Secret"];

        
        builder.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme =
                    JwtBearerDefaults.AuthenticationScheme;

                options.DefaultChallengeScheme =
                    JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,

                    ValidIssuer = jwtSettings["Issuer"],
                    ValidAudience = jwtSettings["Issuer"],

                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(secretKey)),

                    ClockSkew = TimeSpan.Zero
                };

                // SignalR WebSocket bağlantısı için JWT desteği
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken =
                            context.Request.Query["access_token"];

                        var path = context.HttpContext.Request.Path;

                        // Query string'deki token'ı yalnızca
                        // SignalR Hub endpoint'inde kabul et.
                        if (!string.IsNullOrEmpty(accessToken) &&
                            path.StartsWithSegments("/hubs/operations"))
                        {
                            context.Token = accessToken;
                        }

                        return Task.CompletedTask;
                    }
                };
            });


        builder.Services.AddScoped<MesajIzleyici>();
        builder.Services.AddScoped<SatisAyarServisi>();
        builder.Services.AddScoped<INiyetOkuyucu, NiyetOkuyucu>();
        builder.Services.AddScoped<ISatisGonderici, MetaGonderici>();
        builder.Services.AddScoped<VillaTeklifServisi>();
        builder.Services.AddScoped<SatisMotoru>();
        builder.Services.AddScoped<KanalMesajServisi>();
        builder.Services.AddScoped<SatisIsleyici>();
        builder.Services.AddHostedService<SatisWorker>();

        builder.Services.AddDbContext<AppDbContext>((provider, options) =>
            options.AddInterceptors(provider.GetRequiredService<MesajIzleyici>()).UseMySql(
                builder.Configuration.GetConnectionString("DefaultConnection"),
                new MySqlServerVersion(new Version(8, 4, 0))
            ));
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("CorsPolicy", policyBuilder =>
                policyBuilder
                    .WithOrigins(
                        "http://localhost:3000",
                        "https://admin.goksoft.com"
                    )
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .AllowCredentials());
        });

        var app = builder.Build();
        // Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        app.UseHttpsRedirection();
        app.UseStaticFiles();
        app.UseCors("CorsPolicy");
        // Yalnız açıkça yapılandırılan son proxy'nin eklediği tek IP'ye güven.
        if (System.Net.IPAddress.TryParse(builder.Configuration["PublicApi:TrustedProxy"], out var proxy))
        {
            var forwarded = new ForwardedHeadersOptions
            {
                ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor,
                ForwardLimit = 1
            };
            forwarded.KnownNetworks.Clear();
            forwarded.KnownProxies.Clear();
            forwarded.KnownProxies.Add(proxy);
            app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api/public"),
                branch => branch.UseForwardedHeaders(forwarded));
        }
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        
        app.MapControllers();
        app.MapHub<OperationsHub>("/hubs/operations");
        
        app.Run();
    }
}