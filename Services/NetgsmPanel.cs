using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class NetgsmForm
{
    [Required] public int? Surum { get; init; }
    [Required] public bool? Sandbox { get; init; }
    [MaxLength(50)] public string? Baslik { get; init; }
    [MaxLength(128)] public string? Kullanici { get; init; }
    [MaxLength(4096)] public string? Parola { get; init; }
    [MaxLength(8192)] public string? ApiKey { get; init; }
    public bool CanliGonderim { get; init; }
    public string? Onay { get; init; }
}

public sealed class NetgsmHata(string message) : Exception(message);

public sealed class NetgsmPanel(AppDbContext db, IConfiguration config,
    IDataProtectionProvider keys, IHttpClientFactory http)
{
    private readonly IDataProtector test = keys.CreateProtector("Nastaria.Netgsm.Sandbox.v1");
    private readonly IDataProtector live = keys.CreateProtector("Nastaria.Netgsm.Production.v1");
    public bool Izin => config.GetValue<bool>("Netgsm:ProductionAllowed");
    public bool Yetkili(long id) => id > 0 && long.TryParse(config["Netgsm:YoneticiId"], out var izinli) && id == izinli;
    private static bool Dolu(string? s) => !string.IsNullOrWhiteSpace(s);
    private static string? Koru(IDataProtector p, string? s) => Dolu(s) ? p.Protect(s!) : null;

    public async Task<NetgsmAyar> Oku(CancellationToken ct)
    {
        var saved = await db.NetgsmAyarlari.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==1, ct);
        if (saved != null) return saved;
        var sandbox = config.GetValue("Netgsm:Sandbox", true);
        var sender = config["Netgsm:Sender"]?.Trim();
        var user = config["Netgsm:SandboxUsername"]?.Trim() ?? "";
        var password = config["Netgsm:SandboxPassword"];
        // İlk kayıt öncesinde sadece eski test bağlantısı otomatik çalışabilir.
        return new NetgsmAyar
        {
            Sandbox = sandbox,
            Bagli = sandbox && Dolu(user) && Dolu(password),
            TestBaslik = sandbox && Dolu(sender) ? sender! : "TESTHEADER",
            CanliBaslik = sandbox ? "" : sender ?? "",
            TestKullanici = user,
            TestSifreli = Koru(test, password),
            CanliSifreli = Koru(live, config["Netgsm:ProductionApiKey"]?.Trim())
        };
    }

    public static string Baslik(NetgsmAyar a) => a.Sandbox ? a.TestBaslik : a.CanliBaslik;
    public bool Acik(NetgsmAyar a) => a.Bagli && Dolu(Baslik(a)) &&
        (a.Sandbox ? a.TestSifreli != null && Dolu(a.TestKullanici)
         : a.Surum > 0 && Izin && a.CanliGonderim && a.CanliSifreli != null);

    public object Goster(NetgsmAyar a) => new
    {
        a.Surum, a.Sandbox, a.Bagli, a.CanliGonderim, a.TestBaslik, a.CanliBaslik, a.TestKullanici,
        productionAllowed = Izin, gonderimHazir = Acik(a),
        testParolaVar = a.TestSifreli != null, canliAnahtarVar = a.CanliSifreli != null,
        degistiren = a.Surum == 0 ? (long?)null : a.Degistiren,
        degisimUtc = a.Surum == 0 ? (DateTime?)null : DateTime.SpecifyKind(a.DegisimUtc,DateTimeKind.Utc),
        a.TestDogrulamaUtc, a.CanliDogrulamaUtc
    };

    public NetgsmSmsClient Istemci(NetgsmAyar a, bool sandbox)
    {
        var secret = sandbox ? a.TestSifreli : a.CanliSifreli;
        if (secret == null || sandbox && !Dolu(a.TestKullanici))
            throw new NetgsmHata(sandbox ? "Test kullanıcı adı ve parolası gerekli." : "Canlı API anahtarı gerekli.");
        var value = (sandbox ? test : live).Unprotect(secret);
        return new NetgsmSmsClient(http.CreateClient("Netgsm"), sandbox, a.TestKullanici, value,
            sandbox ? a.TestBaslik : a.CanliBaslik, !sandbox && !a.Sandbox && Acik(a));
    }

    // Form yalnız seçili profilin bilgilerini değiştirir. Test isteği veritabanına yazmaz.
    public void Uygula(NetgsmAyar a, NetgsmForm f)
    {
        var sender = f.Baslik?.Trim() ?? "";
        if (sender.Any(char.IsControl)) throw new NetgsmHata("Gönderici başlığı geçersiz.");
        if (f.Sandbox == true)
        {
            if (Dolu(f.ApiKey) || f.CanliGonderim) throw new NetgsmHata("Test profilinde canlı bilgileri kullanılamaz.");
            var user = f.Kullanici?.Trim() ?? "";
            if (user != a.TestKullanici && !Dolu(f.Parola))
                throw new NetgsmHata("Kullanıcı değiştiğinde test parolasını tekrar girin.");
            a.TestKullanici = user;
            a.TestBaslik = sender;
            if (Dolu(f.Parola)) a.TestSifreli = Koru(test, f.Parola);
        }
        else
        {
            if (Dolu(f.Parola) || Dolu(f.Kullanici)) throw new NetgsmHata("Canlı profil yalnızca API anahtarı kullanır.");
            a.CanliBaslik = sender;
            if (Dolu(f.ApiKey)) a.CanliSifreli = Koru(live, f.ApiKey!.Trim());
        }
    }

    public async Task Kaydet(NetgsmAyar a, long kim, CancellationToken ct)
    {
        if (a.Surum == 0) db.Add(a);
        else db.Entry(a).State = EntityState.Modified;
        a.Surum++;
        a.Degistiren = kim;
        a.DegisimUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> Hazirla(SmsGonderim row, CancellationToken ct)
    {
        var a = await Oku(ct);
        row.Sandbox = a.Sandbox;
        row.NetgsmSurum = a.Surum;
        if (Acik(a)) return true;
        Engelle(row, "Netgsm bağlantısı veya gönderim izni kapalı.");
        return false;
    }

    public static void Engelle(SmsGonderim row, string sebep)
    {
        row.Durum = "Blocked";
        row.Hata = sebep;
        row.TamamlanmaUtc = DateTime.UtcNow;
    }

    public bool Uygun(NetgsmAyar a, SmsGonderim row) =>
        a.Surum == row.NetgsmSurum && row.Sandbox == a.Sandbox && Acik(a);

    // Yalnızca bir worker turu boyunca, aynı ortam ve sürüm için token paylaşılır.
    private NetgsmSmsClient? client;
    private (bool Sandbox, int Surum)? profil;
    public async Task<SmsApiResult> Gonder(SmsGonderim row, CancellationToken ct)
    {
        var a = await Oku(ct);
        if (!Uygun(a, row)) return SmsApiResult.Kilit;
        if (client == null || profil != (a.Sandbox, a.Surum))
        {
            client = Istemci(a, a.Sandbox);
            profil = (a.Sandbox, a.Surum);
        }
        async Task<bool> Kontrol(CancellationToken token) =>
            Uygun(await Oku(token), row) &&
            await db.SmsAyarlari.AsNoTracking().AnyAsync(s=>s.Id==1 && s.Aktif, token);
        return await client.SendAsync(row.Telefon, row.Mesaj, "goksoft-sms-" + row.Id, Kontrol, ct);
    }
}
