using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed partial class MusteriKatalog
{
    public async Task<object> Site(CancellationToken ct)
    {
        var site = await Tek("ayar", ct);
        var seo = await Tek("seo", ct);
        var b = await db.IsletmeAyarlari.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        string? Al(string key) => site.Ayar.GetValueOrDefault(key);
        var ad = string.IsNullOrWhiteSpace(site.Ad) ? b?.IsletmeAdi ?? "" : site.Ad;
        var indeks = await Indeks(ct) && !await Bakim(ct);
        var harita = indeks && seo.Ayar.GetValueOrDefault("harita") != "0";
        return new
        {
            ad,
            slogan = Al("slogan"),
            domain = Al("domain") ?? b?.WebSitesi,
            dil = Al("dil") ?? "tr",
            paraBirimi = "TRY",
            tercihEdilenPara = Al("para") ?? "TRY",
            font = Al("font") ?? "Inter",
            anaRenk = Al("anaRenk") ?? "#1f2a44",
            ikinciRenk = Al("ikinciRenk") ?? "#5fb3b3",
            logo = Resim(Al("logo")),
            koyuLogo = Resim(Al("koyuLogo")),
            favicon = Resim(Al("favicon")),
            isletmeLogo = !string.IsNullOrEmpty(b?.LogoUrl) ? "/api/public/logo" : null,
            telefon = b?.Telefon,
            email = b?.Email,
            adres = b?.Adres,
            whatsapp = Al("whatsapp"),
            tursabBelgeNo = b?.TursabUyeligiVar == true ? b.TursabBelgeNo : null,
            sosyal = new { instagram = Al("instagram"), facebook = Al("facebook"), youtube = Al("youtube"), x = Al("x"), tiktok = Al("tiktok") },
            bakim = await Bakim(ct),
            bakimMetni = Al("bakimMetni"),
            talep = await TalepAcik(ct) && !await Bakim(ct),
            odeme = false,
            indeks,
            harita,
            seo = Seo(seo.Seo, ad, indeks, Resim(seo.Paylasim)),
            olcum = seo.Ayar.Where(x => x.Key is "ga" or "gtm" or "pixel" or "dogrulama").ToDictionary()
        };
    }

    async Task<WebForm?> Hedef(WebParca p, CancellationToken ct) => !WebService.Sayfalar.Contains(p.Tip)
        ? null : (await Formlar(p.Tip, ct)).Find(f => f.Id == p.Hedef);

    public async Task<object> Menuler(CancellationToken ct)
    {
        var sonuc = new List<object>();
        var menu = (await Tek("menu", ct)).Parcalar.Where(x => x.Aktif).ToList();
        foreach (var p in menu)
        {
            if (p.Ust != "" && !menu.Any(x => x.Kod == p.Ust && x.Tip == "grup")) continue;
            var hedef = await Hedef(p, ct);
            var url = p.Tip switch
            {
                "ana" => "/",
                "yazilar" => "/blog",
                "iletisim" => "/iletisim",
                "sss" => "/sss",
                "villalar" => "/villalar",
                "link" => p.Url,
                "grup" => null,
                _ => hedef == null ? null : "/" + hedef.Seo.Slug
            };
            if (url != null || p.Tip == "grup")
                sonuc.Add(new { p.Kod, p.Ust, p.Konum, p.Tip, p.Baslik, p.YeniSekme, url, p.Mobil, p.Masaustu });
        }
        return sonuc;
    }

    public async Task<object[]> Sss(CancellationToken ct) => (await db.SikcaSorulanSorular.AsNoTracking().Where(x => x.AktifMi)
        .OrderBy(x => x.Sira).ThenBy(x => x.Id).Select(x => new { x.Soru, x.CevapHtml }).ToListAsync(ct)).Cast<object>().ToArray();

    object Ozet(WebForm x) => new { x.Ad, x.Seo.Slug, x.Ozet, x.Ikon, x.Menu, x.BolgeId, kapak = Resim(x.Kapak), x.Tarih };
    public async Task<object[]> Sayfalar(string tur, CancellationToken ct)
    {
        IEnumerable<WebForm> rows = await Formlar(tur, ct);
        if (tur == "blog") rows = rows.OrderByDescending(x => x.Tarih).ThenByDescending(x => x.Id);
        return rows.Select(Ozet).ToArray();
    }

    public async Task<object> Sayfa(string tur, string slug, CancellationToken ct)
    {
        var x = (await Formlar(tur, ct)).Find(f => f.Seo.Slug == slug) ?? throw SiteHatasi.Yok();
        var bagli = tur is "bolge" or "liste" or "kategori";
        var resim = Resim(x.Kapak);
        var iliskili = tur == "blog" ? x.Uyeler.Where(u => u.Durum == "dahil").OrderBy(u => u.Sira).Select(u => u.Id).ToArray() : [];
        var ilgiliBolgeler = tur == "blog" ? (await Formlar("bolge", ct))
            .Where(b => b.BolgeId is int id && x.Filtre.Bolgeler.Contains(id)).Select(Ozet).ToArray() : [];
        var ilgiliKategoriler = tur == "blog" ? (await Formlar("kategori", ct))
            .Where(k => x.Filtre.Kategoriler.Contains(k.Id)).Select(Ozet).ToArray() : [];
        var villalar = iliskili.Length == 0 ? [] : await Yayin.Where(v => iliskili.Contains(v.Id)).Select(v => v.Id).ToArrayAsync(ct);
        return new
        {
            tur,
            x.Ad,
            slug,
            x.Tarih,
            ilgiliBolgeler,
            ilgiliKategoriler,
            x.Ozet,
            x.Icerik,
            x.Ikon,
            x.Sorular,
            kapak = resim,
            galeri = x.Galeri.Select(Resim),
            seo = Seo(x.Seo, x.Ad, await Indeks(ct), Resim(x.Paylasim) ?? resim),
            bolge = tur == "bolge" ? new { x.Ulasim, x.Plaj, x.Gezi, x.Lat, x.Lng, x.Zoom } : null,
            villaSayisi = bagli ? (int?)(await Sec(x, ct)).Length : null,
            arama = bagli ? $"/api/public/villalar?{tur}={slug}" : null,
            ilgiliVillaIdleri = iliskili.Intersect(villalar)
        };
    }

    public async Task<object> Anasayfa(string ekran, CancellationToken ct)
    {
        if (ekran is not ("hepsi" or "mobil" or "masaustu")) throw new SiteHatasi(400, "Ekran", "Ekran seçimi geçersiz.");
        var bloklar = (await Tek("anasayfa", ct)).Parcalar.Where(p => p.Aktif &&
            (ekran == "hepsi" || (ekran == "mobil" ? p.Mobil : p.Masaustu))).ToList();
        var sonuc = new List<object>();
        List<Sonuc>? adaylar = null;
        Dictionary<int, Sonuc>? index = null;
        foreach (var p in bloklar)
        {
            var hedef = await Hedef(p, ct);
            if (WebService.Sayfalar.Contains(p.Tip) && hedef == null) continue;
            IEnumerable<object> icerik = [];
            switch (p.Tip)
            {
                case "hero": case "metin": break;
                case "sss": icerik = await Sss(ct); break;
                case "kategoriler":
                case "bolgeler":
                    icerik = (await Formlar(p.Tip == "kategoriler" ? "kategori" : "bolge", ct)).Where(x => x.Anasayfa).Select(Ozet);
                    break;
                case "yazilar": icerik = await Sayfalar("blog", ct); break;
                case "yorumlar":
                    var yayin = (await Yayin.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
                    icerik = (await Formlar("yorum", ct)).Where(x => x.Villa is int id && yayin.Contains(id))
                        .OrderByDescending(x => x.Tarih).Select(Yorum);
                    break;
                default:
                    adaylar ??= await Adaylar(new(), ct, bloklar.Any(x => x.Tip == "firsat"));
                    index ??= adaylar.ToDictionary(x => x.A.Id);
                    IEnumerable<Sonuc> rows = p.Tip switch
                    {
                        "son" => adaylar,
                        "indirim" => adaylar.Where(x => x.Indirim > 0),
                        "firsat" => adaylar.Where(x => x.Firsat != null).OrderBy(x => x.Firsat!.Giris),
                        "manuel" => p.Villalar.Distinct().Where(index.ContainsKey).Select(x => index[x]),
                        _ when hedef != null => (await Sec(hedef, ct)).Where(index.ContainsKey).Select(x => index[x]),
                        _ => []
                    };
                    icerik = rows.Select(Kart);
                    break;
            }
            sonuc.Add(new
            {
                p.Kod,
                p.Tip,
                p.Baslik,
                p.Alt,
                p.Icerik,
                p.Buton,
                p.YeniSekme,
                p.Arama,
                p.Duzen,
                p.Renk,
                p.Mobil,
                p.Masaustu,
                p.Video,
                resim = Resim(p.Resim),
                url = p.Url == "" && hedef != null ? "/" + hedef.Seo.Slug : p.Url,
                ogeler = icerik.Take(p.Adet).ToArray()
            });
        }
        return sonuc;
    }

    sealed record Adres(string Tur, string Slug, bool Harita);
    async Task<Dictionary<(string, int), Adres>> Adresler(CancellationToken ct)
    {
        var sonuc = (await Yayin.Select(v => new { v.Id, v.SeoKaydi!.Slug, v.SeoKaydi.Indeks, v.SeoKaydi.Sitemap })
            .ToListAsync(ct)).ToDictionary(v => ("villa", v.Id), v => new Adres("villa", v.Slug, v.Indeks && v.Sitemap));
        int eski = 0;
        foreach (var tur in WebService.Sayfalar)
            foreach (var f in await Formlar(tur, ct))
                sonuc[("web", f.Id == 0 ? --eski : f.Id)] = new(tur, f.Seo.Slug, f.Seo.Indeks && f.Seo.Sitemap);
        return sonuc;
    }

    public async Task<object> Sitemap(CancellationToken ct)
    {
        var seo = await Tek("seo", ct);
        if (!await Indeks(ct) || seo.Ayar.GetValueOrDefault("harita") == "0") return Array.Empty<object>();
        var liste = new List<object>();
        if (seo.Seo.Indeks && seo.Seo.Sitemap) liste.Add(new { tur = "ana", yol = "/" });
        foreach (var x in (await Adresler(ct)).Values.Where(x => x.Harita))
            liste.Add(new { tur = x.Tur, yol = "/" + x.Slug });
        return liste;
    }

    // Next.js, API adresine değil müşteri alan adındaki yola 301 verir.
    public async Task<object> Yonlendirmeler(string? slug, CancellationToken ct)
    {
        if (slug != null)
        {
            var a = await db.Set<SeoAdres>().AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug, ct);
            if (a?.EmlakId is int id)
            {
                var hedef = await Yayin.Where(x => x.Id == id).Select(x => x.SeoKaydi!.Slug).SingleOrDefaultAsync(ct);
                if (hedef != null) return Yol("villa", slug, hedef);
            }
            else if (a?.WebId is int webId)
            {
                var row = await db.Set<WebKayit>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == webId, ct);
                if (row != null && WebService.Sayfalar.Contains(row.Tur))
                {
                    var f = row.Oku();
                    if (f.Aktif && !(row.Tur == "blog" && f.Tarih > Bugun)) return Yol(row.Tur, slug, f.Seo.Slug);
                }
            }
            else if ((await Formlar("sayfa", ct)).Any(x => x.Seo.Slug == slug))
                return Yol("sayfa", slug, slug);
            throw SiteHatasi.Yok();
        }
        var adresler = await Adresler(ct);
        var rows = await db.Set<SeoAdres>().AsNoTracking().ToListAsync(ct);
        var liste = new List<object>();
        foreach (var a in rows)
        {
            var key = a.EmlakId is int id ? ("villa", id) : ("web", a.WebId ?? 0);
            if (adresler.TryGetValue(key, out var x) && x.Slug != a.Slug)
                liste.Add(Yol(x.Tur, a.Slug, x.Slug));
        }
        return liste;
    }

    static object Yol(string tur, string slug, string hedef) => new { tur, slug, hedef, yol = "/" + hedef, durum = slug == hedef ? 200 : 301 };
}
