using api_kiralama.Data;
using api_kiralama.Dtos;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace api_kiralama.Services;

internal static class TopluIslemOrtak
{

    internal static int[] Idler(TopluSecim r)
    {
        if (r.EmlakIds == null || r.EmlakIds.Count == 0 || r.EmlakIds.Count > 500 || r.EmlakIds.Any(x => x <= 0))
            throw new ArgumentException("1–500 villa seçin.");
        return r.EmlakIds.Distinct().OrderBy(x => x).ToArray();
    }

    internal static async Task<List<TopluVilla>> Villalar(AppDbContext db, int[] ids, CancellationToken ct)
    {
        var rows = await db.Emlaklar
            .AsNoTracking()
            .Where(e => ids.Contains(e.Id) && !e.IsDeleted)
            .OrderBy(e => e.Id)
            .Select(e => new TopluVilla(e.Id, e.EmlakAdı))
            .ToListAsync(ct);
        if (rows.Count != ids.Length)
            throw new ArgumentException("Bazı villalar bulunamadı veya silinmiş.");
        return rows;
    }

    internal static void Tarih(DateOnly a, DateOnly b)
    {
        if (a == default || a >= b || b.DayNumber - a.DayNumber > 1096)
            throw new ArgumentException("Geçerli, en fazla 1096 gecelik tarih aralığı seçin.");
    }

    internal static string Token(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static void Kontrol(string? token, object value)
    {
        if (token != Token(value))
            throw new InvalidOperationException("Önizleme değişti veya eksik. Yeniden önizleyin.");
    }

    internal static async Task Kilitle(EmlakTakvimLock l, int[] ids, CancellationToken ct)
    {
        foreach (var id in ids)
            await l.LockAsync(id, ct);
    }
}
