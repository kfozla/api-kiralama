using System.Text.RegularExpressions;
using api_kiralama.Data;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public sealed record Satir(bool Musteri, string Metin);

internal static class SohbetGecmisi
{
    private static readonly string[] Giden = ["accepted", "sent", "delivered", "read"];

    public static async Task<List<Satir>> Oku(AppDbContext db, Kanal k, long ilk, CancellationToken ct)
    {
        var basla = DateTime.UtcNow.AddHours(-24);
        var liste = k.Wa
            ? await db.WhatsAppMessages.AsNoTracking()
                .Where(m => m.WhatsAppConversationId == k.Id && m.Id < ilk && m.SentAtUtc > basla &&
                    m.Type == "text" && m.Text != null && (m.Direction == "Inbound" ||
                    (m.Direction == "Outbound" && Giden.Contains(m.DeliveryStatus!))))
                .OrderByDescending(m => m.Id).Take(20)
                .Select(m => new Satir(m.Direction == "Inbound", m.Text!)).ToListAsync(ct)
            : await db.InstagramMessages.AsNoTracking()
                .Where(m => m.InstagramConversationId == k.Id && m.Id < ilk && m.SentAtUtc > basla &&
                    m.Type == "text" && m.Text != null && (m.Direction == "Inbound" ||
                    (m.Direction == "Outbound" && Giden.Contains(m.DeliveryStatus))))
                .OrderByDescending(m => m.Id).Take(20)
                .Select(m => new Satir(m.Direction == "Inbound", m.Text!)).ToListAsync(ct);
        liste.Reverse();
        return liste;
    }

    public static string Gizle(string s)
    {
        if (Regex.IsMatch(s, @"(?i)telefon son 4|bu numara\b|\S+@\S+|(?<!\d)\+?\d(?:[ ()\-]*\d){9,14}(?!\d)"))
            return "[iletişim bilgisi gizlendi]";
        return Regex.Replace(s, @"(?i)https?://\S+", "[bağlantı]");
    }

    public static IEnumerable<Satir> Modele(IEnumerable<Satir> gecmis)
    {
        bool iletisim = false;
        foreach (var s in gecmis.TakeLast(20))
        {
            var metin = Gizle(s.Metin);
            if (!s.Musteri)
                iletisim = s.Metin.Contains("ad soyad", StringComparison.OrdinalIgnoreCase);
            else if (iletisim)
                metin = "[iletişim bilgisi gizlendi]";
            yield return new(s.Musteri, metin[..Math.Min(480, metin.Length)]);
        }
    }
}
