
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Data;

public static class InstagramModelConfiguration
{
    public static void ConfigureInstagram(this ModelBuilder builder)
    {
        builder.Entity<InstagramAccount>(e =>
        {
            e.HasKey(x => x.Id);

            e.Property(x => x.InstagramUserId)
                .HasMaxLength(64)
                .IsRequired();

            e.Property(x => x.Username)
                .HasMaxLength(100);

            e.HasIndex(x => x.InstagramUserId)
                .IsUnique();
        });

        builder.Entity<InstagramConversation>(e =>
        {
            e.HasKey(x => x.Id);

            e.Property(x => x.CustomerInstagramId)
                .HasMaxLength(64)
                .IsRequired();

            e.Property(x => x.CustomerName)
                .HasMaxLength(200);
            
            e.Property(x => x.CustomerUsername)
                .HasMaxLength(150);

            e.Property(x => x.CustomerProfilePictureUrl)
                .HasMaxLength(2048);

            e.Property(x => x.ProfileLastSyncedAtUtc)
                .IsRequired(false);

            e.HasOne(x => x.InstagramAccount)
                .WithMany(x => x.Conversations)
                .HasForeignKey(x => x.InstagramAccountId);

            e.HasIndex(x => new
            {
                x.InstagramAccountId,
                x.CustomerInstagramId
            }).IsUnique();

            e.HasIndex(x => new
            {
                x.LastMessageAtUtc,
                x.Id
            })
            .IsDescending(true, true)
            .HasDatabaseName("IX_IGConversations_LastMessage_Id");
        });

        
        builder.Entity<InstagramMessage>(e =>
        {
            e.HasKey(x => x.Id);

            e.Property(x => x.MetaMessageId)
                .HasMaxLength(256)
                .IsRequired(false);

            // Instagram echo webhook mesaj ID'si
            e.Property(x => x.EchoMetaMessageId)
                .HasMaxLength(256)
                .IsRequired(false);

            e.Property(x => x.Direction)
                .HasMaxLength(16);

            e.Property(x => x.Type)
                .HasMaxLength(32);

            e.Property(x => x.DeliveryStatus)
                .HasMaxLength(32);

            e.HasIndex(x => x.MetaMessageId)
                .IsUnique();

            // Echo mesajlarının tekrar kaydedilmesini engeller
            e.HasIndex(x => x.EchoMetaMessageId)
                .IsUnique();

            e.HasOne(x => x.Conversation)
                .WithMany(x => x.Messages)
                .HasForeignKey(x => x.InstagramConversationId);

            e.HasIndex(x => new
                {
                    x.InstagramConversationId,
                    x.SentAtUtc,
                    x.Id
                })
                .IsDescending(false, true, true)
                .HasDatabaseName("IX_IGMessages_Conversation_SentAt_Id");
        });
        builder.Entity<InstagramOAuthState>(entity =>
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
