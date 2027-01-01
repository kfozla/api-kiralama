using System.Text.Json;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Models;
using api_kiralama.Services.Seo;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed class WebService(AppDbContext db, HtmlContentService html, SayfaIcerigiService eski)
{
    public static readonly string[] Sayfalar = ["kategori", "bolge", "liste", "blog", "sayfa"];
    public static readonly string[] Tekiller = ["ayar", "menu", "anasayfa", "seo"];
    public static bool Gecerli(string tur) => Sayfalar.Contains(tur) || Tekiller.Contains(tur) || tur is "yorum" or "talep";
    static void Dogrula(bool kosul, string mesaj)
    {
        if (!kosul) throw new ArgumentException(mesaj);
    }
    public static void Resim(string key) => Dogrula(key == "" || Regex.IsMatch(key, @"\Aemlaklar/site/v1/[a-f0-9]{32}/large\.webp\z"), "Geçersiz görsel.");
    static void Link(string url, bool local = true)
    {
        if (url == "") return;
        Dogrula(!url.Any(char.IsWhiteSpace) && !url.Any(char.IsControl) && !url.Contains('\\') &&
            (local && url.StartsWith('/') && !url.StartsWith("//") ||
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo == "" && uri.Host != ""),
            "Bağlantıyı HTTPS adresi veya site içi yol olarak girin.");
    }
    static void Renk(string renk) => Dogrula(Regex.IsMatch(renk, @"\A#[0-9a-fA-F]{6}\z"), "Renk kodu geçersiz.");
    static void Ayarlar(Dictionary<string, string> values)
    {
        foreach (var (key, v) in values)
        {
            Dogrula(!string.IsNullOrEmpty(key) && v != null && v.Length <= 1024, "Ayar değerini kontrol edin.");
            if (v == "") continue;
            switch (key)
            {
                case "logo": case "koyuLogo": case "favicon": Resim(v!); break;
                case "anaRenk": case "ikinciRenk": Renk(v!); break;
                case "domain": case "instagram": case "facebook": case "youtube": case "x": case "tiktok": Link(v!, false); break;
                case "ga":
                case "gtm":
                case "pixel":
                case "dogrulama":
                    Dogrula(Regex.IsMatch(v!, key switch
                    {
                        "ga" => @"^G-[A-Z0-9]+$",
                        "gtm" => @"^GTM-[A-Z0-9]+$",
                        "pixel" => @"^[0-9]+$",
                        _ => @"^[a-zA-Z0-9_=-]+$"
                    }), "İzleme alanına sadece geçerli kimliği yazın."); break;
                case "bakim":
                case "talep":
                case "odeme":
                case "harita":
                case "indeks":
                    Dogrula(v is "1" or "0", "Geçersiz anahtar."); break;
                case "slogan": case "whatsapp": case "font": case "dil": case "para": case "bakimMetni": break;
                default: throw new ArgumentException("Bilinmeyen ayar.");
            }
        }
    }

    public async Task<List<WebForm>> Liste(string tur, CancellationToken ct)
    {
        var data = (await db.Set<WebKayit>().AsNoTracking().Where(w => w.Tur == tur).Include(x => x.Uyeler)
            .AsSplitQuery().OrderByDescending(x => x.Id).ToListAsync(ct)).Select(x => x.Oku()).ToList();
        if (tur == "sayfa")
            foreach (var p in await eski.GetAllAsync())
                if (!data.Any(x => x.Sabit == p.Slug))
                    data.Add(new WebForm { Sabit = p.Slug, Ad = p.Baslik, Icerik = p.IcerikHtml, Aktif = true, Seo = new() { Slug = p.Slug } });
        if (tur == "anasayfa" && data.Count == 0)
        {
            var blocks = await db.AnasayfaBolumler.AsNoTracking().Include(x => x.Emlaklar).OrderBy(x => x.Sira).ToListAsync(ct);
            data.Add(new WebForm
            {
                Ad = "Ana sayfa",
                Parcalar = blocks.Select(b => new WebParca
                {
                    Kod = "eski" + b.Id,
                    Baslik = b.Baslik,
                    Alt = b.Aciklama ?? "",
                    Aktif = b.Aktif,
                    Tip = (int)b.SecimTipi == 0 ? "manuel" : "son",
                    Adet = Math.Clamp(b.MaksimumVillaSayisi, 1, 100),
                    Duzen = (int)b.GosterimTipi == 0 ? "slider" : "grid",
                    Villalar = b.Emlaklar.OrderBy(x => x.Sira).Select(x => x.EmlakId).ToArray()
                }).ToList()
            });
        }
        return data.OrderBy(x => x.Sira).ToList();
    }

    static void Surum(WebKayit row, Guid version)
    {
        if (row.Surum != version) throw new DbUpdateConcurrencyException();
        row.Surum = Guid.NewGuid();
        row.GuncellemeUtc = DateTime.UtcNow;
    }

    static void Uye(List<WebUyelik> rows, WebSecim s, bool villa = false)
    {
        Dogrula(s.Durum is "oto" or "dahil" or "haric" && s.Sira >= 0, "Villa kararı veya sırası geçersiz.");
        var old = rows.SingleOrDefault(x => (villa ? x.WebId : x.EmlakId) == s.Id);
        var item = old ?? (villa ? new WebUyelik { WebId = s.Id } : new WebUyelik { EmlakId = s.Id });
        item.Durum = s.Durum;
        if (!villa) { item.Sira = s.Sira; item.Vitrin = s.Vitrin; }
        if (item.Durum == "oto" && item.Sira == 0 && !item.Vitrin) rows.Remove(item);
        else if (old == null) rows.Add(item);
    }

    // Emlakla aynı SaveChanges içinde, yalnızca kullanıcının değiştirdiği kararlar.
    internal static async Task Karar(AppDbContext db, Emlak villa, List<KategoriKarar>? kararlar)
    {
        if (kararlar == null || kararlar.Count == 0) return;
        var ids = kararlar.Select(x => x.Id).ToArray();
        var rows = await db.Set<WebKayit>().Where(x => x.Tur == "kategori" && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
        if (villa.Id != 0) await db.Entry(villa).Collection(x => x.WebUyelikler).LoadAsync();
        Dogrula(rows.Count == kararlar.Count, "Kategoriler değişti. Sayfayı yenileyin.");
        foreach (var k in kararlar)
        {
            var row = rows[k.Id];
            Dogrula(row.Surum == k.Surum && row.Oku().Filtre.Mod != "oto", "Kategori değişmiş. Sayfayı yenileyin.");
            Surum(row, k.Surum);
            Uye(villa.WebUyelikler, new WebSecim(k.Id, k.Durum), true);
        }
    }

    async Task Adres(WebKayit row, WebForm f, CancellationToken ct)
    {
        if (!Sayfalar.Contains(row.Tur)) return;
        var s = f.Seo;
        var slug = SeoService.Normalize(string.IsNullOrWhiteSpace(s.Slug) ? f.Ad : s.Slug);
        if (string.IsNullOrWhiteSpace(s.Slug) && slug.Length > 160) slug = slug[..160].TrimEnd('-');
        if (f.Sabit != "")
        {
            Dogrula(row.Tur == "sayfa" && (await eski.GetAllAsync()).Any(x => x.Slug == f.Sabit) && slug == f.Sabit, "Sabit adres değiştirilemez.");
            row.Tekil = "sayfa-" + slug;
        }
        else Dogrula(!SeoService.Ayrilmis(slug), "Bu adres sistem için ayrılmış.");
        Dogrula(slug.Length is > 0 and <= 160, "Adres geçersiz veya çok uzun.");
        var current = await db.Set<SeoAdres>().SingleOrDefaultAsync(x => x.Slug == slug, ct);
        if (current == null) row.Adresler.Add(new SeoAdres { Slug = slug });
        else
        {
            Dogrula(current.WebId == row.Id && row.Id > 0, "Adres başka bir sayfa veya villa tarafından kullanılıyor ya da geçmişte kullanıldı.");
            current.Elle = false;
        }
        s.Slug = slug;
    }

    async Task Baglar(string tur, WebForm f, CancellationToken ct)
    {
        var r = f.Filtre;
        var hedefler = await db.Set<WebKayit>().AsNoTracking().Where(x => Sayfalar.Contains(x.Tur)).Select(x => new { x.Id, x.Tur, x.BolgeId }).ToListAsync(ct);
        bool Var(string tip, int? id) => id != null && hedefler.Any(x => x.Tur == tip && x.Id == id);
        if (tur is "kategori" or "liste" or "blog")
        {
            Dogrula(r.Mod is "oto" or "manuel" or "karma", "Seçim biçimi geçersiz.");
            Dogrula(r.Mod != "oto" || r.KriterVar(), "Otomatik seçim için en az bir koşul girin.");
            Dogrula(r.Kategoriler.All(x => tur != "kategori" && Var("kategori", x)), "Geçersiz kategori.");
            Dogrula(r.Min == null || r.Max == null || r.Min <= r.Max, "Kapasite aralığı geçersiz.");
            Dogrula((r.Mesafe == null) == (r.Metre == null), "Mesafe türü ve üst sınır birlikte girilmeli.");
            var reg = await db.Bolgeler.Select(x => x.Id).ToListAsync(ct);
            var features = await db.EmlakOzellikleri.Select(x => x.Id).ToListAsync(ct);
            Dogrula(r.Bolgeler.All(reg.Contains) && r.Ozellikler.All(features.Contains), "Bölge veya özellik bulunamadı.");
            if (r.Kural != null) Dogrula(r.Durum is "izinli" or "yasak" or "kosullu" &&
                await db.Set<EmlakTanim>().AnyAsync(x => x.Id == r.Kural && x.Tur == "kural" && x.Aktif, ct), "Geçersiz ev kuralı.");
            if (r.Mesafe != null) Dogrula(await db.Set<EmlakTanim>().AnyAsync(x => x.Id == r.Mesafe && x.Tur == "mesafe" && x.Aktif, ct), "Geçersiz mesafe.");
        }
        if (tur == "bolge") Dogrula(f.BolgeId != null && await db.Bolgeler.AnyAsync(b => b.Id == f.BolgeId, ct), "Bölge bulunamadı.");
        else f.BolgeId = null;
        if (tur is not ("menu" or "anasayfa")) f.Parcalar = [];
        var byCode = new Dictionary<string, WebParca>();
        foreach (var p in f.Parcalar)
        {
            Dogrula(p.Kod != "" && byCode.TryAdd(p.Kod, p), "Bölüm kimliği geçersiz.");
            Link(p.Url); Link(p.Video, false); Resim(p.Resim); Renk(p.Renk);
            p.Icerik = html.Sanitize(p.Icerik);
            if (tur == "menu")
            {
                Dogrula(p.Konum is "ust" or "alt" && p.Baslik.Trim() != "", "Menü adı ve konumunu girin.");
                Dogrula(p.Tip is "grup" or "ana" or "iletisim" or "sss" or "yazilar" or "villalar" ||
                    p.Tip == "link" && p.Url != "" || Sayfalar.Contains(p.Tip) && Var(p.Tip, p.Hedef), "Menü hedefi eksik veya geçersiz.");
            }
            else
            {
                Dogrula(p.Duzen is "slider" or "grid" && (p.Mobil || p.Masaustu), "En az bir ekran seçin.");
                Dogrula(p.Tip is "hero" or "son" or "manuel" or "indirim" or "firsat" or "kategoriler" or "bolgeler" or "yazilar" or "yorumlar" or "sss" or "metin" ||
                    p.Tip is "kategori" or "bolge" or "liste" && Var(p.Tip, p.Hedef), "Bölüm kaynağını seçin.");
            }
        }
        if (tur == "menu") foreach (var p in f.Parcalar.Where(x => x.Ust != ""))
                Dogrula(byCode.TryGetValue(p.Ust, out var parent) && parent.Konum == p.Konum && parent.Ust == "" && parent.Tip == "grup" && p.Tip != "grup", "Üst menü aynı alanda bir açılır grup olmalı.");
        var ids = f.Uyeler.Select(x => x.Id).Concat(f.Parcalar.SelectMany(x => x.Villalar)).ToHashSet();
        if (f.Villa is int id) ids.Add(id);
        if (ids.Count != 0) Dogrula(await db.Emlaklar.CountAsync(x => !x.IsDeleted && ids.Contains(x.Id), ct) == ids.Count, "Silinmiş bir villa seçili. Seçimi kontrol edin.");
    }

    public async Task<WebForm> Kaydet(string tur, WebForm f, CancellationToken ct)
    {
        Dogrula(Gecerli(tur), "Tür geçersiz.");
        var table = db.Set<WebKayit>();
        var row = f.Id == 0 ? new WebKayit { Tur = tur } :
            await table.Include(x => x.Uyeler).SingleOrDefaultAsync(x => x.Id == f.Id && x.Tur == tur, ct) ?? throw new DbUpdateConcurrencyException();
        if (f.Id != 0) Dogrula(f.Sabit == row.Oku().Sabit && row.BolgeId == (tur == "bolge" ? f.BolgeId : null), "Sayfa bağlantısı değiştirilemez.");
        Surum(row, f.Surum);
        f.Ad = f.Ad.Trim();
        if (Tekiller.Contains(tur)) row.Tekil = tur;
        if (tur is not ("menu" or "anasayfa" or "seo")) Dogrula(f.Ad != "", "Başlık veya ad zorunludur.");
        if (tur == "bolge") row.Tekil = "bolge-" + f.BolgeId;
        if (tur is "yorum" or "talep")
        {
            Dogrula(f.Ozet.Trim() != "", "Mesaj gerekli.");
            if (tur == "talep") Dogrula(f.Durum is "yeni" or "goruldu" or "aranacak" or "kapandi", "Talep durumu geçersiz.");
            else Dogrula(f.Villa != null, "Yorum için villa seçin.");
            f.Tarih ??= DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
        }
        if (tur == "blog") f.Tarih ??= DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
        f.Icerik = html.Sanitize(f.Icerik);
        SeoService.CopyText(f.Seo, f.Seo, false, html);
        f.Seo.Canonical = SeoService.Canonical(f.Seo.Canonical);
        f.Seo.OgFotografId = null;
        Dogrula(f.Seo.TwitterCard is "summary" or "summary_large_image", "Kart türü geçersiz.");
        Dogrula((f.Lat == null) == (f.Lng == null), "Her iki koordinatı girin.");
        Dogrula(f.Sorular.All(x => x.Soru.Trim() != "" && x.Cevap.Trim() != ""), "Boş soru veya cevap var.");
        Resim(f.Kapak); Resim(f.Paylasim); f.Galeri.ForEach(Resim); Ayarlar(f.Ayar);
        if (tur is not ("kategori" or "liste" or "blog")) f.Uyeler = [];
        Dogrula(f.Uyeler.Select(x => x.Id).Distinct().Count() == f.Uyeler.Count, "Yinelenen villa seçimi.");
        await Baglar(tur, f, ct);
        row.BolgeId = f.BolgeId;
        await Adres(row, f, ct);
        row.Uyeler.RemoveAll(x => !f.Uyeler.Any(u => u.Id == x.EmlakId));
        foreach (var s in f.Uyeler) Uye(row.Uyeler, s);
        f.Uyeler = [];
        row.Veri = JsonSerializer.Serialize(f);
        if (f.Id == 0) table.Add(row);
        await db.SaveChangesAsync(ct);
        return row.Oku();
    }

    public async Task Sil(string tur, int id, Guid surum, CancellationToken ct)
    {
        var row = await db.Set<WebKayit>().SingleOrDefaultAsync(x => x.Id == id && x.Tur == tur, ct) ?? throw new DbUpdateConcurrencyException();
        Surum(row, surum);
        Dogrula(!Tekiller.Contains(tur) && row.Oku().Sabit == "", "Sistem kaydı silinemez.");
        if (Sayfalar.Contains(tur))
        {
            var all = await db.Set<WebKayit>().AsNoTracking().Where(x => x.Tur == "liste" || x.Tur == "blog" || x.Tur == "menu" || x.Tur == "anasayfa").ToListAsync(ct);
            Dogrula(!all.Select(x => x.Oku()).Any(x => x.Filtre.Kategoriler.Contains(id) || x.Parcalar.Any(p => p.Hedef == id)),
                "Bu kayıt başka bir sayfada, menüde veya ana sayfada kullanılıyor. Önce bağlantıyı kaldırın.");
            // Adresleri başka bir içeriğe yanlışlıkla devretme. Yayından kaldırılmış kökler korunur.
            row.Tur = "arsiv"; row.Tekil = null; row.BolgeId = null;
            await db.Entry(row).Collection(x => x.Uyeler).LoadAsync(ct);
            row.Uyeler.Clear();
        }
        else db.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}
