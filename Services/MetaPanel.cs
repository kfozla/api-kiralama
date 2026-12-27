using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

// İstek boyunca aynı ayarlar kullanılır. Bu nesne API yanıtı olarak dönülmez.
public sealed class MetaProfil
{
    public string AppId { get; init; } = "";
    public string AppSecret { get; init; } = "";
    public string GraphVersion { get; init; } = "v27.0";
    public string InstagramConfigId { get; init; } = "";
    public string WhatsAppConfigId { get; init; } = "";
    public string InstagramVerify { get; init; } = "";
    public string WhatsAppVerify { get; init; } = "";
    public string RedirectUri { get; init; } = "";
    public string FrontendUrl { get; init; } = "";
    public bool HumanAgentEnabled { get; init; }
    public bool WhatsAppOAuthAcik { get; init; }
    public string PhoneNumberId { get; init; } = "";
    public string ManuelToken { get; init; } = "";

    // İlk kayda kadar farklı ortam değerlerini yanlışlıkla birbirinin yerine kullanma.
    [JsonIgnore] internal IConfiguration? Eski { get; init; }
    [JsonIgnore] public int Surum { get; set; }
    [JsonIgnore] public bool Cakisma { get; init; }
    [JsonIgnore] public string IgImza => Eski == null ? AppSecret : Eski["Instagram:AppSecret"] ?? "";
    [JsonIgnore] public string WaImza => Eski == null ? AppSecret : Eski["WhatsApp:AppSecret"] ?? "";
    [JsonIgnore] public string IgSurum => Eski == null ? GraphVersion : Eski["Instagram:GraphVersion"] ?? "v27.0";
    [JsonIgnore] public string WaSurum => Eski == null ? GraphVersion : Eski["WhatsApp:GraphVersion"] ?? "v27.0";

    public bool Manuel(string id) => !string.IsNullOrWhiteSpace(ManuelToken) &&
        !string.IsNullOrEmpty(PhoneNumberId) && id == PhoneNumberId;

    public MetaGiris Giris(bool wa)
    {
        var section = wa ? "WhatsAppOAuth" : "MetaOAuth";
        return new MetaGiris
        {
            AppId = Eski == null ? AppId : Eski[$"{section}:AppId"] ?? "",
            Secret = Eski == null ? AppSecret : Eski[$"{section}:AppSecret"] ?? "",
            Version = Eski?[$"{section}:GraphVersion"] ?? GraphVersion,
            ConfigId = wa ? WhatsAppConfigId : InstagramConfigId,
            RedirectUri = RedirectUri,
            Acik = wa ? WhatsAppOAuthAcik : RedirectUri.Length > 0 && FrontendUrl.Length > 0
        };
    }
}

public sealed class MetaGiris
{
    public required string AppId { get; init; }
    public required string Secret { get; init; }
    public required string Version { get; init; }
    public required string ConfigId { get; init; }
    public required string RedirectUri { get; init; }
    public bool Acik { get; init; }
    public bool Hazir => Acik && AppId.Length > 0 && Secret.Length > 0 &&
        ConfigId.Length > 0 && MetaPanel.GecerliSurum(Version);
    public string ApiBase => Hazir ? $"https://graph.facebook.com/{Version}"
        : throw new InvalidOperationException("Meta OAuth ayarları eksik.");
}

public sealed class MetaForm
{
    [Required, Range(0, int.MaxValue)] public int? Surum { get; init; }
    [Required, MaxLength(32)] public string AppId { get; init; } = "";
    [Required, MaxLength(12)] public string GraphVersion { get; init; } = "";
    [MaxLength(32)] public string? InstagramConfigId { get; init; }
    [MaxLength(32)] public string? WhatsAppConfigId { get; init; }
    [MaxLength(512)] public string? RedirectUri { get; init; }
    [MaxLength(512)] public string? FrontendUrl { get; init; }
    [Required] public bool? HumanAgentEnabled { get; init; }
    [Required] public bool? WhatsAppOAuthAcik { get; init; }
    [MaxLength(64)] public string? PhoneNumberId { get; init; }
    [MaxLength(512)] public string? AppSecret { get; init; }
    [MaxLength(512)] public string? InstagramVerify { get; init; }
    [MaxLength(512)] public string? WhatsAppVerify { get; init; }
    [MaxLength(8192)] public string? ManuelToken { get; init; }
    public bool ManuelSil { get; init; }
}

