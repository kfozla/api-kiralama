using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services.VillaOtomasyon;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.YapayZeka;

public sealed class AiLimitHatasi(string message) : InvalidOperationException(message);

public sealed record AiTarife(string Model, decimal Giris, decimal Onbellek, decimal Cikis)
{
    public const decimal Birim = 10_000_000_000m;
    public static decimal Usd(long tutar) => tutar / Birim;
    public static bool GecerliModel(string? model) => model is not null &&
        !model.StartsWith("sk-",StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9_.:-]{0,127}\z");
    public bool Gecerli() => GecerliModel(Model) && Giris>0 && Cikis>0 && Onbellek<=Giris &&
        new[] { Giris, Onbellek, Cikis }.All(n=>n>=0 && n<=1000 && decimal.Round(n,4)==n);

    // USD / 1 milyon metin tokenı. Yalnız standart tarife. Özel sözleşmeler panelden değiştirilebilir.
    public static readonly AiTarife[] Varsayilan =
    [
        new("gpt-5.4-mini",.75m,.075m,4.5m),
        new("gpt-5.4-nano",.20m,.02m,1.25m),
        new("gpt-5-mini",.25m,.025m,2m),
        new("gpt-4.1-mini",.40m,.10m,1.60m),
        new("gpt-4o-mini",.15m,.075m,.60m)
    ];

    public static AiTarife[] Oku(AiButce b) => Varsayilan
        .Concat(JsonSerializer.Deserialize<AiTarife[]>(b.Tarifeler) ?? [])
        .GroupBy(x=>x.Model).Select(g=>g.Last()).ToArray();

    public static AiTarife? Bul(AiTarife[] prices,string model)
    {
        var exact = prices.FirstOrDefault(p=>p.Model==model);
        if (exact!=null) return exact;
        var name=Regex.Replace(model,@"-20\d\d-\d\d-\d\d\z","");
        return prices.FirstOrDefault(p=>p.Model==name);
    }
    public void Uygula(AiKullanim r)
    {
        r.GirisFiyati=(long)(Giris*10000);
        r.OnbellekFiyati=(long)(Onbellek*10000);
        r.CikisFiyati=(long)(Cikis*10000);
    }
    public static void Hesapla(AiKullanim r)
    {
        r.Ayrilan=0;
        if (r.GirisFiyati is not long g || r.OnbellekFiyati is not long h || r.CikisFiyati is not long c)
        {
            r.Durum="Fiyatsiz";
            return;
        }
        r.Tutar=checked((r.Giris-r.Onbellek)*g + r.Onbellek*h + r.Cikis*c);
        r.Durum="Olculdu";
    }
}

public sealed class AiSayac(IServiceScopeFactory scopes,TimeProvider clock,ILogger<AiSayac> logger)
{
    private static readonly TimeZoneInfo Tr=TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    public DateTime Yerel => TimeZoneInfo.ConvertTime(clock.GetUtcNow(),Tr).DateTime;
    public static int Ay(DateTime d) => d.Year*100+d.Month;

