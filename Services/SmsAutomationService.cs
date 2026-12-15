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
    public SmsAutomationService(AppDbContext db) => _db = db;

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
        _db.Set<SmsGonderim>().Add(new SmsGonderim
        {
            RezervasyonId = reservation.RezervasyonId, OlayAnahtari = key,
            Telefon = normalized, Mesaj = body
        });
        // The caller's existing transaction, if any, must commit this together with approval.
        await _db.SaveChangesAsync(ct);
        return true;
    }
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
