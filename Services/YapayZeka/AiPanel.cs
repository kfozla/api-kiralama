using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using api_kiralama.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.YapayZeka;

public sealed class AiPanelKaydi
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int Id { get; set; } = 1;
    [ConcurrencyCheck] public int Surum { get; set; }
    public long Degistiren { get; set; }
    public DateTime DegisimUtc { get; set; }
    public DateTime? SatisBaslangicUtc { get; set; }
    public bool Aktif { get; set; }
    public string Ayarlar { get; set; } = "";
    public string? OpenAiSifre { get; set; }
    public string? DriveSifre { get; set; }
}

// Yalnız herkese açık olmayan yönetim ekranında gösterilebilen, anahtarsız değerler.
public sealed record AiTercih
{
    [Required, StringLength(128)] public string Model { get; init; } = "";
    [StringLength(128)] public string? VillaModel { get; init; }
    [StringLength(128)] public string? SeoModel { get; init; }
    [StringLength(128)] public string? SatisModel { get; init; }
    public bool Tarayici { get; init; }
    public bool Debug { get; init; }
    [Range(1,24)] public int Ay { get; init; } = 12;
    [Range(60000,600000)] public int Karakter { get; init; } = 600000;
    [Range(20,180)] public int Zaman { get; init; } = 90;
    [Range(16,256)] public int Veri { get; init; } = 96;
    [Range(1,4)] public int Deneme { get; init; } = 3;
    public bool Aktif { get; init; }
    public bool Canli { get; init; }
    [StringLength(400)] public string? Site { get; init; }
    [Required] public string Kapsam { get; init; } = "Yok";
    [Required, MaxLength(500)] public string[] Sohbetler { get; init; } = [];
}

public sealed class AiDegisiklik
{
    [Required] public AiTercih Tercih { get; init; } = null!;
    public int Surum { get; init; }
    [StringLength(2048)] public string? OpenAiKey { get; init; }
    [StringLength(2048)] public string? DriveKey { get; init; }
    public bool OpenAiSil { get; init; }
    public bool DriveSil { get; init; }
    public string? Onay { get; init; }
    public string? SilOnay { get; init; }
    [StringLength(2048)] public string? Klasor { get; init; }
}

// Her HTTP isteği ve her arka plan işi kendi tutarlı ayar kopyasını okur.
public sealed class AiPanel(AppDbContext db, IConfiguration env, IDataProtectionProvider protection)
    : IAsyncActionFilter
{
    private AiPanelKaydi? row;
    private AiTercih? ayar;
    private readonly IDataProtector open = protection.CreateProtector("Nastaria.AiPanel.OpenAI.v1");
    private readonly IDataProtector drive = protection.CreateProtector("Nastaria.AiPanel.Drive.v1");
    internal string SatisKaynak { get; set; } = "Deneme";
    public int Surum => row?.Surum ?? 0;
    public DateTime? Baslangic => row?.SatisBaslangicUtc;
    public AiTercih Ayar => ayar ?? throw new InvalidOperationException("AI ayarları yüklenmedi.");
    public string? OpenAiKey => Oku(open, row?.OpenAiSifre, "OpenAI");
    public string? DriveKey => Oku(drive, row?.DriveSifre, "Drive");
    public string VillaModel => Ayar.VillaModel ?? Ayar.Model;
    public string SeoModel => Ayar.SeoModel ?? Ayar.Model;
    public string SatisModel => Ayar.SatisModel ?? Ayar.Model;
    public bool Yetkili(long id) => id > 0 && long.TryParse(env["YapayZeka:YoneticiId"], out var user) && user == id;
    private string? Oku(IDataProtector p, string? value, string section) => row == null
        ? Temiz(env[$"VillaOtomasyon:{section}:ApiKey"])
        : value == null ? null : p.Unprotect(value);
    public static string? Temiz(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async Task Yukle(CancellationToken ct)
    {
        if (ayar != null) return;
        row = await db.Set<AiPanelKaydi>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (row != null)
        {
            ayar = JsonSerializer.Deserialize<AiTercih>(row.Ayarlar) ?? throw new JsonException();
            return;
        }
        var sohbet = env["AiSatis:AllowedChats"]?.Trim() ?? "";
        var villa = env.GetSection("VillaOtomasyon");
        ayar = new()
        {
            Model = Temiz(villa["OpenAI:Model"]) ?? "",
            SatisModel = Temiz(env["AiSatis:Model"]),
            Tarayici = villa.GetValue<bool>("Browser:Enabled"),
            Debug = villa.GetValue<bool>("Browser:Debug"),
            Ay = Math.Clamp(villa.GetValue("Browser:CalendarMonths", 12), 1, 24),
            Karakter = Math.Clamp(villa.GetValue("Source:CalendarChars", 600000), 60000, 600000),
            Zaman = Math.Clamp(villa.GetValue("Browser:TimeoutSeconds", 90), 20, 180),
            Veri = Math.Clamp(villa.GetValue("Browser:MaxTotalMiB", 96), 16, 256),
            Deneme = Math.Clamp(villa.GetValue("OpenAI:MaxAttempts", 3), 1, 4),
            Aktif = env.GetValue<bool>("AiSatis:Enabled"),
            Canli = env.GetValue<bool>("AiSatis:LiveSend"),
            Site = Temiz(env["AiSatis:CustomerSiteUrl"])?.TrimEnd('/'),
            Kapsam = sohbet switch { "*" => "Tum", "" => "Yok", _ => "Secili" },
            Sohbetler = sohbet == "*" ? [] : sohbet.Split(',', StringSplitOptions.TrimEntries |
                StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray()
        };
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        await Yukle(context.HttpContext.RequestAborted);
        await next();
    }

    public async Task<bool> Guncel(CancellationToken ct) =>
        await db.Set<AiPanelKaydi>().AsNoTracking().Where(x => x.Id == 1)
            .Select(x => x.Surum).SingleOrDefaultAsync(ct) == Surum;

    public object Goster() => new
    {
        Surum, Tercih = Ayar, row?.Degistiren,
        DegisimUtc = row == null ? (DateTime?)null : DateTime.SpecifyKind(row.DegisimUtc, DateTimeKind.Utc),
        OpenAiVar = row == null ? OpenAiKey != null : row.OpenAiSifre != null,
        DriveVar = row == null ? DriveKey != null : row.DriveSifre != null
    };

    public async Task Kaydet(AiTercih t, long kim, string? key, string? driveKey, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var eski = Ayar;
        var degisti = eski.Aktif != t.Aktif || eski.Canli != t.Canli || eski.Kapsam != t.Kapsam ||
            !eski.Sohbetler.Order().SequenceEqual(t.Sohbetler.Order()) || eski.Site != t.Site ||
            SatisModel != (t.SatisModel ?? t.Model) || row == null || key != null && row.OpenAiSifre == null;
        var kayit = row ?? new AiPanelKaydi();
        if (row == null) db.Add(kayit);
        else db.Attach(kayit);
        kayit.Ayarlar = JsonSerializer.Serialize(t);
        kayit.Aktif = t.Aktif;
        kayit.DegisimUtc = now;
        if (degisti) kayit.SatisBaslangicUtc = now;
        kayit.Degistiren = kim;
        kayit.OpenAiSifre = key == null ? null : open.Protect(key);
        kayit.DriveSifre = driveKey == null ? null : drive.Protect(driveKey);
        kayit.Surum++;
        await db.SaveChangesAsync(ct);
        ayar = t;
        row = kayit;
    }
}
