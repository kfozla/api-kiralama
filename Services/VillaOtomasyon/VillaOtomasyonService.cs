using System.Data;
using System.Security.Cryptography;
using System.Text;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.VillaOtomasyon;

public class VillaOtomasyonService
{
    private readonly AppDbContext _context;
    private readonly EmlakService _emlak;
    private readonly EmlakTakvimLock _takvimLock;
    private readonly VillaGuvenliWebService _web;

    public VillaOtomasyonService(
        AppDbContext context, EmlakService emlak,
        EmlakTakvimLock takvimLock, VillaGuvenliWebService web)
    {
        _context = context;
        _emlak = emlak;
        _takvimLock = takvimLock;
        _web = web;
    }

    public async Task<EmlakResponse> CreateAsync(VillaOtomasyonOlusturRequest request, CancellationToken ct)
    {
        var source = _web.ValidateUrl(request.KaynakUrl).AbsoluteUri;
        // Bilgiler eksik olsa dahi yayınlama kararı kullanıcıya aittir.
        request.Emlak.Yayinda = false;

        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable, ct);

        if (await _context.Emlaklar.AnyAsync(e =>
                !e.IsDeleted && e.OtomasyonKaynakUrl == source, ct))
            throw new InvalidOperationException("Bu kaynak linkten daha önce villa oluşturulmuş.");

