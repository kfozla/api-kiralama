using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

// Scoped. Vitrinler aynı istek içinde fiyat, kart ve kategori sonuçlarını paylaşır.
public sealed partial class MusteriKatalog(AppDbContext db, WebService web,
    EmlakFotografS3Service fotograflar, EmlakOzellikS3Service simgeler, EmlakTanimService tanim)
{
    IQueryable<Emlak> Yayin => db.Emlaklar.AsNoTracking().Where(x => x.Yayinda && !x.IsDeleted &&
        x.SeoKaydi != null && x.SeoKaydi.Slug != "");
    readonly Dictionary<string, List<WebForm>> formlar = new();
    async Task<List<WebForm>> Formlar(string tur, CancellationToken ct)
    {
        if (!formlar.TryGetValue(tur, out var forms))
        {
            forms = await web.Liste(tur, ct);
            if (!WebService.Tekiller.Contains(tur))
                forms.RemoveAll(x => !x.Aktif || tur == "blog" && x.Tarih > Bugun ||
                    tur == "sayfa" && x.Id == 0 && string.IsNullOrWhiteSpace(x.Icerik));
            formlar[tur] = forms;
        }
        return forms;
    }

    async Task<WebForm> Tek(string tur, CancellationToken ct) => (await Formlar(tur, ct)).FirstOrDefault() ?? new();
    public async Task<bool> Bakim(CancellationToken ct) => (await Tek("ayar", ct)).Ayar.GetValueOrDefault("bakim") == "1";
    public async Task<bool> TalepAcik(CancellationToken ct) => (await Tek("ayar", ct)).Ayar.GetValueOrDefault("talep") != "0";
    public Task<bool> Yayinda(int id, CancellationToken ct) => Yayin.AnyAsync(x => x.Id == id, ct);

    public Task<bool> LogoVar(CancellationToken ct) => db.IsletmeAyarlari.AsNoTracking().OrderBy(x => x.Id)
        .Select(x => x.LogoUrl != null && x.LogoUrl != "").FirstOrDefaultAsync(ct);

    public async Task<object> Oneriler(string ara, CancellationToken ct)
    {
        var parca = api_kiralama.Services.Seo.SeoService.Normalize(ara.Trim());
        if (parca.Length < 2) throw new SiteHatasi(400, "Arama", "En az iki harf veya rakam yazın.");
        var bolgeler = (await Formlar("bolge", ct))
            .Where(f => f.Seo.Slug.Contains(parca) || api_kiralama.Services.Seo.SeoService.Normalize(f.Ad).Contains(parca))
            .OrderByDescending(f => f.Seo.Slug.StartsWith(parca, StringComparison.Ordinal)).Take(6)
            .Select(f => new { f.Ad, f.Seo.Slug }).ToArray();
        var villalar = await (from v in Yayin
                              join b in db.Bolgeler on v.BolgeId equals b.Id
                              where v.SeoKaydi!.Slug.Contains(parca) || v.EmlakAdı.Contains(ara.Trim())
                              orderby v.SeoKaydi!.Slug.StartsWith(parca) descending, v.EmlakAdı, v.Id
                              select new { v.Id, ad = v.EmlakAdı, v.SeoKaydi!.Slug, bolge = b.Ad, v.Kapasite }).Take(8).ToListAsync(ct);
        return new { bolgeler, villalar };
    }

    Dictionary<int, Bolge>? bolgeler;
    Dictionary<int, WebForm>? bolgeSayfalari;
    async Task BolgeleriYukle(CancellationToken ct)
    {
        bolgeler ??= await db.Bolgeler.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        bolgeSayfalari ??= (await Formlar("bolge", ct)).Where(x => x.BolgeId != null).ToDictionary(x => x.BolgeId!.Value);
    }
    object[] BolgeYolu(int id)
    {
        var liste = new List<object>();
        var seen = new HashSet<int>();
        while (seen.Add(id) && bolgeler!.TryGetValue(id, out var bolge))
        {
            liste.Add(new { bolge.Ad, slug = bolgeSayfalari!.GetValueOrDefault(id)?.Seo.Slug });
            if (bolge.ParentBolgeId is not int ust) break;
            id = ust;
        }
        liste.Reverse();
        return liste.ToArray();
    }

    Gorsel? Resim(string? key) => string.IsNullOrWhiteSpace(key) ? null :
        new(fotograflar.GetThumbUrl(key), fotograflar.GetMediumUrl(key), fotograflar.GetPhotoUrl(key));

    static object Seo(SeoForm f, string ad, bool indeks, Gorsel? resim) => new
    {
        f.Slug,
        baslik = f.Baslik == "" ? ad : f.Baslik,
        h1 = f.H1 == "" ? ad : f.H1,
        f.Aciklama,
        f.Ozet,
        f.Icerik,
        f.Kelimeler,
        f.Canonical,
        f.OgBaslik,
        f.OgAciklama,
        ogResim = resim,
        f.TwitterCard,
        indeks = indeks && f.Indeks,
        f.Takip,
        f.GorselIndeks,
        f.BuyukOnizleme
    };
    async Task<bool> Indeks(CancellationToken ct) => (await Tek("seo", ct)).Ayar.GetValueOrDefault("indeks") != "0";

    WebEslesme? eslesme;
    List<VillaOlcut>? olcut;
    Dictionary<int, HashSet<int>>? kategoriler;
    readonly Dictionary<WebForm, int[]> uyeler = [];
    async Task<int[]> Sec(WebForm f, CancellationToken ct)
    {
        if (uyeler.TryGetValue(f, out var sonuc)) return sonuc;
        eslesme ??= await WebEslesme.Kur(db, ct);
        olcut ??= await WebEslesme.Sorgu(db, true).ToListAsync(ct);
        if (f.Filtre.Kategoriler.Length > 0)
            kategoriler ??= eslesme.Kategoriler(await Formlar("kategori", ct), olcut);
        return uyeler[f] = eslesme.Sec(f, olcut, kategoriler).Where(x => x.Dahil).Select(x => x.Id).ToArray();
    }

    sealed record Aday(int Id, string Ad, string Slug, int BolgeId, string Bolge, int Kisi, int Oda, int Banyo,
        int Tip, int Minimum, decimal Temizlik, int Esik, string? Kapak, string Ozet, DateTime Eklenme)
    {
        public Emlak Emlak() => new()
        {
            Id = Id,
            MinimumKonaklamaSuresi = Minimum,
            TemizlikUcreti = Temizlik,
            MinimumKonaklamaTemizlik = Esik
        };
    }
    sealed record Sonuc(Aday A, decimal? Baslangic, AramaFiyat? Fiyat, decimal Indirim, KisaTatil? Firsat)
    {
        public decimal? Siralama => Fiyat?.Toplam ?? Firsat?.Fiyat.Toplam ?? Baslangic;
    }
    ILookup<int?, WebForm>? yorumlar;
    async Task<ILookup<int?, WebForm>> YorumDizini(CancellationToken ct) =>
        yorumlar ??= (await Formlar("yorum", ct)).OrderByDescending(x => x.Tarih).ThenByDescending(x => x.Id).ToLookup(x => x.Villa);

    object Kart(Sonuc s)
    {
        var a = s.A;
        var y = yorumlar![a.Id];
        return new
        {
            a.Id,
            a.Ad,
            a.Slug,
            a.BolgeId,
            a.Bolge,
            bolgeYolu = BolgeYolu(a.BolgeId),
            kapasite = a.Kisi,
            a.Oda,
            a.Banyo,
            a.Tip,
            minimumGece = a.Minimum,
            kapak = Resim(a.Kapak),
            a.Ozet,
            puan = y.Select(x => (double?)x.Puan).Average(),
            yorumSayisi = y.Count(),
            s.Baslangic,
            s.Fiyat,
            s.Indirim,
            s.Firsat,
            fiyatSor = s.Siralama == null,
            paraBirimi = "TRY"
        };
    }

    async Task<List<Sonuc>> Adaylar(VillaSorgu q, CancellationToken ct, bool firsatBul = false)
    {
        if (q.Giris.HasValue != q.Cikis.HasValue || q.MaxFiyat is <= 0 || q.MaxFiyat != null && !q.Giris.HasValue ||
            q.FiyatTuru is not ("toplam" or "gecelik") || q.KisaTatil && q.Giris.HasValue ||
            q.Sirala is not ("onerilen" or "yeni" or "fiyat-artan" or "fiyat-azalan" or "puan" or "kapasite"))
            throw new SiteHatasi(400, "Filtre", "Tarih, sıralama veya fiyat filtresini kontrol edin. Bütçe için iki tarih de gerekli.");
        var bas = q.Giris ?? Bugun;
        var son = q.Cikis ?? bas.AddDays(366);
        if (q.Giris.HasValue) Tarihler(bas, son);
        var query = Yayin;
        int[]? sira = null;
        foreach (var (tur, slug) in new[] { ("liste", q.Liste), ("kategori", q.Kategori), ("bolge", q.Bolge) })
        {
            if (string.IsNullOrWhiteSpace(slug)) continue;
            var sayfa = (await Formlar(tur, ct)).FirstOrDefault(x => x.Seo.Slug == slug) ?? throw SiteHatasi.Yok();
            var secilen = await Sec(sayfa, ct);
            sira ??= secilen;
            query = query.Where(x => secilen.Contains(x.Id));
        }
        if (q.Id.Length > 0) { query = query.Where(x => q.Id.Contains(x.Id)); sira ??= q.Id; }
        if (q.Kisi is int kisi) query = query.Where(x => x.Kapasite >= kisi);
        if (q.Oda is int oda) query = query.Where(x => x.YatakOdasıSayısı >= oda);
        if (q.Banyo is int banyo) query = query.Where(x => x.BanyoSayısı >= banyo);
        if (q.Tip is int tip) query = query.Where(x => (int)x.EmlakTipi == tip);
        if (q.Korunak != null || !string.IsNullOrWhiteSpace(q.Havuz))
            query = query.Where(x => x.HavuzBilgileri!.Any(h => (q.Korunak == null || (int)h.HavuzKorunakTipi == q.Korunak)
                && (q.Havuz == null || h.HavuzTipi == q.Havuz)));
        if (!string.IsNullOrWhiteSpace(q.Ara)) query = query.Where(x => x.EmlakAdı.Contains(q.Ara.Trim()));
        foreach (var id in q.Ozellik.Distinct()) query = query.Where(x => x.EmlakOzellikleri.Any(y => y.Id == id));
        if (q.Giris.HasValue)
        {
            var gece = son.DayNumber - bas.DayNumber;
            query = query.Where(x => x.MinimumKonaklamaSuresi <= gece);
        }
        var data = await (from v in query
                          join b in db.Bolgeler on v.BolgeId equals b.Id
                          orderby v.CreatedAt descending, v.Id descending
                          select new Aday(v.Id, v.EmlakAdı, v.SeoKaydi!.Slug, b.Id, b.Ad, v.Kapasite, v.YatakOdasıSayısı, v.BanyoSayısı,
                              (int)v.EmlakTipi, v.MinimumKonaklamaSuresi, v.TemizlikUcreti, v.MinimumKonaklamaTemizlik,
                              db.EmlakFotograflari.Where(x => x.EmlakId == v.Id).OrderByDescending(x => x.KapakMi)
                                  .ThenBy(x => x.Sira).ThenBy(x => x.Id).Select(x => x.DosyaYolu).FirstOrDefault(),
                              v.SeoKaydi.Ozet, v.CreatedAt)).ToListAsync(ct);
        var takvim = await MusteriTakvim.Oku(db, data.Select(x => x.Id).ToArray(), bas, son, ct);
        await YorumDizini(ct);
        await BolgeleriYukle(ct);
        var sonuc = new List<Sonuc>();
        var filtre = new AdvancedSearchRequest { MaxFiyat = q.MaxFiyat, FiyatTuru = q.FiyatTuru };
        foreach (var a in data)
        {
            ct.ThrowIfCancellationRequested();
            var indirim = takvim.Indirim(a.Id, bas, son);
            if (q.Indirimli && indirim == 0) continue;
            var v = a.Emlak();
            if (q.Giris.HasValue)
            {
                if (takvim.Dolu(a.Id, bas, son)) continue;
                var fiyat = takvim.Tutar(v, bas, son, filtre);
                if (q.MaxFiyat != null && fiyat == null) continue;
                sonuc.Add(new(a, null, fiyat, indirim, null));
            }
            else
            {
                var firsat = q.KisaTatil || firsatBul ? takvim.Firsat(v, bas, son) : null;
                if (q.KisaTatil && firsat == null) continue;
                sonuc.Add(new(a, takvim.Baslangic(v, bas, son), null, indirim, firsat));
            }
        }
        var oncelik = sira?.Distinct().Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        return (q.Sirala switch
        {
            "fiyat-artan" => sonuc.OrderBy(x => x.Siralama ?? decimal.MaxValue),
            "fiyat-azalan" => sonuc.OrderByDescending(x => x.Siralama),
            "kapasite" => sonuc.OrderByDescending(x => x.A.Kisi),
            "puan" => sonuc.OrderByDescending(x => yorumlar![x.A.Id].Select(r => (double?)r.Puan).Average()),
            "onerilen" when oncelik != null => sonuc.OrderBy(x => oncelik.GetValueOrDefault(x.A.Id, int.MaxValue)),
            _ when q.KisaTatil => sonuc.OrderBy(x => x.Firsat!.Giris),
            _ => sonuc.OrderByDescending(x => x.A.Eklenme)
        }).ToList();
    }

    public async Task<object> Ara(VillaSorgu q, CancellationToken ct)
    {
        var rows = await Adaylar(q, ct);
        return new
        {
            q.Sayfa,
            q.Adet,
            toplam = rows.Count,
            sayfaSayisi = (rows.Count + q.Adet - 1) / q.Adet,
            villalar = rows.Skip((q.Sayfa - 1) * q.Adet).Take(q.Adet).Select(Kart).ToArray()
        };
    }

    static object Yorum(WebForm w) => new { w.Ad, w.Puan, w.Tarih, yorum = w.Ozet, villaId = w.Villa };

    public async Task<object> Yorumlar(int? id, int sayfa, int adet, CancellationToken ct)
    {
        if (id != null && !await Yayinda(id.Value, ct)) throw SiteHatasi.Yok();
        var ids = (await Yayin.Where(x => !id.HasValue || x.Id == id).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var rows = (await Formlar("yorum", ct)).Where(x => x.Villa is int v && ids.Contains(v))
            .OrderByDescending(x => x.Tarih).ThenByDescending(x => x.Id).ToArray();
        return new
        {
            toplam = rows.Length,
            sayfa,
            adet,
            puan = rows.Select(x => (double?)x.Puan).Average(),
            yorumlar = rows.Skip((sayfa - 1) * adet).Take(adet).Select(Yorum)
        };
    }

    object Ozellik(EmlakOzellik x) => new { x.Id, ad = x.OzellikAdi, x.Kategori, ikon = simgeler.GetLogoUrl(x.LogoUrl) };

    public async Task<object> Filtreler(CancellationToken ct)
    {
        var ozellik = await Yayin.SelectMany(v => v.EmlakOzellikleri).Distinct().OrderBy(x => x.OzellikAdi).ToListAsync(ct);
        var havuz = await Yayin.SelectMany(v => v.HavuzBilgileri!).Select(h => new
        {
            h.HavuzTipi,
            korunak = (int)h.HavuzKorunakTipi
        }).Distinct().ToListAsync(ct);
        return new
        {
            ozellikler = ozellik.Select(Ozellik),
            havuz,
            bolgeler = await Sayfalar("bolge", ct),
            kategoriler = await Sayfalar("kategori", ct)
        };
    }

    public async Task<object> Villa(string slug, CancellationToken ct)
    {
        var v = await Yayin.Include(x => x.SeoKaydi).Include(x => x.EmlakOzellikleri)
            .Include(x => x.OneCıkanOzellikler).Include(x => x.Tercihler).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.SeoKaydi!.Slug == slug, ct) ?? throw SiteHatasi.Yok();
        var foto = await db.EmlakFotograflari.AsNoTracking().Where(x => x.EmlakId == v.Id)
            .OrderByDescending(x => x.KapakMi).ThenBy(x => x.Sira).ThenBy(x => x.Id).ToListAsync(ct);
        var seo = v.SeoKaydi!;
        var tercih = v.Tercihler.ToDictionary(x => x.TanimId);
        var ids = tercih.Keys.ToArray();
        var bilgiler = (await db.Set<EmlakTanim>().AsNoTracking().Where(x => x.Aktif && ids.Contains(x.Id))
            .OrderBy(x => x.Sira).ThenBy(x => x.Id).ToListAsync(ct)).Select(x => new
            { x.Ad, x.Ikon, x.Tur, tercih[x.Id].Durum, tercih[x.Id].Aciklama }).ToList();
        await BolgeleriYukle(ct);
        var bolge = bolgeler![v.BolgeId];
        var yorum = (await YorumDizini(ct))[v.Id].ToArray();
        var kat = new List<object>();
        var kategoriler = await Formlar("kategori", ct);
        if (kategoriler.Count > 0)
        {
            var eslestir = await WebEslesme.Kur(db, ct);
            var aday = await WebEslesme.Sorgu(db, true, v.Id).ToListAsync(ct);
            foreach (var k in kategoriler)
                if (eslestir.Sec(k, aday).Any(x => x.Dahil)) kat.Add(new { k.Ad, k.Seo.Slug });
        }
        var t = await MusteriTakvim.Oku(db, [v.Id], Bugun, Bugun.AddDays(366), ct);
        return new
        {
            v.Id,
            ad = v.EmlakAdı,
            seo.Slug,
            tip = (int)v.EmlakTipi,
            v.Kapasite,
            oda = v.YatakOdasıSayısı,
            banyo = v.BanyoSayısı,
            v.OtoparkSayisi,
            v.BelgeNo,
            aciklama = v.Açıklama,
            v.GenelBilgiler,
            v.GirisSaati,
            v.CikisSaati,
            minimumGece = v.MinimumKonaklamaSuresi,
            v.MinimumKonaklamaTemizlik,
            v.TemizlikUcreti,
            v.HasarDepozitosu,
            baslangic = t.Baslangic(v, Bugun, Bugun.AddDays(366)),
            paraBirimi = "TRY",
            bolgeYolu = BolgeYolu(v.BolgeId),
            bolge = new { bolge.Ad, slug = bolgeSayfalari!.GetValueOrDefault(bolge.Id)?.Seo.Slug },
            kategoriler = kat,
            ozellikler = v.EmlakOzellikleri.Select(Ozellik),
            oneCikanlar = v.OneCıkanOzellikler.Select(Ozellik),
            havuzlar = v.HavuzBilgileri?.Select(h => new { h.HavuzTipi, h.En, h.Boy, h.Derinlik, korunak = (int)h.HavuzKorunakTipi }),
            kurallar = bilgiler.Where(x => x.Tur == "kural"),
            hizmetler = bilgiler.Where(x => x.Tur == "hizmet"),
            mesafeler = v.Latitude is double lat && v.Longitude is double lng ? await tanim.Mesafeler(lat, lng, ct) : Array.Empty<object>(),
            fotograflar = foto.Select((x, i) => new { x.Id, kapak = i == 0, resim = Resim(x.DosyaYolu), alt = $"{v.EmlakAdı} – {i + 1}" }),
            seo = Seo(seo, v.EmlakAdı, await Indeks(ct), Resim((foto.Find(x => x.Id == seo.OgFotografId) ?? foto.FirstOrDefault())?.DosyaYolu)),
            yorumlar = yorum.Take(5).Select(Yorum),
            yorumSayisi = yorum.Length,
            puan = yorum.Select(x => (double?)x.Puan).Average()
        };
    }
}
