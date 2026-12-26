using api_kiralama.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace api_kiralama.Services.Fatura;

public sealed class NesPanelKaydi
{
    [System.ComponentModel.DataAnnotations.Schema.DatabaseGenerated(System.ComponentModel.DataAnnotations.Schema.DatabaseGeneratedOption.None)]
    public int Id {get;set;}=1;
    [ConcurrencyCheck] public int Surum {get;set;}
    [MaxLength(8)] public string Ortam {get;set;}="Test";
    public bool Aktif {get;set;}
    public bool DurumTakibi {get;set;}
    public DateTime DegisimUtc {get;set;}
    [MaxLength(64)] public string Degistiren {get;set;}="";
    public List<NesProfilKaydi> Profiller {get;set;}=[];
}
public sealed class NesProfilKaydi
{
    [Key,MaxLength(8)] public string Ortam {get;set;}="";
    public int NesPanelKaydiId {get;set;}=1;
    [JsonIgnore] public string Sifreli {get;set;}="";
    public string Bilgi {get;set;}="";
    public DateTime? SonKontrolUtc {get;set;}
    public NesProfil Oku()=>JsonSerializer.Deserialize<NesProfil>(Bilgi)!;
}
public sealed record NesProfil(int Kdv, string? FaturaSerisi,string? ArsivSerisi,string? Gonderici,
    Taraf Satici,bool GelenAktif,bool GonderimAcik);
public sealed record NesDegisiklik(int Surum,string Ortam,bool Aktif,bool DurumTakibi,NesProfil Profil,
    string? ApiKey,bool AnahtariSil,string? Onay);

public sealed class NesPanel(AppDbContext db,IConfiguration config,IDataProtectionProvider keys)
{
    IDataProtector Koruma(string ortam)=>keys.CreateProtector("Nastaria.Nes.ApiKey.v1",ortam);
    public bool MaliOnay=>config.GetValue<bool>("Nes:Canli:MaliOnay");
    public bool Yetkili(string id)=>int.TryParse(id,out var n)&&n>0&&config.GetValue<int?>("Nes:YoneticiId")==n;
    public static void Kontrol(string ortam)
    {
        if(ortam is not ("Test" or "Canli"))throw FaturaHatasi.Veri("Geçersiz ortam.");
    }
    public NesPanelKaydi Getir()
    {
        var kayit=db.Set<NesPanelKaydi>().Include(x=>x.Profiller).SingleOrDefault(x=>x.Id==1);
        if(kayit!=null)return kayit;
        var n=config.GetSection("Nes");
        var k=new NesPanelKaydi{Ortam=n["Ortam"]??"Test",Aktif=n.GetValue<bool>("Aktif"),
            DurumTakibi=n.GetValue("DurumTakibi",true)};
        Kontrol(k.Ortam);
        foreach(var ortam in new[]{"Test","Canli"})
        {
            var v=n.GetSection(ortam);
            var p=new NesProfil(v.GetValue("Kdv",20),v["FaturaSerisi"],v["ArsivSerisi"],v["Gonderici"],
                v.GetSection("Satici").Get<Taraf>()??new Taraf(),v.GetValue("GelenAktif",true),
                ortam=="Test"?v.GetValue("GonderimAcik",true):v.GetValue<bool>("GonderimAcik")&&v["Kdv"]!=null);
            k.Profiller.Add(new(){Ortam=ortam,Bilgi=JsonSerializer.Serialize(p)});
        }
        return k;
    }
    public string Anahtar(NesPanelKaydi k,NesProfilKaydi p)
    {
        if(k.Surum==0)return config[$"Nes:{p.Ortam}:ApiKey"]?.Trim()??"";
        if(p.Sifreli=="")return "";
        try{return Koruma(p.Ortam).Unprotect(p.Sifreli);}
        catch(CryptographicException){throw FaturaHatasi.Ayar("NES anahtarı açılamadı. Data Protection anahtar dizinini kontrol edin.");}
    }
    public NesAyar Anlik()
    {
        var k=Getir();
        var r=k.Profiller.Single(x=>x.Ortam==k.Ortam);
        try{return new NesAyar(k,r.Oku(),Anahtar(k,r),MaliOnay);}
        catch(FaturaHatasi e) when(e.Kod=="EksikAyar")
        {
            // Keep access to the management page so the owner can replace a lost key.
            return new NesAyar(k,r.Oku(),"",false){AnahtarAcmaHatasi=true};
        }
    }
    public object Goster(NesPanelKaydi k)=>new{
        k.Surum,k.Ortam,k.Aktif,k.DurumTakibi,k.DegisimUtc,k.Degistiren,MaliOnay,
        profiller=k.Profiller.Select(r=>new{r.Ortam,profil=r.Oku(),r.SonKontrolUtc,
            anahtarVar=k.Surum==0?Anahtar(k,r)!="":r.Sifreli!=""}).ToArray()
    };
    public async Task Kaydet(NesPanelKaydi k,NesDegisiklik d,string id,string secret,bool checkedRemote,CancellationToken ct)
    {
        var r=k.Profiller.Single(x=>x.Ortam==d.Ortam);
        if(k.Surum==0)
        {
            foreach(var other in k.Profiller.Where(x=>x!=r)){
                var old=Anahtar(k,other);
                if(old!="")other.Sifreli=Koruma(other.Ortam).Protect(old);
            }
            db.Add(k);
        }
        r.Bilgi=JsonSerializer.Serialize(d.Profil);
        r.Sifreli=secret.Length==0?"":Koruma(d.Ortam).Protect(secret);
        r.SonKontrolUtc=checkedRemote?DateTime.UtcNow:null;
        k.Ortam=d.Ortam;k.Aktif=d.Aktif;k.DurumTakibi=d.DurumTakibi;
        k.Degistiren=id;k.DegisimUtc=DateTime.UtcNow;k.Surum++;
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateConcurrencyException){throw FaturaHatasi.Cakisma("Ayarlar değişti. Yeniden yükleyin.");}
        catch(DbUpdateException e) when(e.InnerException is MySqlConnector.MySqlException {Number:1062})
        {throw FaturaHatasi.Cakisma("Ayarlar daha önce oluşturuldu. Yeniden yükleyin.");}
    }
}
