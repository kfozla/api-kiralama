using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.Fatura;

public sealed class FaturaServisi(AppDbContext db, IEBelgeProvider nes, NesAyar ayar)
{
    public IQueryable<FaturaKaydi> Kayitlar => db.Set<FaturaKaydi>()
        .Where(f=>f.Ortam==ayar.Ortam && f.SaticiNo==ayar.Satici.Kimlik);
    public static FaturaAnlik Veri(FaturaKaydi f) => JsonSerializer.Deserialize<FaturaAnlik>(f.Veri)!;
    public async Task<FaturaKaydi> Bul(long id,CancellationToken ct=default) =>
        await Kayitlar.SingleOrDefaultAsync(x=>x.Id==id,ct)
        ?? throw new FaturaHatasi(404,"Bulunamadi","Bu ortamda fatura bulunamadı.");

    static void Surum(FaturaKaydi f,int surum)
    {
        if(surum!=f.Surum) throw FaturaHatasi.Cakisma("Belge değişmiş. Yeniden yükleyin.");
    }
    static void Duzenlenebilir(FaturaKaydi f)
    {
        if(!Durum.Degisebilir(f.Asama)) throw FaturaHatasi.Cakisma("Sadece taslak düzenlenebilir.");
    }

    async Task Kaydet(FaturaKaydi f,string islem,string kim,CancellationToken ct=default)
    {
        f.Surum++;
        f.DegisimUtc=DateTime.UtcNow;
        db.Add(new FaturaIslem { Fatura=f, Kullanici=kim, Asama=f.Asama, Islem=islem });
        // One transaction for both the concurrency token and the audit entry.
        try { await db.SaveChangesAsync(ct); }
        catch(DbUpdateConcurrencyException)
        { throw FaturaHatasi.Cakisma("Eşzamanlı işlem tespit edildi. Belgeyi tekrar sorgulayın."); }
        catch(DbUpdateException e) when(e.InnerException is MySqlConnector.MySqlException {Number:1062})
        { throw FaturaHatasi.Cakisma("İstek veya rezervasyon için daha önce kayıt oluşturulmuş."); }
    }

