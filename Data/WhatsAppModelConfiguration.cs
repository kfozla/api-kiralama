using Microsoft.EntityFrameworkCore;
using api_kiralama.Models;

namespace WhatsAppStarter.Data;

public static class WhatsAppModelConfiguration
{
    public static void ConfigureWhatsApp(this ModelBuilder builder)
    {
        builder.Entity<WhatsAppAccount>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.PhoneNumberId).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.PhoneNumberId).IsUnique();
            e.Property(x => x.WabaId).HasMaxLength(64);
            e.Property(x => x.DisplayPhoneNumber).HasMaxLength(40);
        });

        builder.Entity<WhatsAppConversation>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.CustomerWaId).HasMaxLength(64).IsRequired();
            e.Property(x => x.CustomerName).HasMaxLength(200);
            e.HasIndex(x => new { x.WhatsAppAccountId, x.CustomerWaId }).IsUnique();
            e.HasOne(x => x.WhatsAppAccount).WithMany().HasForeignKey(x => x.WhatsAppAccountId);
        });

        builder.Entity<WhatsAppMessage>(e =>
        {
            e.HasKey(x => x.Id);

            e.Property(x => x.MetaMessageId)
                .HasMaxLength(256)
                .IsRequired(false); // DEĞİŞTİ

            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Direction).HasMaxLength(16);
            e.Property(x => x.DeliveryStatus).HasMaxLength(32);
            e.Property(x => x.MediaId).HasMaxLength(256);

            e.HasIndex(x => x.MetaMessageId).IsUnique();

            e.HasOne(x => x.Conversation)
                .WithMany(x => x.Messages)
                .HasForeignKey(x => x.WhatsAppConversationId);
            e.HasIndex(x => new
                {
                    x.WhatsAppConversationId,
                    x.SentAtUtc,
                    x.Id
                })
                .IsDescending(false, true, true)
                .HasDatabaseName("IX_WAMessages_Conversation_SentAt_Id");

            e.HasIndex(x => new
                {
                    x.WhatsAppConversationId,
                    x.Direction,
                    x.SentAtUtc
                })
                .IsDescending(false, false, true)
                .HasDatabaseName("IX_WAMessages_Conversation_Direction_SentAt");
        });
        builder.Entity<WhatsAppConversation>(e =>
        {
            e.HasIndex(x => new
                {
                    x.LastMessageAtUtc,
                    x.Id
                })
                .IsDescending(true, true)
                .HasDatabaseName("IX_WAConversations_LastMessage_Id");
        });
        builder.Entity<WhatsAppOAuthState>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.HasIndex(x => x.StateHash)
                .IsUnique();

            entity.Property(x => x.StateHash)
                .HasMaxLength(64)
                .IsRequired();
        });
    }
}
