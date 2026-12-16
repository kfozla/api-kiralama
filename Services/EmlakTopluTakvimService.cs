using System.Data;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public class EmlakTopluTakvimService
{
    private readonly AppDbContext _context;
    private readonly EmlakTakvimLock _takvimLock;

    public EmlakTopluTakvimService(AppDbContext context, EmlakTakvimLock takvimLock)
    {
        _context = context;
        _takvimLock = takvimLock;
    }

    private async Task<(List<TopluVilla> Villalar, List<TopluCakisma> Cakismalar)> Planla(
        TopluTakvimRequest request,
        int[] ids,
        CancellationToken cancellationToken)
    {
        TopluIslemOrtak.Tarih(request.BaslangicTarihi, request.BitisTarihi);
        var villas = await TopluIslemOrtak.Villalar(_context, ids, cancellationToken);
        var names = villas.ToDictionary(v => v.Id, v => v.Ad);
        var blocks = await _context.EmlakBlokeTarihler
            .AsNoTracking()
            .Where(b => ids.Contains(b.EmlakId) 
                && b.BaslangicTarihi < request.BitisTarihi 
                && b.BitisTarihi > request.BaslangicTarihi)
            .OrderBy(b => b.Id)
            .ToListAsync(cancellationToken);
        var conflicts = new List<TopluCakisma>();

        foreach (var block in blocks)
        {
            var reason = "Manuel bloke";

            if (block.RezervasyonId.HasValue)
                reason = "Rezervasyon";
            else if (block.IcalEtkinlikId.HasValue)
                reason = "iCal";

            conflicts.Add(new TopluCakisma(
                block.EmlakId,
                names[block.EmlakId],
                reason,
                block.BaslangicTarihi,
                block.BitisTarihi));
        }

        var reservations = await _context.Rezervasyonlar
            .AsNoTracking()
            .Where(b => ids.Contains(b.EmlakId) 
                && b.Durum == RezervasyonDurumu.Onaylandi 
                && b.GirisTarihi < request.BitisTarihi 
                && b.CikisTarihi > request.BaslangicTarihi)
            .OrderBy(b => b.Id)
            .ToListAsync(cancellationToken);
        foreach (var reservation in reservations)
        {
            if (blocks.Any(x => x.RezervasyonId == reservation.Id))
                continue;

            conflicts.Add(new TopluCakisma(
                reservation.EmlakId,
                names[reservation.EmlakId],
                "Onaylı rezervasyon",
                reservation.GirisTarihi,
                reservation.CikisTarihi));
        }

        return (villas, conflicts);
    }

    private static object Snapshot(TopluTakvimRequest request, List<TopluVilla> v, List<TopluCakisma> c) => new
    {
        request.BaslangicTarihi,
        request.BitisTarihi,
        request.Aciklama,
        v,
        c
    };

    public async Task<object> PreviewAsync(TopluTakvimRequest request, CancellationToken cancellationToken)
    {
        var (villalar, cakismalar) = await Planla(request, TopluIslemOrtak.Idler(request), cancellationToken);
        var cakisanIds = cakismalar.Select(x => x.EmlakId).ToHashSet();
        return new
        {
            villalar,
            cakismalar,
            uygun = villalar.Where(x => !cakisanIds.Contains(x.Id)),
            onizlemeToken = TopluIslemOrtak.Token(Snapshot(request, villalar, cakismalar))
        };
    }

    public async Task<object> ApplyAsync(TopluTakvimRequest request, CancellationToken cancellationToken)
    {
        var ids = TopluIslemOrtak.Idler(request);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await TopluIslemOrtak.Kilitle(_takvimLock, ids, cancellationToken);
        var (villalar, cakismalar) = await Planla(request, ids, cancellationToken);
        TopluIslemOrtak.Kontrol(request.OnizlemeToken, Snapshot(request, villalar, cakismalar));
        var cakisanIds = cakismalar.Select(x => x.EmlakId).ToHashSet();
        if (cakisanIds.Count > 0 && !request.CakisanlariAtla)
            throw new InvalidOperationException("Çakışan villalar var.");
        var uygunIds = ids.Where(id => !cakisanIds.Contains(id)).ToArray();
        if (uygunIds.Length == 0)
            throw new InvalidOperationException("Uygun villa yok.");
        _context.EmlakBlokeTarihler.AddRange(uygunIds.Select(id => new EmlakBlokeTarih
        {
            EmlakId = id,
            BaslangicTarihi = request.BaslangicTarihi,
            BitisTarihi = request.BitisTarihi,
            Aciklama = request.Aciklama,
            RezervasyonId = null,
            IcalEtkinlikId = null
        }));
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new
        {
            eklenen = uygunIds.Length,
            atlanan = cakisanIds.Count,
            cakismalar
        };
    }
}