public sealed class MetaHata(string message) : Exception(message);

public sealed class MetaPanel(AppDbContext db, IConfiguration env, IDataProtectionProvider keys,
    IHttpClientFactory clients)
{
    private readonly IDataProtector koruma = keys.CreateProtector("Nastaria.Meta.Profil.v1");
    private MetaAyar? kayit;
    private MetaProfil? profil;
    public bool Yetkili(long id) => id > 0 &&
        long.TryParse(env["Meta:YoneticiId"], out var yetkili) && yetkili == id;
    public static bool GecerliSurum(string s) => Regex.IsMatch(s, @"\Av[1-9][0-9]{0,2}\.[0-9]{1,2}\z");
    private static bool Var(string? s) => !string.IsNullOrWhiteSpace(s);
    private static string Temiz(string? s) => s?.Trim() ?? "";
    private MetaProfil Ortam()
    {
        string Al(string key) => Temiz(env[key]);
        string[] Farkli(params string[] alanlar) =>
            alanlar.Select(Al).Where(Var).Distinct(StringComparer.Ordinal).ToArray();
        var ids = Farkli("MetaOAuth:AppId","WhatsAppOAuth:AppId");
        var secrets = Farkli("MetaOAuth:AppSecret","WhatsAppOAuth:AppSecret",
            "Instagram:AppSecret","WhatsApp:AppSecret");
        var versions = Farkli("MetaOAuth:GraphVersion","WhatsAppOAuth:GraphVersion",
            "Instagram:GraphVersion","WhatsApp:GraphVersion");
        return new MetaProfil
        {
            Eski = env, Cakisma = ids.Length > 1 || secrets.Length > 1 || versions.Length > 1,
            AppId = ids.FirstOrDefault() ?? "", AppSecret = secrets.FirstOrDefault() ?? "",
            GraphVersion = versions.FirstOrDefault() ?? "v27.0",
            InstagramConfigId = Al("MetaOAuth:ConfigId"), WhatsAppConfigId = Al("WhatsAppOAuth:ConfigId"),
            InstagramVerify = Al("Instagram:WebhookVerifyToken"), WhatsAppVerify = Al("WhatsApp:WebhookVerifyToken"),
            RedirectUri = Al("MetaOAuth:RedirectUri"), FrontendUrl = Al("MetaOAuth:FrontendUrl").TrimEnd('/'),
            HumanAgentEnabled = env.GetValue<bool>("Instagram:HumanAgentEnabled"),
            WhatsAppOAuthAcik = Var(Al("WhatsAppOAuth:ConfigId")),
            PhoneNumberId = Al("WhatsApp:LegacyPhoneNumberId"), ManuelToken = Al("WhatsApp:AccessToken")
        };
    }

    public async Task<MetaProfil> Oku(CancellationToken ct)
    {
        if (profil != null) return profil;
        kayit = await db.MetaAyarlari.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (kayit == null) return profil = Ortam();
        var a = JsonSerializer.Deserialize<MetaProfil>(koruma.Unprotect(kayit.ProfilSifreli))
            ?? throw new CryptographicException();
        a.Surum = kayit.Surum;
        return profil = a;
    }

    public object Goster(MetaProfil a) => new
    {
        a.Surum, a.Cakisma, a.AppId, a.GraphVersion, a.InstagramConfigId, a.WhatsAppConfigId,
        a.RedirectUri, a.FrontendUrl, a.HumanAgentEnabled, a.WhatsAppOAuthAcik, a.PhoneNumberId,
        appSecretVar = Var(a.AppSecret), instagramVerifyVar = Var(a.InstagramVerify),
        whatsAppVerifyVar = Var(a.WhatsAppVerify), manuelTokenVar = Var(a.ManuelToken),
        instagramHazir = a.Giris(false).Hazir, whatsAppHazir = a.Giris(true).Hazir,
        degistiren = kayit?.Degistiren,
        degisimUtc = kayit == null ? (DateTime?)null : DateTime.SpecifyKind(kayit.DegisimUtc, DateTimeKind.Utc)
    };

    // İzinli hedefleri panelin kendisi genişletemez.
    private string Hedef(string? giris, bool callback)
    {
        var url = Temiz(giris);
        if (!callback) url = url.TrimEnd('/');
        if (!Var(url)) return "";
        var origins = callback ? env["Meta:ApiOrigins"] ?? "https://api.goksoft.com"
                               : env["Meta:PanelOrigins"] ?? "https://admin.goksoft.com";
        var yol = callback ? "/api/instagram/oauth/callback" : "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            u.UserInfo.Length > 0 || !origins.Split(',', StringSplitOptions.TrimEntries)
                .Any(o => url == o.TrimEnd('/') + yol))
            throw new MetaHata(callback ? "Callback adresini ve sunucudaki izinli API adreslerini kontrol edin."
                : "Panel adresini ve sunucudaki izinli panel adreslerini kontrol edin.");
        return url;
    }

    public MetaProfil Hazirla(MetaProfil a, MetaForm f)
    {
        static string Koru(string? yeni, string eski)
        {
            if (!Var(yeni)) return eski;
            var s = Temiz(yeni);
            if (s.Any(char.IsControl) || s.Any(char.IsWhiteSpace))
                throw new MetaHata("Gizli değerleri boşluk, satır sonu ve Bearer öneki olmadan girin.");
            return s;
        }
        static string Id(string? value)
        {
            var id = Temiz(value);
            if (!id.All(char.IsAsciiDigit)) throw new MetaHata("ID alanlarında sadece rakam kullanın.");
            return id;
        }
        if (a.Cakisma)
            throw new MetaHata("EC2 üzerinde farklı App ID, App Secret veya Graph sürümleri var. Tek uygulama kullanıldığını doğrulayıp ortam değerlerini eşitleyin.");
        var app = Id(f.AppId);
        if (app != a.AppId && !Var(f.AppSecret)) throw new MetaHata("App ID değiştiğinde yeni App Secret girin.");
        var tel = Id(f.PhoneNumberId);
        if (f.ManuelSil && Var(f.ManuelToken)) throw new MetaHata("Token silme ve değiştirme birlikte yapılamaz.");
        if (!f.ManuelSil && tel != a.PhoneNumberId && !Var(f.ManuelToken))
            throw new MetaHata("Numara değiştiğinde ona ait yeni tokenı girin.");
        var b = new MetaProfil
        {
            AppId = app, AppSecret = Koru(f.AppSecret, a.AppSecret), GraphVersion = Temiz(f.GraphVersion),
            InstagramConfigId = Id(f.InstagramConfigId), WhatsAppConfigId = Id(f.WhatsAppConfigId),
            InstagramVerify = Koru(f.InstagramVerify, a.InstagramVerify),
            WhatsAppVerify = Koru(f.WhatsAppVerify, a.WhatsAppVerify),
            RedirectUri = Hedef(f.RedirectUri,true), FrontendUrl = Hedef(f.FrontendUrl,false),
            HumanAgentEnabled = f.HumanAgentEnabled == true, WhatsAppOAuthAcik = f.WhatsAppOAuthAcik == true,
            PhoneNumberId = f.ManuelSil ? "" : tel,
            ManuelToken = f.ManuelSil ? "" : Koru(f.ManuelToken, a.ManuelToken)
        };
        if (!Var(b.AppId) || !Var(b.AppSecret) || !GecerliSurum(b.GraphVersion))
            throw new MetaHata("App ID, App Secret ve v27.0 biçiminde Graph sürümü gerekli.");
        if ((Var(b.InstagramConfigId) || a.Giris(false).Hazir) && !b.Giris(false).Hazir)
            throw new MetaHata("Instagram girişi için Config ID, callback ve panel adresleri gerekli.");
        if (b.WhatsAppOAuthAcik && !b.Giris(true).Hazir)
            throw new MetaHata("WhatsApp OAuth için Config ID girin veya OAuth girişini kapatın.");
        if (Var(b.PhoneNumberId) != Var(b.ManuelToken))
            throw new MetaHata("WhatsApp için Phone Number ID ile manuel token birlikte gerekli.");
        return b;
    }

    public async Task<string?> Dogrula(MetaProfil b, CancellationToken ct)
    {
        if (!b.Manuel(b.PhoneNumberId)) throw new MetaHata("Manuel WhatsApp bağlantısı tanımlı değil.");
        using var http = clients.CreateClient("MetaKontrol");
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://graph.facebook.com/{b.GraphVersion}/{b.PhoneNumberId}?fields=id,display_phone_number");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", b.ManuelToken);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new MetaHata($"Meta numara erişimini doğrulamadı (HTTP {(int)res.StatusCode}). Tokenı, numara ID’sini ve okuma izinlerini kontrol edin.");
        using var data = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = data.RootElement;
        if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
            id.GetString() != b.PhoneNumberId) throw new MetaHata("Meta farklı bir numara döndürdü.");
        return root.TryGetProperty("display_phone_number", out var no) && no.ValueKind == JsonValueKind.String
            ? no.GetString() : null;
    }

    public async Task Kaydet(MetaProfil a, MetaProfil b, long kim, CancellationToken ct, bool tokenGirildi = false)
    {
        // Mevcut EC2 bağlantısını aktarmak için yeni bir izin isteme.
        // Değişen manuel bağlantılarda numara erişimini kayıt öncesi doğrula.
        if (b.Manuel(b.PhoneNumberId))
        {
            var hesap = await db.WhatsAppAccounts.SingleOrDefaultAsync(x => x.PhoneNumberId == b.PhoneNumberId, ct);
            var degisti = a.PhoneNumberId != b.PhoneNumberId || a.ManuelToken != b.ManuelToken;
            if ((degisti || tokenGirildi) && hesap != null && Var(hesap.AccessTokenEncrypted))
                throw new MetaHata("Bu numarada OAuth kayıtlı. Manuel token OAuth bağlantısının üzerine yazılamaz.");
            if (degisti || hesap == null || tokenGirildi)
            {
                var numara = await Dogrula(b,ct);
                if (hesap == null)
                {
                    hesap = new WhatsAppAccount { PhoneNumberId = b.PhoneNumberId };
                    db.WhatsAppAccounts.Add(hesap);
                }
                // Yalnızca açıkça girilmiş ve doğrulanmış manuel token pasif hesabı etkinleştirir.
                if (!hesap.IsActive && !tokenGirildi) throw new MetaHata("Pasif hesabı etkinleştirmek için tokenı tekrar girin.");
                hesap.IsActive = true;
                if (numara?.Length <= 40) hesap.DisplayPhoneNumber = numara;
            }
        }
        if (kayit == null) db.MetaAyarlari.Add(kayit = new MetaAyar());
        else db.MetaAyarlari.Attach(kayit);
        kayit.ProfilSifreli = koruma.Protect(JsonSerializer.Serialize(b));
        kayit.Surum++;
        kayit.Degistiren = kim;
        kayit.DegisimUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        b.Surum = kayit.Surum;
        profil = b;
    }
}