    public async Task<Rezervasyon> RezervasyonBul(int id,CancellationToken ct)
    {
        var r=await db.Rezervasyonlar.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct)
            ?? throw new FaturaHatasi(404,"RezervasyonYok","Rezervasyon bulunamadı.");
        if(!Dogrula.Uygun(r)) throw FaturaHatasi.Cakisma("Pozitif komisyonlu, onaylı veya tamamlanmış rezervasyon gerekli.");
        return r;
    }

    // Preserve the booking details that affected the draft. Test documents never
    // copy the guest's name or email into the provider request.
    static string RezSurum(Rezervasyon r) =>
        FormattableString.Invariant($"{r.Id}/{r.EmlakId}/{r.GirisTarihi:yyyyMMdd}/{r.CikisTarihi:yyyyMMdd}/{r.UpdatedAt.Ticks}");

    public async Task<FaturaKaydi> Taslak(TaslakIstek t,string kim,CancellationToken ct,long? id=null,int surum=0)
    {
        ayar.Hazir();
        if(t==null || t.IstekId==Guid.Empty) throw FaturaHatasi.Veri("Her yeni taslak için bir istekId (UUID) gerekli.");
        FaturaKaydi f;
        if(id.HasValue)
        {
            f=await Bul(id.Value,ct);
            Surum(f,surum);
            Duzenlenebilir(f);
            if(t.RezervasyonId!=f.RezervasyonId || f.IstekId!=t.IstekId)
                throw FaturaHatasi.Cakisma("Taslağın rezervasyon veya istek kimliği değiştirilemez.");
        }
        else
        {
            var onceki=await Kayitlar.AsNoTracking().SingleOrDefaultAsync(x=>x.IstekId==t.IstekId,ct);
            if(onceki!=null)
            {
                if(Veri(onceki).Istek!=t) throw FaturaHatasi.Cakisma("Bu istek kimliği başka içerikle kullanılmış.");
                return onceki;
            }
            f=new() { Ortam=ayar.Ortam, SaticiNo=ayar.Satici.Kimlik, IstekId=t.IstekId,
                RezervasyonId=t.RezervasyonId, AktifRezervasyonId=t.RezervasyonId };
        }
        Dogrula.TarafKontrol(t.Alici);
        Dogrula.Tarihler(t);
        Dogrula.Metin(t.Not,500,"Not",false);
        if(t.Alici.Kimlik==ayar.Satici.Kimlik) throw FaturaHatasi.Veri("Alıcı ile satıcı aynı olamaz.");
        string? rez=null;
        Hesap hesap;
        string hizmet;
        if(t.RezervasyonId is int rid)
        {
            if(t.ManuelBrut!=null || t.ManuelHizmet!=null)
                throw FaturaHatasi.Veri("Rezervasyonda elle tutar veya hizmet girilemez.");
            if(!id.HasValue && await db.Set<FaturaKaydi>().AnyAsync(x=>x.Ortam==ayar.Ortam && x.AktifRezervasyonId==rid,ct))
                throw FaturaHatasi.Cakisma("Rezervasyona ait aktif bir taslak veya belge var.");
            var r=await RezervasyonBul(rid,ct);
            hesap=Dogrula.Ayir(r.KomisyonTutari,ayar.Kdv);
            hizmet="Villa rezervasyon aracılık hizmeti";
            rez=RezSurum(r);
        }
        else
        {
            Dogrula.Metin(t.ManuelHizmet,250,"Hizmet adı");
            hizmet=t.ManuelHizmet!;
            hesap=Dogrula.Ayir(t.ManuelBrut??0,ayar.Kdv);
        }

        var m=await nes.Sorgula(t.Alici.Kimlik,ct);
        var kutu=Kutu(m,t);
        if(!m.Kayitli && string.IsNullOrWhiteSpace(t.Alici.Eposta))
            throw FaturaHatasi.Veri("Elektronik e-Arşiv teslimi için alıcı e-postası gerekli.");
        var seri=m.Kayitli ? ayar.FaturaSerisi : ayar.ArsivSerisi;
        if(!Regex.IsMatch(seri??"", @"\A[A-Z0-9]{3}\z"))
            throw FaturaHatasi.Ayar("NES portalında tanımlı üç karakterli seri gerekli.");
        if(m.Kayitli && ayar.Gonderici?.StartsWith("urn:mail:", StringComparison.OrdinalIgnoreCase)!=true)
            throw FaturaHatasi.Ayar("e-Fatura için NES gönderici etiketi gerekli.");
        var v=new FaturaAnlik(t,ayar.Satici,seri!,m.Kayitli ? ayar.Gonderici : null,kutu,
            m.Kayitli ? (t.Ticari ? "TICARIFATURA" : "TEMELFATURA") : "EARSIVFATURA",hizmet,rez);
        f.Veri=JsonSerializer.Serialize(v);
        f.Tarih=Dogrula.Bugun;
        f.AliciAdi=t.Alici.Isim;
        f.Belge=m.Kayitli ? NesClient.Fatura : NesClient.Arsiv;
        f.KdvOrani=ayar.Kdv;
        f.Matrah=hesap.Matrah;
        f.Kdv=hesap.Kdv;
        f.Toplam=hesap.Brut;
        f.Asama=Durum.Taslak;
        f.HataKodu=null;
        f.Ubl=UblTr.Olustur(f,v);
        if(!id.HasValue) db.Add(f);
        await Kaydet(f,id.HasValue ? "Duzenlendi" : "Olusturuldu",kim,ct);
        return f;
    }

    static string? Kutu(Mukellef m,TaslakIstek t)
    {
        if(!m.Kayitli)
        {
            if(t.Ticari || !string.IsNullOrEmpty(t.PostaKutusu))
                throw FaturaHatasi.Cakisma("Alıcı e-Fatura kayıtlı değil. Senaryoyu kontrol edin.");
            return null;
        }
        if(string.IsNullOrEmpty(t.PostaKutusu) && m.Kutular.Length==1) return m.Kutular[0];
        if(t.PostaKutusu==null || !m.Kutular.Contains(t.PostaKutusu))
            throw FaturaHatasi.Veri("Mükellef sorgusundaki geçerli posta kutusunu seçin.");
        return t.PostaKutusu;
    }

    public async Task Vazgec(long id,int surum,string kim,CancellationToken ct)
    {
        var f=await Bul(id,ct);
        Surum(f,surum);
        Duzenlenebilir(f);
        f.Asama=Durum.Vazgecildi;
        f.AktifRezervasyonId=null;
        await Kaydet(f,"TaslakKapatildi",kim,ct);
    }

    public async Task<object> Onizle(long id,int surum,string kim,CancellationToken ct)
    {
        var f=await Bul(id,ct);
        Surum(f,surum);
        Duzenlenebilir(f);
        var html=await nes.Onizle(f,ct);
        f.Asama=Durum.Hazir;
        f.HataKodu=null;
        await Kaydet(f,"Onizleme",kim,ct);
        return new {f.Surum,f.ETTN,f.Toplam,f.Ortam,htmlBase64=html};
    }

    public async Task<FaturaKaydi> Gonder(long id,GonderIstek g,string kim,CancellationToken ct)
    {
        ayar.Onayla(g.Onay,"GONDER");
        var f=await Bul(id,ct);
        Surum(f,g.Surum);
        if(f.Asama!=Durum.Hazir || f.ETTN!=g.Ettn || f.Toplam!=g.Toplam)
            throw FaturaHatasi.Cakisma("Son önizlemenin ETTN, sürüm ve tutarını doğrulayın.");
        var v=Veri(f);
        var m=await nes.Sorgula(v.Istek.Alici.Kimlik,ct);
        if(f.Tarih!=Dogrula.Bugun || v.Satici!=ayar.Satici || f.KdvOrani!=ayar.Kdv ||
            m.Kayitli!=(f.Belge==NesClient.Fatura) || v.Kutu!=Kutu(m,v.Istek) ||
            v.Seri!=(m.Kayitli ? ayar.FaturaSerisi : ayar.ArsivSerisi) ||
            (m.Kayitli && v.Gonderici!=ayar.Gonderici))
            throw FaturaHatasi.Cakisma("Tarih, ayar veya mükellefiyet değişti. Taslağı güncelleyip tekrar önizleyin.");

        await using(var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct))
        {
            if(f.RezervasyonId is int rid)
            {
                var r=await RezervasyonBul(rid,ct);
                if(r.KomisyonTutari!=f.Toplam || v.RezervasyonSurumu!=RezSurum(r))
                    throw FaturaHatasi.Cakisma("Rezervasyon değişti. Taslağı güncelleyip tekrar önizleyin.");
            }
            f.Asama=Durum.Gonderiliyor;
            f.SorguUtc=DateTime.UtcNow.AddMinutes(2);
            await Kaydet(f,"GonderimBasladi",kim,ct);
            await tx.CommitAsync(ct);
        }
        // No automatic replay after this durable claim, even after client disconnect.
        try
        {
            var sonuc=await nes.Gonder(f,v);
            f.Numara=sonuc.DocumentNumber;
            f.Asama=Durum.Bekliyor;
            f.SorguUtc=DateTime.UtcNow.AddMinutes(1);
            await Kaydet(f,"NesAldi",kim);
        }
        catch(FaturaHatasi e)
        {
            f.HataKodu=e.Kod;
            if(e.Kod=="NesKayitVar")
            {
                f.Asama=Durum.Belirsiz;
                f.SorguUtc=DateTime.UtcNow.AddMinutes(1);
                await Kaydet(f,"NesKayitVar",kim);
                return await Sorgula(id,kim,CancellationToken.None);
            }
            var red=e.Kod is "Nes400" or "Nes422" or "Nes401" or "Nes403";
            f.Asama=red ? Durum.Hata : Durum.Belirsiz;
            f.SorguUtc=red ? null : DateTime.UtcNow.AddMinutes(1);
            await Kaydet(f,e.Kod,kim);
            throw;
        }
        return f;
    }

    public static string Asama(NesBilgi d,bool arsiv)
    {
        if(arsiv)
        {
            if(d.IsCanceled) return Durum.Iptal;
            if(d.ArchiveDocumentStatus is "Error" or "XmlFileDoesNotExist" or "XmlParseError"
                || d.ReportDivisionStatus=="Error") return Durum.Kontrol;
            if(d.ReportDivisionStatus=="Completed") return Durum.Raporlandi;
            return d.ArchiveDocumentStatus=="Signed" ? Durum.Imzali : Durum.Bekliyor;
        }
        if(d.DocumentAnswer=="Rejected") return Durum.Reddedildi;
        if(d.RecordStatus=="Error" || d.OutgoingStatus is "ErrorHasBeenDetectedInEnvelopeByGib"
            or "EnvelopeCouldNotTransferredToReceiverByGib" or "ErrorHasBeenDetectedInEnvelopeByReceiver"
            or "FileNotFound" or "XmlParseError" or "UnknownStatus") return Durum.Kontrol;
        return d.OutgoingStatus=="EnvelopeHasBeenTransferredToReceiverSuccessfully" ? Durum.Iletildi : Durum.Bekliyor;
    }

    public async Task<FaturaKaydi> Sorgula(long id,string kim,CancellationToken ct)
    {
        var f=await Bul(id,ct);
        if(Durum.Degisebilir(f.Asama) || f.Asama is Durum.Vazgecildi or Durum.Iptal) return f;
        if(f.Asama==Durum.Gonderiliyor && f.DegisimUtc>DateTime.UtcNow.AddMinutes(-1))
            throw FaturaHatasi.Cakisma("Gönderim devam ediyor.");
        NesBilgi d;
        try { d=await nes.DurumAl(f,ct); }
        catch(FaturaHatasi ex)
        {
            if(f.Asama==Durum.Gonderiliyor) f.Asama=Durum.Belirsiz;
            if(f.HataKodu!="NesKayitVar") f.HataKodu=ex.Kod;
            f.SorguUtc=DateTime.UtcNow.AddMinutes(30);
            await Kaydet(f,"Sorgu-"+ex.Kod,kim,ct);
            throw;
        }
        f.Numara=d.DocumentNumber;
        f.HataKodu=null;
        f.RaporDurumu=d.ReportDivisionStatus;
        f.Yanit=d.DocumentAnswer;
        f.NesDurumu=d.ArchiveDocumentStatus??d.OutgoingStatus;
        f.Asama=Asama(d,f.Belge==NesClient.Arsiv);
        if(f.Asama==Durum.Iptal) f.AktifRezervasyonId=null;
        else if(f.IptalTalebi) f.Asama=Durum.IptalBekliyor;
        f.SorguUtc=f.Asama switch
        {
            Durum.Iptal or Durum.Raporlandi or Durum.Reddedildi => null,
            Durum.Iletildi when d.DocumentAnswer=="Waiting" => DateTime.UtcNow.AddHours(3),
            Durum.Iletildi => null,
            Durum.Imzali or Durum.Kontrol or Durum.IptalBekliyor => DateTime.UtcNow.AddHours(1),
            _ => DateTime.UtcNow.AddMinutes(5)
        };
        await Kaydet(f,"Sorgulandi",kim,ct);
        return f;
    }

    public async Task<FaturaKaydi> Iptal(long id,GonderIstek g,string kim,CancellationToken ct)
    {
        ayar.Onayla(g.Onay,"IPTAL");
        var f=await Bul(id,ct);
        Surum(f,g.Surum);
        if(f.Belge!=NesClient.Arsiv)
            throw FaturaHatasi.Cakisma("Giden e-Fatura için GİB iptal/itiraz sürecini kullanın.");
        if(f.ETTN!=g.Ettn || f.Toplam!=g.Toplam || f.Asama is not (Durum.Imzali or Durum.Raporlandi))
            throw FaturaHatasi.Cakisma("İmzalanmış e-Arşiv ve geçerli tutar / ETTN gerekli.");
        var eski=f.Asama;
        f.IptalTalebi=true;
        f.Asama=Durum.IptalBekliyor;
        f.SorguUtc=DateTime.UtcNow.AddMinutes(2);
        await Kaydet(f,"IptalTalebi",kim,ct);
        try { await nes.Iptal(f.ETTN); }
        catch(FaturaHatasi e)
        {
            if(e.Kod is "Nes400" or "Nes422" or "Nes401" or "Nes403")
            { f.IptalTalebi=false; f.Asama=eski; }
            f.HataKodu=e.Kod;
            await Kaydet(f,"Iptal-"+e.Kod,kim);
            throw;
        }
        return f;
    }

    public async Task Eposta(long id,GonderIstek g,string kim,CancellationToken ct)
    {
        ayar.Onayla(g.Onay,"EPOSTA");
        var f=await Bul(id,ct);
        Surum(f,g.Surum);
        var adres=Veri(f).Istek.Alici.Eposta;
        if(f.ETTN!=g.Ettn || f.Toplam!=g.Toplam || string.IsNullOrEmpty(adres)
            || f.Asama is not (Durum.Imzali or Durum.Raporlandi or Durum.Iletildi))
            throw FaturaHatasi.Cakisma("Belge, toplam veya alıcının e-posta adresi uygun değil.");
        await Kaydet(f,"EpostaTalebi",kim,ct);
        await nes.Eposta(f,adres);
        await Kaydet(f,"EpostaNesAldi",kim);
    }
}
