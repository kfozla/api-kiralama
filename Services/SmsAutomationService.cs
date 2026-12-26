using System.Text.RegularExpressions;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services;

public sealed record SmsRezervasyonBilgisi(
    int RezervasyonId, string MusteriTelefon, string MusteriAdi,
    string VillaAdi, DateOnly Giris, DateOnly Cikis);

public sealed class SmsAutomationService
{
    private readonly AppDbContext _db;
    private readonly NetgsmPanel _panel;
    public SmsAutomationService(AppDbContext db, NetgsmPanel panel) { _db = db; _panel = panel; }
    private async Task<bool> Ekle(SmsGonderim row, CancellationToken ct)
    {
        var ready = await _panel.Hazirla(row, ct);
        _db.SmsGonderimler.Add(row);
        await _db.SaveChangesAsync(ct);
        return ready;
    }

    public async Task<SmsAyarlari> GetSettingsAsync(CancellationToken ct = default)
    {
        var settings = await _db.Set<SmsAyarlari>().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (settings is not null) return settings;
        settings = new SmsAyarlari();
        _db.Add(settings);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { _db.Entry(settings).State = EntityState.Detached; settings = await _db.Set<SmsAyarlari>().SingleAsync(x => x.Id == 1, ct); }
        return settings;
    }

    // Call once on transition to Onaylandi, while the approval transaction is still active.
    // smsGonderilsinMi: null = setting, true = send this time, false = skip this time.
    // Do NOT call when merely re-saving an already approved reservation.
    public async Task<bool> QueueOnApprovalAsync(SmsRezervasyonBilgisi reservation, bool? smsGonderilsinMi,
        CancellationToken ct = default)
    {
        var options = await GetSettingsAsync(ct);
        bool send = smsGonderilsinMi ?? options.OnayOtomatikGonder;
        if (!options.Aktif || !send) return false;
        var normalized = NormalizePhone(reservation.MusteriTelefon);
        if (normalized is null) return false;
        const string key = "REZERVASYON_ONAY_V1";
        if (await _db.Set<SmsGonderim>().AnyAsync(x => x.RezervasyonId == reservation.RezervasyonId && x.OlayAnahtari == key, ct)) return false;
        string body = options.OnayMesajSablonu
            .Replace("{Musteri}", reservation.MusteriAdi)
            .Replace("{Villa}", reservation.VillaAdi)
            .Replace("{Giris}", reservation.Giris.ToString("dd.MM.yyyy"))
            .Replace("{Cikis}", reservation.Cikis.ToString("dd.MM.yyyy"))
            .Replace("{RezervasyonNo}", reservation.RezervasyonId.ToString());
        if (body.Length > 2500) throw new InvalidOperationException("SMS mesaji cok uzun.");
        return await Ekle(new SmsGonderim
        {
            RezervasyonId = reservation.RezervasyonId, OlayAnahtari = key,
            Telefon = normalized, Mesaj = body
        }, ct);
    }
    // Must be called BEFORE cancellation transaction commit. Reservation data is the
    // original reservation (before status change); only a real transition triggers it.
    public async Task<bool> QueueOnCancellationAsync(
        SmsRezervasyonBilgisi reservation, bool? smsGonderilsinMi,
        CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (!settings.Aktif || !(smsGonderilsinMi ?? settings.IptalOtomatikGonder)) return false;
        return await QueueAsync(reservation, "REZERVASYON_IPTAL_V1", settings.IptalMesajSablonu, ct);
    }

    // The reminder scheduler calls this with the reservation's ACTUAL current dates.
    public async Task<bool> QueueReminderAsync(SmsRezervasyonBilgisi reservation,
        bool isCheckIn, DateOnly targetDate, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (!settings.Aktif) return false;
        if (isCheckIn ? !settings.GirisHatirlatmaAktif : !settings.CikisHatirlatmaAktif) return false;
        string key = (isCheckIn ? "GIRIS_" : "CIKIS_") + targetDate.ToString("yyyyMMdd");
        return await QueueAsync(reservation, key,
            isCheckIn ? settings.GirisMesajSablonu : settings.CikisMesajSablonu, ct);
    }

    private async Task<bool> QueueAsync(SmsRezervasyonBilgisi r, string key, string template, CancellationToken ct)
    {
        var phone = NormalizePhone(r.MusteriTelefon);
        if (phone is null) return false;
        bool exists = await _db.Set<SmsGonderim>().AnyAsync(
            x => x.RezervasyonId == r.RezervasyonId && x.OlayAnahtari == key, ct);
        if (exists) return false;
        string text = Render(template, r);
        if (text.Length > 1800) throw new InvalidOperationException("SMS mesaji cok uzun.");
        return await Ekle(new SmsGonderim {
            RezervasyonId = r.RezervasyonId, OlayAnahtari = key,
            Telefon = phone, Mesaj = text
        }, ct);
    }

    private static string Render(string template, SmsRezervasyonBilgisi r) => template
        .Replace("{Musteri}", r.MusteriAdi ?? "")
        .Replace("{Villa}", r.VillaAdi ?? "")
        .Replace("{Giris}", r.Giris.ToString("dd.MM.yyyy"))
        .Replace("{Cikis}", r.Cikis.ToString("dd.MM.yyyy"))
        .Replace("{RezervasyonNo}", r.RezervasyonId.ToString());

    public static string? NormalizePhone(string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return null;
        string digits = Regex.Replace(number, @"[^\d]", "");
        if (digits.Length == 10 && digits.StartsWith('5')) return "90" + digits;
        if (digits.Length == 11 && digits.StartsWith("05")) return "9" + digits;
        if (digits.Length == 12 && digits.StartsWith("905")) return digits;
        return null; // Domestic mobile numbers only for initial release
    }
}
