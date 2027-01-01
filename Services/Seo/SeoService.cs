using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace api_kiralama.Services.Seo;

public sealed class SeoService(AppDbContext db, HtmlContentService html)
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "admin","api","login","dashboard","emlaklar","villa","villalar","blog","iletisim","teklif",
        "arama","ara","public","rezervasyon","kategoriler","bolgeler","hakkimizda","sss","sitemap","robots",
        "kiralama-sozlesmesi","musteri-aydinlatma-metni","gizlilik-politikasi","cerez-politikasi","seo","assets","static"
    };

    public static string Normalize(string value)
    {
        var s = value.Replace('İ','i').Replace('ı','i').ToLowerInvariant().Normalize(NormalizationForm.FormD);
        s = Regex.Replace(s, @"\p{Mn}", "");
        return Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
    }

    private static string Limit(string s, int n) => s[..Math.Min(n,s.Length)].TrimEnd('-');

    private static string Assign(Emlak villa, string? region, HashSet<string> used)
    {
        var root = Limit(Normalize(villa.EmlakAdı), 160);
        if (root == "") root = "villa-kiralama";
        if (Reserved.Contains(root)) root = "villa-" + root;
        if (used.Add(root)) return root;
        var suffix = Normalize(region ?? "");
        var stem = suffix == "" ? root : Limit(Limit(root,124) + "-" + suffix,160);
        if (used.Add(stem)) return stem;
        for (var n=2; ; n++)
        {
            var candidate = Limit(stem,148) + "-" + n.ToString(CultureInfo.InvariantCulture);
            if (used.Add(candidate)) return candidate;
        }
    }

    public static string StateOf(string? slug,string? title,string? desc,string? heading,bool extra)
    {
        var fields=new[]{title,desc,heading};
        if (!string.IsNullOrEmpty(slug) && fields.All(x=>!string.IsNullOrEmpty(x))) return "tam";
        return extra || fields.Any(x=>!string.IsNullOrEmpty(x)) ? "eksik" : "yok";
    }

    public static string State(SeoForm? v)
    {
        if (v is null) return "yok";
        return StateOf(v.Slug,v.Baslik,v.Aciklama,v.H1,new[] { v.Odak,v.Kelimeler,v.Ozet,v.Icerik,v.OgBaslik,v.OgAciklama,v.Canonical }
            .Any(s=>s.Length>0) || v.OgFotografId != null);
    }

    private static string Text(string? value) => Regex.Replace(value ?? "", @"\s+", " ").Trim();

    public static void CopyText(SeoForm target, SeoForm source, bool onlyMissing, HtmlContentService sanitizer)
    {
        string Pick(string old, string value) => onlyMissing && old.Length>0 ? old : Text(value);
        target.Baslik = Pick(target.Baslik,source.Baslik);
        target.Aciklama = Pick(target.Aciklama,source.Aciklama);
        target.H1 = Pick(target.H1,source.H1);
        target.Odak = Pick(target.Odak,source.Odak);
        target.Ozet = Pick(target.Ozet,source.Ozet);
        target.OgBaslik = Pick(target.OgBaslik,source.OgBaslik);
        target.OgAciklama = Pick(target.OgAciklama,source.OgAciklama);
        if (!onlyMissing || target.Kelimeler.Length==0)
            target.Kelimeler = string.Join(", ", Text(source.Kelimeler).Split(',',StringSplitOptions.TrimEntries |
                StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase));
        if (!onlyMissing || target.Icerik.Length==0)
        {
            var clean = sanitizer.Sanitize(source.Icerik);
            target.Icerik = string.IsNullOrWhiteSpace(System.Net.WebUtility.HtmlDecode(Regex.Replace(clean,"<[^>]*>",""))) ? "" : clean;
        }
        if (target.Kelimeler.Length>1200 || target.Icerik.Length>100000)
            throw new ArgumentException("SEO içeriğini veya anahtar kelime listesini kısaltın.");
    }

    public static void Verify(SeoForm row, Guid version)
    {
        if (row.Surum!=version) throw new ArgumentException("SEO bilgileri değişmiş. Sayfayı yenileyin.");
    }

    public static bool Ayrilmis(string slug) => Reserved.Contains(slug);

    public static string Canonical(string? raw)
    {
        var value = raw?.Trim() ?? "";
        if (value=="") return "";
        if (value.StartsWith('/') && !value.StartsWith("//") && !value.Contains('\\') &&
            !value.Contains('#') && !value.Any(char.IsWhiteSpace)) return value;
        if (!Uri.TryCreate(value,UriKind.Absolute,out var url) || url.Scheme!="https" ||
            url.UserInfo!="" || url.Fragment!="" || value.Contains('\\') || value.Any(char.IsWhiteSpace))
            throw new ArgumentException("Canonical için / ile başlayan yol veya tam HTTPS adresi girin.");
        return value;
    }

    public async Task Prepare(Emlak villa, SeoForm? form, CancellationToken ct = default)
    {
        if (villa.SeoKaydi==null) await Initialize(db, [villa], ct);
        if (form == null) return;
        var row = villa.SeoKaydi!;
        if (villa.Id>0 && db.Entry(row).State != EntityState.Detached) Verify(row,form.Surum);
        var canonical=Canonical(form.Canonical);
        var manual = !string.IsNullOrWhiteSpace(form.Slug);
        if (manual)
        {
            var slug = Normalize(form.Slug);
            if (slug.Length==0 || slug.Length>160 || Reserved.Contains(slug))
                throw new ArgumentException("Bu URL boş, geçersiz veya sistem için ayrılmış.");
            if (row.Slug!=slug)
            {
                var owner = await db.Set<SeoAdres>().SingleOrDefaultAsync(a=>a.Slug==slug,ct);
                if (owner!=null && owner.EmlakId!=villa.Id)
                    throw new ArgumentException("Bu adres başka bir ilanın veya sayfanın güncel ya da eski adresi. Farklı bir slug girin.");
                if (villa.Id==0) row.Adresler.Clear();
                if (owner==null) row.Adresler.Add(new SeoAdres{Slug=slug});
                else owner.Elle=false;
                row.Slug=slug;
            }
        }
        if (form.OgFotografId is int photo &&
            (villa.Id==0 || !await db.EmlakFotograflari.AnyAsync(x=>x.EmlakId==villa.Id && x.Id==photo,ct)))
            throw new ArgumentException("Paylaşım görseli bu villada bulunamadı. Kapak fotoğrafını seçin.");
        if (form.TwitterCard is not ("summary" or "summary_large_image"))
            throw new ArgumentException("Kart türü geçersiz.");
        CopyText(row,form,false,html);
        row.Canonical=canonical;
        row.OgFotografId=form.OgFotografId;
        row.TwitterCard=form.TwitterCard;
        row.Indeks=form.Indeks;
        row.Takip=form.Takip;
        row.Sitemap=form.Indeks && form.Sitemap;
        row.GorselIndeks=form.GorselIndeks;
        row.BuyukOnizleme=form.BuyukOnizleme;
        row.Surum=Guid.NewGuid();
    }

    public static async Task Initialize(AppDbContext db, IEnumerable<Emlak> villas, CancellationToken ct)
    {
        var used = (await db.Set<SeoAdres>().AsNoTracking().Select(x=>x.Slug).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var regions = await db.Bolgeler.AsNoTracking().ToDictionaryAsync(b=>b.Id,b=>b.Ad,ct);
        foreach (var villa in villas.Where(v=>v.SeoKaydi==null))
        {
            var slug = Assign(villa,regions.GetValueOrDefault(villa.BolgeId),used);
            villa.SeoKaydi = new EmlakSeo { Slug=slug, Surum=Guid.NewGuid(), Adresler=[new SeoAdres{Slug=slug}] };
        }
    }

    public static async Task Backfill(AppDbContext db, CancellationToken ct)
    {
        var missing = await db.Emlaklar.Where(e=> !e.IsDeleted && e.SeoKaydi==null)
            .OrderBy(e=>e.Id).ToListAsync(ct);
        if (missing.Count==0) return;
        await Initialize(db, missing, ct);
        await db.SaveChangesAsync(ct);
    }

    // Yalnız yayınlanan hedefler çözümlenir. Müşteri sitesi bu sonucu 301 için kullanabilir.
    public async Task<(int Id,string Slug,bool Redirect)?> Resolve(string path, CancellationToken ct)
    {
        var match = await (from a in db.Set<SeoAdres>()
                           join v in db.Emlaklar on a.EmlakId equals v.Id
                           where a.Slug==path && v.Yayinda && !v.IsDeleted
                           select new { v.Id, v.SeoKaydi!.Slug }).SingleOrDefaultAsync(ct);
        return match==null ? null : (match.Id,match.Slug,match.Slug!=path);
    }
}

public sealed class SeoInitializer(IServiceScopeFactory scopes, ILogger<SeoInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        for (int i=1; !ct.IsCancellationRequested; i++)
        {
            try
            {
                await using var scope=scopes.CreateAsyncScope();
                await SeoService.Backfill(scope.ServiceProvider.GetRequiredService<AppDbContext>(),ct);
                logger.LogInformation("SEO adresleri hazır.");
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError("SEO adresleri hazırlanamadı ({Type}). Migration durumunu kontrol edin.",e.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, i*15)),ct);
            }
        }
    }
}
