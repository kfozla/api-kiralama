using System.Data;
using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace api_kiralama.Services;

public sealed class TalepService(AppDbContext db, MusteriKatalog katalog, WebService web, EmlakTakvimLock takvim)
{
    static string Telefon(string value, bool okundu)
    {
        if (!okundu) throw new SiteHatasi(400, "Aydinlatma", "Aydınlatma metnini okuduğunuzu belirtin.");
        var tel = Regex.Replace(value.Trim(), @"[\s()\-]", "");
        if (!Regex.IsMatch(tel, @"\A\+?[0-9]{8,15}\z"))
            throw new SiteHatasi(400, "Telefon", "Geçerli bir telefon numarası girin.");
        return tel;
    }

    public async Task Iletisim(IletisimGirdi f, CancellationToken ct)
    {
        if (f.VillaId is int id && !await katalog.Yayinda(id, ct)) throw SiteHatasi.Yok();
        await web.Kaydet("talep", new WebForm
        {
            Ad = f.AdSoyad.Trim(),
            Telefon = Telefon(f.Telefon, f.AydinlatmaOkundu),
            Ozet = f.Mesaj.Trim(),
            Email = f.Email?.Trim() ?? "",
            Villa = f.VillaId
        }, ct);
    }

    public async Task<string> Gonder(TalepGirdi f, CancellationToken ct)
    {
        if (!await katalog.TalepAcik(ct)) throw new SiteHatasi(403, "TalepKapali", "Şu anda rezervasyon talebi alınmıyor.");
        if (f.IstekId == Guid.Empty) throw new SiteHatasi(400, "IstekId", "Benzersiz istek kimliği gerekli.");
        var tel = Telefon(f.Telefon, f.AydinlatmaOkundu);
        string Kontrol(RezervasyonTalebi x)
        {
            if (x.EmlakId != f.VillaId || x.Giris != f.Giris || x.Cikis != f.Cikis || x.Kisi != f.Kisi ||
                x.Telefon != tel || x.Ad != f.Ad.Trim() || x.Soyad != f.Soyad.Trim() || x.Email != f.Email?.Trim() ||
                x.Not != f.Not?.Trim() || x.Konaklama + x.Temizlik != f.Toplam || x.Depozito != f.Depozito)
                throw new SiteHatasi(409, "IstekId", "Bu istek kimliği başka bir form için kullanılmış.");
            return x.Kod;
        }
        var onceki = await db.RezervasyonTalepleri.AsNoTracking().SingleOrDefaultAsync(t => t.IstekId == f.IstekId, ct);
        if (onceki != null) return Kontrol(onceki);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await katalog.Yayinda(f.VillaId, ct)) throw SiteHatasi.Yok();
        try { await takvim.LockAsync(f.VillaId, ct); }
        catch (ArgumentException) { throw SiteHatasi.Yok(); }
        // Kilitte bekleyen paralel tekrar artık ilk isteğin kaydını görebilir.
        onceki = await db.RezervasyonTalepleri.AsNoTracking().SingleOrDefaultAsync(t => t.IstekId == f.IstekId, ct);
        if (onceki != null) return Kontrol(onceki);
        var fiyat = await katalog.Hesapla(f, ct);
        if (fiyat.Toplam != f.Toplam || fiyat.Depozito != f.Depozito)
            throw new SiteHatasi(409, "FiyatDegisti", "Fiyat veya depozito değişti. Yeni tutarı kontrol edip tekrar gönderin.");
        var simdi = DateTime.UtcNow;
        var row = new RezervasyonTalebi
        {
            IstekId = f.IstekId,
            OlusturmaUtc = simdi,
            AydinlatmaOkunduUtc = simdi,
            EmlakId = f.VillaId,
            Villa = fiyat.Villa,
            Giris = f.Giris,
            Cikis = f.Cikis,
            Kisi = f.Kisi,
            Ad = f.Ad.Trim(),
            Soyad = f.Soyad.Trim(),
            Telefon = tel,
            Email = f.Email?.Trim(),
            Not = f.Not?.Trim(),
            Konaklama = fiyat.Fiyat.Konaklama,
            Temizlik = fiyat.Fiyat.Temizlik,
            Depozito = fiyat.Depozito
        };
        db.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is MySqlException { Number: 1062 })
        {
            await tx.RollbackAsync(ct);
            var tekrar = await db.RezervasyonTalepleri.AsNoTracking().SingleOrDefaultAsync(t => t.IstekId == f.IstekId, ct);
            if (tekrar == null) throw;
            return Kontrol(tekrar);
        }
        await tx.CommitAsync(ct);
        return row.Kod;
    }

    public async Task<object> Liste(string durum, string? ara, int sayfa, int adet, CancellationToken ct)
    {
        var query = db.RezervasyonTalepleri.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(ara))
        {
            var text = ara.Trim();
            query = query.Where(x => x.Kod.Contains(text) || x.Villa.Contains(text) ||
                (x.Ad + " " + x.Soyad).Contains(text) || x.Telefon.Contains(text));
        }
        var yeni = await query.CountAsync(x => x.Durum == RezervasyonTalebi.Yeni, ct);
        if (durum != "hepsi") query = query.Where(x => x.Durum == durum);
        var toplam = await query.CountAsync(ct);
        var liste = await query.OrderByDescending(x => x.Id).Skip((sayfa - 1) * adet).Take(adet)
            .Select(x => new
            {
                x.Id,
                x.Kod,
                x.EmlakId,
                x.Villa,
                x.Ad,
                x.Soyad,
                x.Telefon,
                x.Email,
                x.Not,
                x.Giris,
                x.Cikis,
                x.Kisi,
                x.Konaklama,
                x.Temizlik,
                x.Depozito,
                toplam = x.Konaklama + x.Temizlik,
                x.Durum,
                x.RezervasyonId,
                x.OlusturmaUtc,
                x.IslemUtc
            }).ToListAsync(ct);
        return new { yeni, toplam, sayfa, adet, liste };
    }

    // İki operatörün işlemleri aynı satırda sıralanır. İptal ve dönüşüm son durumdur.
    public async Task<object> Islem(int id, RezervasyonService? rezervasyon, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var rows = await db.RezervasyonTalepleri
            .FromSqlInterpolated($"SELECT * FROM RezervasyonTalepleri WHERE Id = {id} FOR UPDATE")
            .AsTracking().ToListAsync(ct);
        var t = rows.SingleOrDefault() ?? throw new SiteHatasi(404, "TalepYok", "Talep bulunamadı.");
        var durum = rezervasyon == null ? RezervasyonTalebi.Iptal : RezervasyonTalebi.Islendi;
        if (t.Durum != RezervasyonTalebi.Yeni && t.Durum != durum)
            throw new SiteHatasi(409, "IslemYapildi", "Bu talep daha önce sonuçlandırılmış.");
        if (t.Durum == RezervasyonTalebi.Yeni)
        {
            if (rezervasyon != null)
            {
                if (t.Giris < MusteriKatalog.Bugun)
                    throw new SiteHatasi(409, "TarihGecti", "Giriş tarihi geçmiş. Müşteriyle yeni tarih belirleyin.");
                var r = await rezervasyon.KaydiEkleAsync(new RezervasyonRequest
                {
                    EmlakId = t.EmlakId,
                    GirisTarihi = t.Giris,
                    CikisTarihi = t.Cikis,
                    KisiSayisi = t.Kisi,
                    MusteriAd = t.Ad,
                    MusteriSoyad = t.Soyad,
                    Telefon = t.Telefon,
                    Email = t.Email,
                    TemizlikUcretiAlinsin = true
                }, new(t.EmlakId, t.Villa, t.Konaklama, t.Temizlik, t.Depozito));
                t.RezervasyonId = r.Id;
            }
            t.Durum = durum;
            t.IslemUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new { t.Id, t.Durum, t.RezervasyonId };
    }
}
