using System.Data;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class EmlakTopluDuzenlemeService
{
    private readonly AppDbContext _context;
    private readonly EmlakTakvimLock _takvimLock;
    private readonly HtmlContentService _htmlContentService;

    public EmlakTopluDuzenlemeService(AppDbContext context, EmlakTakvimLock takvimLock, HtmlContentService htmlContentService)
    {
        _context = context;
        _takvimLock = takvimLock;
        _htmlContentService = htmlContentService;
    }

    private async Task<(List<Emlak> Villalar, Dictionary<int, EmlakOzellik> Ozellikler, Dictionary<string, object> Alanlar)> Hazirla(
        TopluDuzenlemeRequest request,
        int[] ids,
        bool tracking,
        CancellationToken cancellationToken)
    {
        var q = _context.Emlaklar
            .Where(e => ids.Contains(e.Id) && !e.IsDeleted)
            .Include(e => e.EmlakOzellikleri)
            .Include(e => e.OneCıkanOzellikler)
            .AsSplitQuery();
        var villas = await (tracking ? q : q.AsNoTracking()).OrderBy(e => e.Id).ToListAsync(cancellationToken);
        if (villas.Count != ids.Length)
            throw new ArgumentException("Bazı villalar bulunamadı.");
        if (request.EmlakTipi.HasValue && !Enum.IsDefined(request.EmlakTipi.Value))
            throw new ArgumentException("Emlak tipi geçersiz.");
        if (request.BolgeId.HasValue && !await _context.Bolgeler.AnyAsync(x => x.Id == request.BolgeId, cancellationToken))
            throw new ArgumentException("Bölge bulunamadı.");
        if (request.EmlakSahibiId.HasValue && !await _context.EmlakSahipleri.AnyAsync(x => x.Id == request.EmlakSahibiId, cancellationToken))
            throw new ArgumentException("Ev sahibi bulunamadı.");
        if (request.OzellikModu is not ("ekle" or "kaldir" or "degistir"))
            throw new ArgumentException("Özellik modu geçersiz.");
        var featureIds = (request.OzellikIds ?? new())
            .Concat(request.OneCikanOzellikIds ?? new())
            .Distinct()
            .ToArray();
        var features = await _context.EmlakOzellikleri
            .Where(x => featureIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (features.Count != featureIds.Length)
            throw new ArgumentException("Bazı özellikler bulunamadı.");
        if (request.HavuzBilgileri?.Any(h => h == null || string.IsNullOrWhiteSpace(h.HavuzTipi) || h.En <= 0 || h.Boy <= 0 || h.Derinlik <= 0 || !Enum.IsDefined(h.HavuzKorunakTipi)) == true)
            throw new ArgumentException("Havuz bilgileri geçersiz.");
        var fields = new Dictionary<string, object>();
        foreach (var p in typeof(TopluDuzenlemeRequest).GetProperties())
        {
            if (p.Name is "EmlakIds" or "OnizlemeToken" or "OzellikModu")
                continue;
            var value = p.GetValue(request);
            if (value == null || value is string s && string.IsNullOrWhiteSpace(s))
                continue;
            if (value is System.Collections.ICollection c && c.Count == 0)
                continue;
            if (p.Name is "Açıklama" or "GenelBilgiler")
                value = _htmlContentService.Sanitize((string) value);
            fields.Add(p.Name, value);
        }
        if (fields.Count == 0)
            throw new ArgumentException("Güncellenecek alan seçin.");
        foreach (var v in villas)
        {
            var general = Yeni(v.EmlakOzellikleri.Select(x => x.Id), request.OzellikIds, request.OzellikModu);
            if (request.OneCikanOzellikIds is { Count: > 0 } && request.OzellikModu != "kaldir" && !request.OneCikanOzellikIds.All(general.Contains))
                throw new ArgumentException($"{v.EmlakAdı}: öne çıkan özellikler genel özelliklerde bulunmalı.");
        }
        return (villas, features, fields);
    }

    private static void AlanlariGuncelle(Emlak emlak, TopluDuzenlemeRequest request, Dictionary<string, object> fields)
    {
        if (request.EmlakSahibiId.HasValue)
        {
            emlak.EmlakSahibiId = request.EmlakSahibiId.Value;
        }
        if (request.BolgeId.HasValue)
        {
            emlak.BolgeId = request.BolgeId.Value;
        }
        if (request.EmlakTipi.HasValue)
        {
            emlak.EmlakTipi = request.EmlakTipi.Value;
        }
        if (fields.TryGetValue(nameof(request.Açıklama), out var aciklama))
        {
            emlak.Açıklama = (string) aciklama;
        }
        if (fields.TryGetValue(nameof(request.GenelBilgiler), out var genelBilgiler))
        {
            emlak.GenelBilgiler = (string) genelBilgiler;
        }
        if (request.Kapasite.HasValue)
        {
            emlak.Kapasite = request.Kapasite.Value;
        }
        if (request.YatakOdasıSayısı.HasValue)
        {
            emlak.YatakOdasıSayısı = request.YatakOdasıSayısı.Value;
        }
        if (request.BanyoSayısı.HasValue)
        {
            emlak.BanyoSayısı = request.BanyoSayısı.Value;
        }
        if (request.KomisyonOrani.HasValue)
        {
            emlak.KomisyonOrani = request.KomisyonOrani.Value;
        }
        if (request.Latitude.HasValue)
        {
            emlak.Latitude = request.Latitude.Value;
        }
        if (request.Longitude.HasValue)
        {
            emlak.Longitude = request.Longitude.Value;
        }
        if (request.GirisSaati.HasValue)
        {
            emlak.GirisSaati = request.GirisSaati.Value;
        }
        if (request.CikisSaati.HasValue)
        {
            emlak.CikisSaati = request.CikisSaati.Value;
        }
        if (request.HasarDepozitosu.HasValue)
        {
            emlak.HasarDepozitosu = request.HasarDepozitosu.Value;
        }
        if (request.TemizlikUcreti.HasValue)
        {
            emlak.TemizlikUcreti = request.TemizlikUcreti.Value;
        }
        if (request.MinimumKonaklamaSuresi.HasValue)
        {
            emlak.MinimumKonaklamaSuresi = request.MinimumKonaklamaSuresi.Value;
        }
        if (request.MinimumKonaklamaTemizlik.HasValue)
        {
            emlak.MinimumKonaklamaTemizlik = request.MinimumKonaklamaTemizlik.Value;
        }
        if (request.OtoparkSayisi.HasValue)
        {
            emlak.OtoparkSayisi = request.OtoparkSayisi.Value;
        }
        if (request.Yayinda.HasValue)
        {
            emlak.Yayinda = request.Yayinda.Value;
        }
    }

    private static HashSet<int> Yeni(IEnumerable<int> old, List<int>? requested, string mode)
    {
        var result = old.ToHashSet();
        if (requested is not { Count: > 0 })
            return result;
        if (mode == "degistir")
            return requested.ToHashSet();
        if (mode == "ekle")
            result.UnionWith(requested);
        else
            result.ExceptWith(requested);
        return result;
    }

    private static object Snapshot(TopluDuzenlemeRequest request, List<Emlak> v, Dictionary<string, object> fields) => new
    {
        request.OzellikModu,
        fields,
        villalar = v.Select(e => new
        {
            e.Id,
            e.EmlakAdı,
            e.UpdatedAt,
            eski = fields.Keys
                .Where(k => k is not ("OzellikIds" or "OneCikanOzellikIds" or "HavuzBilgileri"))
                .ToDictionary(k => k, k => typeof(Emlak).GetProperty(k)!.GetValue(e)),
            ozellik = e.EmlakOzellikleri.Select(x => x.Id).OrderBy(x => x),
            oneCikan = e.OneCıkanOzellikler.Select(x => x.Id).OrderBy(x => x),
            havuz = e.HavuzBilgileri?
                .OrderBy(h => h.HavuzTipi)
                .ThenBy(h => h.En)
                .ThenBy(h => h.Boy)
                .ThenBy(h => h.Derinlik)
                .ThenBy(h => h.HavuzKorunakTipi)
        })
    };

    private static void HavuzlariGuncelle(Emlak e, TopluDuzenlemeRequest request)
    {
        if (request.HavuzBilgileri is { Count: > 0 })
        {
            e.HavuzBilgileri ??= new();
            e.HavuzBilgileri.Clear();
            foreach (var h in request.HavuzBilgileri)
                e.HavuzBilgileri.Add(new Havuz
            {
                HavuzTipi = h.HavuzTipi,
                En = h.En,
                Boy = h.Boy,
                Derinlik = h.Derinlik,
                HavuzKorunakTipi = h.HavuzKorunakTipi
            });
        }
    }

    private static void OzellikleriGuncelle(
        Emlak e,
        TopluDuzenlemeRequest request,
        Dictionary<int, EmlakOzellik> features)
    {
        if (request.OzellikIds is { Count: > 0 } || request.OneCikanOzellikIds is { Count: > 0 })
        {
            var general = Yeni(e.EmlakOzellikleri.Select(x => x.Id), request.OzellikIds, request.OzellikModu);
            var featured = Yeni(e.OneCıkanOzellikler
                .Select(x => x.Id), request.OneCikanOzellikIds, request.OzellikModu);
            featured.IntersectWith(general);
            foreach (var x in e.EmlakOzellikleri
                .Where(x => !general.Contains(x.Id))
                .ToList())
                e.EmlakOzellikleri.Remove(x);
            foreach (var id in general
                .Where(id => !e.EmlakOzellikleri.Any(x => x.Id == id)))
                e.EmlakOzellikleri.Add(features[id]);
            foreach (var x in e.OneCıkanOzellikler
                .Where(x => !featured.Contains(x.Id))
                .ToList())
                e.OneCıkanOzellikler.Remove(x);
            foreach (var id in featured
                .Where(id => !e.OneCıkanOzellikler.Any(x => x.Id == id)))
                e.OneCıkanOzellikler.Add(e.EmlakOzellikleri.First(x => x.Id == id));
        }
    }

    public async Task<object> PreviewAsync(TopluDuzenlemeRequest request, CancellationToken cancellationToken)
    {
        var (villalar, _, fields) = await Hazirla(request, TopluIslemOrtak.Idler(request), false, cancellationToken);
        var snap = Snapshot(request, villalar, fields);
        return new
        {
            plan = snap,
            onizlemeToken = TopluIslemOrtak.Token(snap)
        };
    }

    public async Task<object> ApplyAsync(TopluDuzenlemeRequest request, CancellationToken cancellationToken)
    {
        var ids = TopluIslemOrtak.Idler(request);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await TopluIslemOrtak.Kilitle(_takvimLock, ids, cancellationToken);
        var (villalar, features, fields) = await Hazirla(request, ids, true, cancellationToken);
        TopluIslemOrtak.Kontrol(request.OnizlemeToken, Snapshot(request, villalar, fields));
        foreach (var e in villalar)
        {
            AlanlariGuncelle(e, request, fields);
            HavuzlariGuncelle(e, request);
            OzellikleriGuncelle(e, request, features);

            e.UpdatedAt = DateTime.UtcNow;
        }
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new
        {
            guncellenen = villalar.Count,
            alanlar = fields.Keys
        };
    }
}
