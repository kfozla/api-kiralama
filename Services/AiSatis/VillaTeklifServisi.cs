using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using api_kiralama.Repositories;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed class VillaTeklifServisi(AppDbContext db, EmlakRepository portfoy, RezervasyonService rezervasyon)
{
    public async Task<List<Secenek>> Ara(Hafiza h, int adet, string? ad, int? sadeceId,
        CancellationToken ct, IReadOnlySet<int>? onceki = null, IReadOnlySet<int>? haric = null)
    {
        var request = new AdvancedSearchRequest
        {
            Giris = h.Giris,
            Cikis = h.Cikis,
            MinKapasite = h.Kisi,
            BolgeId = h.BolgeId,
            OzellikIds = h.OzellikIds,
            VillaAdi = ad,
            PageSize = 50
        };
        var list = new List<Secenek>();
        // Aynı arama ve tarih kuralları. Fotoğraf URL'si üretmeye gerek yok.
        do
        {
            ct.ThrowIfCancellationRequested();
            var page = await portfoy.AdvancedSearchAsync(request);
            var ids = page.Items.Where(v => v.Yayinda && (!sadeceId.HasValue || v.Id == sadeceId))
                .Where(v => onceki == null || onceki.Contains(v.Id))
                .Where(v => haric == null || !haric.Contains(v.Id))
                .Select(v => v.Id).ToArray();
            if (ids.Length > 0)
            {
                var villas = await db.Emlaklar.AsNoTracking().Where(e =>
                    ids.Contains(e.Id) && e.Yayinda && !e.IsDeleted).ToDictionaryAsync(e => e.Id, ct);
                foreach (int id in ids)
                {
                    if (!villas.TryGetValue(id, out var villa)) continue;
                    var fiyat = await Fiyat(villa, h);
                    if (fiyat == null || fiyat.Toplam > h.Butce) continue;
                    list.Add(fiyat);
                    if (list.Count == adet) return list;
                }
            }
            if (request.Page >= page.TotalPages) break;
            request.Page++;
        } while (request.Page <= 10);
        return list;
    }

    private async Task<Secenek?> Fiyat(Emlak villa, Hafiza h)
    {
        var start = h.Giris!.Value;
        var end = h.Cikis!.Value;
        try
        {
            var tutar = await rezervasyon.CalculatePriceAsync(villa.Id, start, end);
            var temizlik = RezervasyonService.CalculateCleaningFee(villa, end.DayNumber - start.DayNumber);
            return tutar <= 0 ? null : new Secenek(villa.Id, villa.EmlakAdı, tutar, temizlik, villa.HasarDepozitosu);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("için geçerli tek bir fiyat") ||
              ex.Message.Contains("çakışan indirim") || ex.Message.Contains("indirim yüzdesi"))
        {
            return null;
        }
    }

    public async Task<string?> Detay(int id, CancellationToken ct)
    {
        var v = await db.Emlaklar.AsNoTracking().Include(x => x.EmlakOzellikleri)
            .Include(x => x.HavuzBilgileri).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id && x.Yayinda && !x.IsDeleted, ct);
        if (v == null) return null;

        var havuzlar = (v.HavuzBilgileri ?? []).Select(p =>
            p.HavuzTipi + " (" + p.HavuzKorunakTipi.ToString().Replace('_',' ') + ")");
        var ozellikler = v.EmlakOzellikleri.Select(x => x.OzellikAdi).Concat(havuzlar);
        return $"{v.EmlakAdı} • {v.Kapasite} kişi, {v.YatakOdasıSayısı} yatak odası, {v.BanyoSayısı} banyo. " +
               $"Minimum {v.MinimumKonaklamaSuresi} gece. " + string.Join(", ", ozellikler.Take(14));
    }

    public Task<Rezervasyon> Kaydet(Hafiza h)
    {
        var isim = h.AdSoyad!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return rezervasyon.KaydiEkleAsync(new RezervasyonRequest
        {
            EmlakId = h.Secim!.Id,
            GirisTarihi = h.Giris!.Value,
            CikisTarihi = h.Cikis!.Value,
            KisiSayisi = h.Kisi!.Value,
            MusteriAd = string.Join(" ", isim.SkipLast(1)),
            MusteriSoyad = isim.Last(),
            Telefon = h.Telefon!
        }, h.Secim);
    }
}