        var villa = await _emlak.AddAsync(request.Emlak);
        var row = await _context.Emlaklar.FirstAsync(e => e.Id == villa.Id, ct);
        row.OtomasyonKaynakUrl = source;
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return villa;
    }

    public async Task<object> SourcesAsync(int id, CancellationToken ct)
    {
        var row = await _context.Emlaklar.AsNoTracking()
            .Where(e => e.Id == id && !e.IsDeleted)
            .Select(e => new
            {
                e.OtomasyonKaynakUrl,
                e.OtomasyonFiyatKaynakUrl,
                e.OtomasyonDriveKlasorId
            }).FirstOrDefaultAsync(ct);
        return row ?? throw new KeyNotFoundException("Emlak bulunamadı.");
    }

    public static void ValidateRange(DateOnly start, DateOnly end)
    {
        if (start < VillaAiAnalizService.Today() || start >= end ||
            end.DayNumber - start.DayNumber > 1096)
            throw new ArgumentException("Yalnızca bugünden başlayan/ileri, en fazla 1096 gecelik aralıklar kabul edilir.");
    }

    private async Task EnsureVillaAsync(int id, CancellationToken ct)
    {
        if (!await _context.Emlaklar.AnyAsync(e => e.Id == id && !e.IsDeleted, ct))
            throw new KeyNotFoundException("Emlak bulunamadı.");
    }

    public record FiyatSatiri(DateOnly BaslangicTarihi, DateOnly BitisTarihi, decimal GecelikFiyat);
    public record FiyatPlan(
        int EmlakId, string? KaynakUrl, bool Degistir,
        List<FiyatSatiri> Mevcut, List<FiyatSatiri> Yeni,
        List<VillaFiyatDonemi> Atlanan, List<int> SilinecekIds);

    private async Task<FiyatPlan> PlanPricesAsync(
        int id, VillaFiyatAktarRequest request, CancellationToken ct)
    {
        await EnsureVillaAsync(id, ct);
        if (request.Fiyatlar == null || request.Fiyatlar.Count is < 1 or > 200)
            throw new ArgumentException("1–200 fiyat dönemi seçiniz.");

        var source = string.IsNullOrWhiteSpace(request.KaynakUrl)
            ? null : _web.ValidateUrl(request.KaynakUrl).AbsoluteUri;
        if (request.Fiyatlar.Any(x => x == null))
            throw new ArgumentException("Geçersiz fiyat dönemi.");

        var incoming = request.Fiyatlar.OrderBy(x => x.BaslangicTarihi).ToList();
        for (int i = 0; i < incoming.Count; i++)
        {
            var item = incoming[i];
            ValidateRange(item.BaslangicTarihi, item.BitisTarihi);
            if (item.ParaBirimi != "TRY" || item.GecelikFiyat <= 0 ||
                item.GecelikFiyat > 999999999m || decimal.Round(item.GecelikFiyat, 2) != item.GecelikFiyat)
                throw new ArgumentException("Fiyat pozitif, en fazla iki ondalıklı ve TRY olmalıdır.");

            if (i > 0 && incoming[i - 1].BitisTarihi > item.BaslangicTarihi)
                throw new ArgumentException("Seçilen fiyat dönemleri birbiriyle çakışıyor.");
        }

        var start = incoming[0].BaslangicTarihi;
        var end = incoming[^1].BitisTarihi;
        var old = await _context.EmlakFiyatlari.AsNoTracking()
            .Where(x => x.EmlakId == id && x.BaslangicTarihi < end && x.BitisTarihi > start)
            .OrderBy(x => x.BaslangicTarihi).ThenBy(x => x.Id).ToListAsync(ct);

        var affected = new List<EmlakFiyat>();
        var accepted = new List<FiyatSatiri>();
        var skipped = new List<VillaFiyatDonemi>();

        foreach (var item in incoming)
        {
            var overlaps = old.Where(x => x.BaslangicTarihi < item.BitisTarihi &&
                                           x.BitisTarihi > item.BaslangicTarihi).ToList();
            if (overlaps.Count > 0 && !request.MevcutFiyatlariDegistir)
            {
                skipped.Add(item);
                continue;
            }

            affected.AddRange(overlaps);
            accepted.Add(new(item.BaslangicTarihi, item.BitisTarihi, item.GecelikFiyat));
        }

        affected = affected.DistinctBy(x => x.Id).ToList();
        var replacement = new List<FiyatSatiri>(accepted);

        // Seçilen dönem dışındaki mevcut fiyatları parçalayarak koru.
        foreach (var item in affected)
        {
            var cursor = item.BaslangicTarihi;
            foreach (var period in accepted.Where(x =>
                         x.BaslangicTarihi < item.BitisTarihi && x.BitisTarihi > item.BaslangicTarihi))
            {
                if (cursor < period.BaslangicTarihi)
                    replacement.Add(new(cursor, period.BaslangicTarihi, item.GecelikFiyat));
                if (period.BitisTarihi > cursor)
                    cursor = period.BitisTarihi;
            }

            if (cursor < item.BitisTarihi)
                replacement.Add(new(cursor, item.BitisTarihi, item.GecelikFiyat));
        }

        var ordered = replacement.OrderBy(x => x.BaslangicTarihi).ToList();
        for (int i = 1; i < ordered.Count; i++)
            if (ordered[i - 1].BitisTarihi > ordered[i].BaslangicTarihi)
                throw new InvalidOperationException("Mevcut fiyat kayıtlarında çakışma var; önce düzeltin.");

        return new FiyatPlan(id, source, request.MevcutFiyatlariDegistir,
            old.Select(x => new FiyatSatiri(x.BaslangicTarihi, x.BitisTarihi, x.GecelikFiyat)).ToList(),
            ordered, skipped, affected.Select(x => x.Id).OrderBy(x => x).ToList());
    }

    public async Task<object> PreviewPricesAsync(int id, VillaFiyatAktarRequest request, CancellationToken ct)
    {
        var plan = await PlanPricesAsync(id, request, ct);
        return new { plan, onizlemeToken = TopluIslemOrtak.Token(plan) };
    }

    public async Task<object> ApplyPricesAsync(int id, VillaFiyatAktarRequest request, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await _takvimLock.LockAsync(id, ct);

        var plan = await PlanPricesAsync(id, request, ct);
        TopluIslemOrtak.Kontrol(request.OnizlemeToken, plan);

        var old = await _context.EmlakFiyatlari
            .Where(x => x.EmlakId == id && plan.SilinecekIds.Contains(x.Id)).ToListAsync(ct);
        _context.EmlakFiyatlari.RemoveRange(old);
        await _context.SaveChangesAsync(ct);

        _context.EmlakFiyatlari.AddRange(plan.Yeni.Select(x => new EmlakFiyat
        {
            EmlakId = id,
            BaslangicTarihi = x.BaslangicTarihi,
            BitisTarihi = x.BitisTarihi,
            GecelikFiyat = x.GecelikFiyat
        }));
        if (plan.KaynakUrl != null && plan.Yeni.Count > 0)
        {
            var villa = await _context.Emlaklar.FirstAsync(x => x.Id == id, ct);
            villa.OtomasyonFiyatKaynakUrl = plan.KaynakUrl;
        }
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new { eklenenKayit = plan.Yeni.Count, silinenKayit = old.Count, atlanan = plan.Atlanan };
    }

    public record BlokeSatiri(DateOnly BaslangicTarihi, DateOnly BitisTarihi, bool Cakisma, bool ZatenAktarilmis);
    public record BlokePlan(int EmlakId, string KaynakUrl, string Aciklama, List<BlokeSatiri> Donemler);

    private async Task<BlokePlan> PlanBlocksAsync(
        int id, VillaBlokeAktarRequest request, CancellationToken ct)
    {
        await EnsureVillaAsync(id, ct);
        var source = _web.ValidateUrl(request.KaynakUrl).AbsoluteUri;
        if (request.Blokeler == null || request.Blokeler.Count is < 1 or > 200)
            throw new ArgumentException("1–200 bloke dönemi seçiniz.");

        if (request.Blokeler.Any(x => x == null))
            throw new ArgumentException("Geçersiz bloke dönemi.");

        var ranges = request.Blokeler.Select(x => (x.BaslangicTarihi, x.BitisTarihi))
            .Distinct().OrderBy(x => x.BaslangicTarihi).ThenBy(x => x.BitisTarihi).ToList();
        var tag = "Web aktarımı: " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..24];

        foreach (var r in ranges)
            ValidateRange(r.BaslangicTarihi, r.BitisTarihi);

        var start = ranges.Min(x => x.BaslangicTarihi);
        var end = ranges.Max(x => x.BitisTarihi);
        var blocks = await _context.EmlakBlokeTarihler.AsNoTracking()
            .Where(x => x.EmlakId == id && x.BaslangicTarihi < end && x.BitisTarihi > start).ToListAsync(ct);
        var reservations = await _context.Rezervasyonlar.AsNoTracking()
            .Where(x => x.EmlakId == id && x.Durum != RezervasyonDurumu.IptalEdildi &&
                x.GirisTarihi < end && x.CikisTarihi > start).ToListAsync(ct);

        var result = new List<BlokeSatiri>();
        foreach (var r in ranges)
        {
            var duplicate = blocks.Any(b => b.Aciklama == tag &&
                b.RezervasyonId == null && b.IcalEtkinlikId == null &&
                b.BaslangicTarihi == r.BaslangicTarihi && b.BitisTarihi == r.BitisTarihi);

            var conflict = blocks.Any(b =>
                b.BaslangicTarihi < r.BitisTarihi && b.BitisTarihi > r.BaslangicTarihi) ||
                reservations.Any(x => x.GirisTarihi < r.BitisTarihi && x.CikisTarihi > r.BaslangicTarihi);

            result.Add(new(r.BaslangicTarihi, r.BitisTarihi, conflict, duplicate));
        }

        return new BlokePlan(id, source, tag, result);
    }

    public async Task<object> PreviewBlocksAsync(int id, VillaBlokeAktarRequest request, CancellationToken ct)
    {
        var plan = await PlanBlocksAsync(id, request, ct);
        return new { plan, onizlemeToken = TopluIslemOrtak.Token(plan) };
    }

    public async Task<object> ApplyBlocksAsync(int id, VillaBlokeAktarRequest request, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await _takvimLock.LockAsync(id, ct);

        var plan = await PlanBlocksAsync(id, request, ct);
        TopluIslemOrtak.Kontrol(request.OnizlemeToken, plan);

        // Bağımsız web blokeleri mevcut rezervasyonu/blokeyi silmez.
        // Böylece rezervasyon iptal edilse bile dış kaynağın kapalı tarihleri korunur.
        var added = plan.Donemler.Where(x => !x.ZatenAktarilmis).ToList();
        _context.EmlakBlokeTarihler.AddRange(added.Select(x => new EmlakBlokeTarih
        {
            EmlakId = id,
            BaslangicTarihi = x.BaslangicTarihi,
            BitisTarihi = x.BitisTarihi,
            Aciklama = plan.Aciklama,
            RezervasyonId = null,
            IcalEtkinlikId = null
        }));
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new { eklenen = added.Count, atlanan = plan.Donemler.Count - added.Count };
    }
}
