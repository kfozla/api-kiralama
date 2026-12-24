using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.AiSatis;

public interface ISatisGonderici
{
    Task<string> Gonder(Kanal kanal, Hedef hedef, string metin, CancellationToken ct);
}

public sealed class MetaGonderici(WhatsAppMessagingService wa, InstagramMessagingService ig) : ISatisGonderici
{
    public Task<string> Gonder(Kanal kanal, Hedef hedef, string metin, CancellationToken ct) =>
        kanal.Wa
            ? wa.SendTextAsync(hedef.Hesap, hedef.Musteri, metin, ct)
            : ig.SendTextAsync(hedef.Hesap, hedef.Musteri, metin, useHumanAgent: false, ct: ct);
}

public sealed class KanalMesajServisi(AppDbContext db, MesajIzleyici izleyici, ISatisGonderici meta)
{
    public async Task<long> Hazirla(Kanal kanal, string metin, CancellationToken ct)
    {
        izleyici.BotYaziyor = true;
        try
        {
            var now = DateTime.UtcNow;
            if (kanal.Wa)
            {
                var m = new WhatsAppMessage
                {
                    WhatsAppConversationId = kanal.Id, Text = metin,
                    SentAtUtc = now, Direction = "Outbound", DeliveryStatus = "pending"
                };
                db.Add(m);
                await db.WhatsAppConversations.Where(c => c.Id == kanal.Id && c.LastMessageAtUtc < now)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastMessageAtUtc, now), ct);
                await db.SaveChangesAsync(ct);
                return m.Id;
            }
            var ig = new InstagramMessage
            {
                InstagramConversationId = kanal.Id, Text = metin,
                SentAtUtc = now, Direction = "Outbound", DeliveryStatus = "pending"
            };
            db.Add(ig);
            await db.InstagramConversations.Where(c => c.Id == kanal.Id && c.LastMessageAtUtc < now)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastMessageAtUtc, now), ct);
            await db.SaveChangesAsync(ct);
            return ig.Id;
        }
        finally { izleyici.BotYaziyor = false; }
    }

    // Meta çağrısından sonra belirsiz sonuçta tekrar gönderim yok.
    public async Task Teslim(Kanal kanal, Hedef hedef, AiGorev islem, string metin, bool izin, CancellationToken ct)
    {
        string? metaId = null;
        try
        {
            if (izin) metaId = await meta.Gonder(kanal, hedef, metin, ct);
        }
        catch (Exception ex)
        {
            islem.Hata = ex.GetType().Name;
        }

        var status = !izin ? "cancelled" : metaId == null ? "unknown" : "accepted";
        if (kanal.Wa)
            await db.WhatsAppMessages.Where(m => m.Id == islem.CevapId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaMessageId, metaId)
                    .SetProperty(m => m.DeliveryStatus, status));
        else
            await db.InstagramMessages.Where(m => m.Id == islem.CevapId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaMessageId, metaId)
                    .SetProperty(m => m.DeliveryStatus, m => m.DeliveryStatus == "sent" ? "sent" : status));

        islem.Durum = !izin ? "Durduruldu" : metaId == null ? "Belirsiz" : "Gonderildi";
        await db.SaveChangesAsync(CancellationToken.None);
    }
}
