using api_kiralama.Services.YapayZeka;
using System.Data;
using System.Text.Json;
using api_kiralama.Data;
using api_kiralama.Dtos;
using api_kiralama.Hubs;
using api_kiralama.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed class SatisIsleyici(
    AppDbContext db, AiPanel panel, SatisAyarServisi ayarlar, SatisMotoru motor,
    INiyetOkuyucu ai, VillaTeklifServisi teklifler, KanalMesajServisi mesajlar,
    IServiceProvider services, IHubContext<OperationsHub> hub, ILogger<SatisIsleyici> logger)
{
    public async Task<bool> Siradaki(CancellationToken ct)
    {
        var (ayar, degisim) = await ayarlar.Oku(ct);
        var sinir = DateTime.UtcNow.AddSeconds(-ayar.BeklemeSaniye);
        var ilk = await db.Set<AiGorev>().AsNoTracking()
            .Where(g => g.Durum == "Yeni" && g.OlusturmaUtc <= sinir)
            .OrderBy(g => g.Id)
            .Select(g => new
            {
                Wa = g.WhatsAppMessageId != null,
                Id = g.WhatsAppMessageId != null ? g.WhatsAppMessage!.WhatsAppConversationId
                    : g.InstagramMessage!.InstagramConversationId
            }).FirstOrDefaultAsync(ct);
        if (ilk == null) return false;

        var kanal = new Kanal(ilk.Wa, ilk.Id);
        panel.SatisKaynak = kanal.Wa ? "WhatsApp" : "Instagram";
        try
        {
            return await Isle(kanal, ayar, degisim, ct);
        }
        catch (DbUpdateConcurrencyException) { return false; }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Kalıcı hatalı bir iş diğer müşterileri bekletmemeli. Commit sonrasında da tekrar gönderme.
            db.ChangeTracker.Clear();
            var durum = ex.GetType().Name;
            logger.LogError("AI işlemi kontrol gerektiriyor. Sohbet {Key}, hata {Hata}", kanal.Key, durum);
            await kanal.Isler(db).Where(x => x.Durum == "Yeni" || x.Durum == "Gonderiliyor")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Hata, durum)
                    .SetProperty(x => x.Durum, x => x.Durum == "Yeni" ? "Hata" : "Belirsiz"), ct);
            await Durdur(kanal, "İşlem kontrolü", ct);
            await Bildir(kanal, ct);
            return true;
        }
    }

    private async Task<bool> Isle(Kanal kanal, SatisAyarlari ayar, DateTime degisim, CancellationToken ct)
    {
        var sinir = DateTime.UtcNow.AddSeconds(-ayar.BeklemeSaniye);
        var isler = kanal.Isler(db);
        var bekleyen = isler.Where(x => x.Durum == "Yeni");
        // Kapalı veya önceki izinlerle oluşturulmuş işleri yeni ayarlara taşımayın.
        if (panel.Baslangic is DateTime gecis)
            await bekleyen.Where(g => g.OlusturmaUtc <= gecis)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Durum, "Pasif"), ct);
        var grup = await bekleyen.OrderByDescending(g => g.Id).Take(21).ToListAsync(ct);
        if (grup.Count == 0 || grup[0].OlusturmaUtc > sinir) return false;
        var son = grup[0];
        var ids = grup.Select(g => g.Id).ToArray();
        var secili = bekleyen.Where(g => ids.Contains(g.Id));
        var sohbet = await db.Set<AiSohbet>().SingleOrDefaultAsync(x => x.Anahtar == kanal.Key, ct)
            ?? new AiSohbet { Anahtar = kanal.Key };

        var mod = ayar.Mod(kanal.Wa);
        var basla = sohbet.DevirUtc > degisim ? sohbet.DevirUtc.Value : degisim;
        if (!ayarlar.Acik || !ayarlar.Izinli(kanal.Key) || mod == "Kapali" || sohbet.Manuel ||
            await kanal.PersonelYazdi(db, sohbet.DevirUtc, ct))
        {
            await secili.ExecuteUpdateAsync(s => s.SetProperty(x => x.Durum, "Pasif"), ct);
            return true;
        }

        var gelen = kanal.Wa
            ? await secili.Select(g => g.WhatsAppMessage!).Select(m => new Gelen(m.Id, m.SentAtUtc, m.Text, m.Type)).ToListAsync(ct)
            : await secili.Select(g => g.InstagramMessage!).Select(m => new Gelen(m.Id, m.SentAtUtc, m.Text, m.Type)).ToListAsync(ct);
        var alici = await kanal.Alici(db, ct);
        var now = DateTime.UtcNow;
        var tarih = gelen.Max(x => x.Tarih);
        if (alici == null || grup.Any(g => g.OlusturmaUtc <= basla) ||
            gelen.Any(m => m.Tarih <= now.AddHours(-24) || m.Tarih < basla.AddSeconds(-1) || m.Tarih > now.AddMinutes(1)))
        {
            await secili.ExecuteUpdateAsync(s => s.SetProperty(x => x.Durum, "SuresiDoldu"), ct);
            return true;
        }

        var saat = now.AddHours(-1);
        var yogun = grup.Count > 20 || await isler.CountAsync(g => g.OlusturmaUtc > saat &&
            (g.Durum == "Gonderildi" || g.Durum == "Oneri"), ct) >= 30;
        var riskli = await isler.AnyAsync(x => (x.Durum == "Gonderiliyor" || x.Durum == "Belirsiz")
            && x.OlusturmaUtc > (sohbet.DevirUtc ?? DateTime.MinValue), ct);
        if (riskli)
        {
            await Durdur(kanal, "Önceki gönderimi kontrol edin", ct);
            await secili.ExecuteUpdateAsync(s => s.SetProperty(x => x.Durum, "Pasif"), ct);
            return true;
        }
        var h = Hafiza.Yukle(sohbet, degisim);
        var metin = string.Join("\n", gelen.OrderBy(m => m.Tarih).ThenBy(m => m.Id).Select(m => m.Metin));
        var canli = mod == "Otomatik" && ayarlar.Canli;
        // Öneri modunda onay veya kimlik toplama süreci başlatılmaz.
        if (!canli) ayar.RezervasyonAc = false;

        Yanit cevap;
        try
        {
            if (yogun) cevap = SatisMotoru.Devret("Mesaj limiti");
            else if (gelen.Any(m => m.Tip != "text" || string.IsNullOrWhiteSpace(m.Metin)))
                cevap = SatisMotoru.Devret("Medya mesajı");
            else
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                var gecmis = await SohbetGecmisi.Oku(db, kanal, gelen.Min(m => m.Id), timeout.Token);
                cevap = await motor.Isle(h, metin, kanal.Wa ? alici.Musteri : null, ayar, timeout.Token, gecmis);
            }
        }
        catch (AiLimitHatasi)
        {
            // Müşteriye mali bilgi veya otomatik yanıt gönderme.
            await secili.ExecuteUpdateAsync(s => s.SetProperty(x => x.Durum, "Pasif")
                .SetProperty(x => x.Hata, "AiButce"), ct);
            await Durdur(kanal, "Yapay zekâ bütçesi", ct);
            await Bildir(kanal, ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            h = Hafiza.Yukle(sohbet, degisim);
            son.Hata = ex.GetType().Name;
            cevap = SatisMotoru.Devret("Analiz hatası");
        }

        string mesaj;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            // Model çağrısı sırasında gelen yeni mesaj, devir veya ayar değişikliği eski yanıtı iptal eder.
            if (!await panel.Guncel(ct) || (await ayarlar.Oku(ct)).Degisim != degisim ||
                await bekleyen.AnyAsync(x => x.Id > son.Id, ct) ||
                await kanal.PersonelYazdi(db, sohbet.DevirUtc, ct) ||
                await db.Set<AiSohbet>().AnyAsync(x => x.Anahtar == kanal.Key && x.Surum != sohbet.Surum, ct))
                return false;
            if (await secili.ExecuteUpdateAsync(s => s.SetProperty(x => x.Durum, "Birlesti"), ct) != ids.Length)
                return false;
            if (db.Entry(sohbet).State == EntityState.Detached) db.Add(sohbet);

            son.Token = ai.Token;
            son.Durum = canli ? "Gonderiliyor" : "Oneri";
            if (cevap.Kaydet)
            {
                if (!canli || !ayar.RezervasyonAc || h.Giris < SatisMotoru.Bugun || h.SonOnayUtc <= DateTime.UtcNow ||
                    !SatisMotoru.OnayMi(metin))
                    cevap = SatisMotoru.Devret("Onay kontrolü");
                else
                {
                    var guncel = (await teklifler.Ara(h, 1, null, h.Secim!.Id, ct)).SingleOrDefault();
                    if (guncel != h.Secim)
                    {
                        cevap = new("Fiyat veya müsaitlik değişti. Talep oluşturmadım. Ekibimiz sizinle ilgilenecek.",
                            Devir: "Teklif değişti");
                    }
                    else
                    {
                        var kayit = await teklifler.Kaydet(h);
                        h.KayitId = son.RezervasyonId = kayit.Id;
                        h.Asama = "Beklemede";
                        cevap = new($"Talebiniz oluşturuldu. Rezervasyon #{kayit.Id} personel onayını bekliyor. Henüz kesinleşmedi.",
                            Devir: "Rezervasyon bekliyor");
                    }
                }
            }

            mesaj = cevap.Metin;
            if (cevap.Link && canli && ayarlar.LinkHazir &&
                (cevap.Tekrar || h.SonTeklifImza != h.Imza() || !await db.EmlakPaylasimlar.AnyAsync(
                    x => x.Id == h.SonTeklifId && !x.IsRevoked && x.ExpiresAt > DateTime.UtcNow, ct)))
            {
                var paylasim = services.GetRequiredService<EmlakPaylasimService>();
                var link = await paylasim.OlusturAsync(new EmlakPaylasimOlusturRequest
                {
                    GirisTarihi = h.Giris, CikisTarihi = h.Cikis,
                    EmlakIds = h.Secenekler.Select(x => x.Id).ToList()
                });
                son.TeklifId = h.SonTeklifId = link.Id;
                h.SonTeklifImza = h.Imza();
                mesaj += $"\n{ayarlar.Site}/teklif/{Uri.EscapeDataString(link.Token)}";
            }
            if (mesaj.Length > 950)
            {
                cevap = SatisMotoru.Devret("Yanıt uzun");
                mesaj = cevap.Metin;
            }
            if (cevap.Devir != null)
            {
                h.OnayiKapat();
                sohbet.Manuel = true;
                sohbet.Sebep = cevap.Devir;
            }
            sohbet.Surum = Guid.NewGuid();
            sohbet.Bellek = JsonSerializer.Serialize(h);
            sohbet.GuncellemeUtc = DateTime.UtcNow;
            sohbet.Oneri = canli ? null : mesaj;
            if (canli) son.CevapId = await mesajlar.Hazirla(kanal, mesaj, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (canli)
        {
            var izin = await panel.Guncel(ct) && tarih > DateTime.UtcNow.AddHours(-24) &&
                (await ayarlar.Oku(ct)).Degisim == degisim &&
                !await kanal.PersonelYazdi(db, sohbet.DevirUtc, ct) &&
                !await db.Set<AiSohbet>().AnyAsync(x => x.Anahtar == kanal.Key && x.Surum != sohbet.Surum, ct) &&
                (son.RezervasyonId != null || !await bekleyen.AnyAsync(x => x.Id > son.Id, ct));
            await mesajlar.Teslim(kanal, alici, son, mesaj, izin, ct);
            if (!izin || son.Durum == "Belirsiz")
                await Durdur(kanal, "Gönderim kontrolü", ct);
        }
        await Bildir(kanal, ct);
        return true;
    }

    public async Task Durdur(Kanal kanal, string sebep, CancellationToken ct)
    {
        var row = await db.Set<AiSohbet>().SingleOrDefaultAsync(x => x.Anahtar == kanal.Key, ct);
        if (row == null)
        {
            row = new AiSohbet { Anahtar = kanal.Key };
            db.Add(row);
        }
        row.Manuel = true;
        row.Sebep = sebep;
        var h = Hafiza.Yukle(row, DateTime.MinValue);
        h.OnayiKapat();
        h.SonTeklifImza = null;
        row.Bellek = h.KayitId.HasValue ? "{}" : JsonSerializer.Serialize(h);
        row.Oneri = null;
        row.Surum = Guid.NewGuid();
        row.GuncellemeUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task Bildir(Kanal kanal, CancellationToken ct)
    {
        try
        {
            await hub.Clients.All.SendAsync(kanal.Sinyal, cancellationToken: ct);
            await hub.Clients.All.SendAsync("AiSatisChanged", kanal.Key, ct);
        }
        catch (Exception ex) { logger.LogWarning("AI bildirim hatası: {Tip}", ex.GetType().Name); }
    }
}