    // Aynı acentenin uygulama örnekleri arasında yalnızca kısa veritabanı işlemlerini sırala.
    // Harici API çağrısı sırasında işlem veya satır kilidi tutulmaz.
    public static async Task<AiButce> Kilitle(AppDbContext db,CancellationToken ct)
    {
        var n=await db.Set<AiButce>().Where(x=>x.Id==1)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Sira,x=>x.Sira+1),ct);
        if(n!=1)throw new AiLimitHatasi("Bütçe kaydı bulunamadı. Migration durumunu kontrol edin.");
        return await db.Set<AiButce>().SingleAsync(x=>x.Id==1,ct);
    }

    private async Task<AiKullanim> Baslat(string kaynak,string model,int bytes,int maxOutput,CancellationToken ct)
    {
        if(!AiTarife.GecerliModel(model))throw new AiLimitHatasi("Model kimliği geçersiz.");
        await using var scope=scopes.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var b=await Kilitle(db,ct);
        var now=clock.GetUtcNow();
        var tr=TimeZoneInfo.ConvertTime(now,Tr);
        var r=new AiKullanim { BaslamaUtc=now.UtcDateTime,Ay=Ay(tr.DateTime),Gun=tr.Day,Kaynak=kaynak,Model=model };
        var price=AiTarife.Bul(AiTarife.Oku(b),model);
        if(price!=null)
        {
            price.Uygula(r);
            // Geçici ihtiyat payı: JSON bayt sayısı + ek pay, azami çıktı. Kesin token hesabı değildir.
            r.Ayrilan=checked((bytes+512L)*r.GirisFiyati!.Value + (long)maxOutput*r.CikisFiyati!.Value);
        }
        if(b.Durdur)
        {
            if(price==null)throw new AiLimitHatasi("Bu modelin fiyatı tanımlı değil. Kullanım ve maliyet ekranından fiyat girin.");
            var month=db.Set<AiKullanim>().AsNoTracking().Where(x=>x.Ay==r.Ay);
            if(await month.AnyAsync(x=>x.Durum=="Fiyatsiz" ||
                (x.GirisFiyati==null && (x.Durum=="Bekliyor" || x.Durum=="Belirsiz")),ct))
                throw new AiLimitHatasi("Bu ay fiyatı bilinmeyen kullanım var. Kullanım ve maliyet ekranını kontrol edin.");
            var used=await month.SumAsync(x=>x.Tutar+x.Ayrilan,ct);
            if(used+r.Ayrilan>b.LimitSent*100_000_000L)
                throw new AiLimitHatasi("Kalan aylık yapay zekâ bütçesi bu istek için yeterli değil.");
        }
        db.Add(r);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return r;
    }

    private async Task Bitir(AiKullanim r)
    {
        // İstemci bağlantıyı kapatsa bile alınan kullanım bilgisini kaybetme.
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=timeout.Token;
        await using var scope=scopes.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var b=await Kilitle(db,ct);
        if(r.Durum=="Fiyatsiz" && AiTarife.Bul(AiTarife.Oku(b),r.Model) is {} price)
        {
            price.Uygula(r);
            AiTarife.Hesapla(r);
        }
        db.Update(r);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static bool Sayi(JsonElement e,string field,out int value)
    {
        value=0;
        return e.ValueKind==JsonValueKind.Object && e.TryGetProperty(field,out var p) &&
            p.ValueKind==JsonValueKind.Number && p.TryGetInt32(out value) && value>=0;
    }

    private static void Olc(AiKullanim r,byte[] body)
    {
        using var doc=JsonDocument.Parse(body);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("usage",out var u) ||
            !Sayi(u,"prompt_tokens",out var input) || !Sayi(u,"completion_tokens",out var output)) return;
        var cached=0;
        if(u.TryGetProperty("prompt_tokens_details",out var details) && details.ValueKind==JsonValueKind.Object)
            Sayi(details,"cached_tokens",out cached);
        if(cached<0 || cached>input) return;
        r.Giris=input; r.Onbellek=cached; r.Cikis=output;
        AiTarife.Hesapla(r);
    }

    // Chat Completions'ın her denemesi ve araç turu birbirinden bağımsız kaydedilir.
    public async Task<HttpResponseMessage> Gonder(HttpClient http,HttpRequestMessage request,string kaynak,CancellationToken ct)
    {
        var payload=await request.Content!.ReadAsByteArrayAsync(ct);
        using var json=JsonDocument.Parse(payload);
        var model=json.RootElement.GetProperty("model").GetString()!;
        var max=json.RootElement.GetProperty("max_completion_tokens").GetInt32();
        var r=await Baslat(kaynak,model,payload.Length,max,ct);
        r.Durum="Belirsiz";
        HttpResponseMessage? response=null;
        try
        {
            response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            r.HttpKod=(int)response.StatusCode;
            if(!response.IsSuccessStatusCode)
            {
                r.Durum="Hata";
                r.Ayrilan=0;
                return response;
            }
            var content=response.Content;
            var body=await VillaGuvenliWebService.ReadLimitedAsync(content,512*1024,ct);
            var replacement=new ByteArrayContent(body);
            replacement.Headers.ContentType=content.Headers.ContentType;
            response.Content=replacement;
            content.Dispose();
            Olc(r,body);
            return response;
        }
        catch
        {
            response?.Dispose();
            throw;
        }
        finally
        {
            try { await Bitir(r); }
            catch(Exception ex)
            {
                // Başlangıç satırı ve ihtiyat payı saklı kalır. Başarılı dış çağrıyı tekrarlama.
                logger.LogError("AI kullanım kaydı tamamlanamadı. Kayıt {Id}, hata {Tur}",r.Id,ex.GetType().Name);
            }
        }
    }
}
