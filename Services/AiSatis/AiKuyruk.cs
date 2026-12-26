using api_kiralama.Services.YapayZeka;
using api_kiralama.Data;
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace api_kiralama.Services.AiSatis;

// Mesaj ve kuyruk satırını aynı SaveChanges içinde oluştur. Webhook'ta HTTP/model çağrısı yok.
public sealed class MesajIzleyici(IConfiguration config) : SaveChangesInterceptor
{
    public bool BotYaziyor { get; set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (BotYaziyor ||
            eventData.Context is not AppDbContext db)
            return result;

        var tracker = db.ChangeTracker;
        var eklenenler = tracker.Entries().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToArray();
        if (!eklenenler.Any(x => x is WhatsAppMessage or InstagramMessage)) return result;
        // DbContext yapıcısında döngü oluşturmadan yalnız mesaj eklenince sorgula.
        var acik = await db.Set<AiPanelKaydi>().AsNoTracking().Where(x => x.Id == 1)
            .Select(x => (bool?)x.Aktif).SingleOrDefaultAsync(ct) ?? config.GetValue<bool>("AiSatis:Enabled");
        if (!acik) return result;
        foreach (var entry in eklenenler)
        {
            AiGorev? row = entry switch
            {
                WhatsAppMessage m => new() { WhatsAppMessage = m, Durum = Durum(m.Direction) },
                InstagramMessage m => new() { InstagramMessage = m, Durum = Durum(m.Direction) },
                _ => null
            };
            if (row != null && !eklenenler.OfType<AiGorev>().Any(g =>
                ReferenceEquals(g.WhatsAppMessage, entry) || ReferenceEquals(g.InstagramMessage, entry)))
                db.Add(row);
        }
        return result;
    }

    private static string Durum(string direction) => direction == "Inbound" ? "Yeni" : "Personel";
}

public sealed record Kanal(bool Wa, long Id)
{
    public string Key => (Wa ? "wa:" : "ig:") + Id;
    public string Sinyal => Wa ? "WhatsAppChanged" : "InstagramChanged";

    public IQueryable<AiGorev> Isler(AppDbContext db) => Wa
        ? db.Set<AiGorev>().Where(x => x.WhatsAppMessage!.WhatsAppConversationId == Id)
        : db.Set<AiGorev>().Where(x => x.InstagramMessage!.InstagramConversationId == Id);

    public Task<bool> PersonelYazdi(AppDbContext db, DateTime? devir, CancellationToken ct) =>
        Isler(db).AnyAsync(g => g.Durum == "Personel" && g.OlusturmaUtc > (devir ?? DateTime.MinValue), ct);

    public async Task<Hedef?> Alici(AppDbContext db, CancellationToken ct) => Wa
        ? await db.WhatsAppConversations.AsNoTracking()
            .Where(x => x.Id == Id && x.WhatsAppAccount.IsActive)
            .Select(x => new Hedef(x.WhatsAppAccount.PhoneNumberId, x.CustomerWaId))
            .SingleOrDefaultAsync(ct)
        : await db.InstagramConversations.AsNoTracking()
            .Where(x => x.Id == Id && x.InstagramAccount.IsActive)
            .Select(x => new Hedef(x.InstagramAccount.InstagramUserId, x.CustomerInstagramId))
            .SingleOrDefaultAsync(ct);
}

public record Hedef(string Hesap, string Musteri);
public record Gelen(long Id, DateTime Tarih, string? Metin, string Tip);

