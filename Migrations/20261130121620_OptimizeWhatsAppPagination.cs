
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    public partial class OptimizeWhatsAppPagination : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Önce FK'yi destekleyen yeni indeksleri oluştur.
            migrationBuilder.CreateIndex(
                name: "IX_WAMessages_Conversation_Direction_SentAt",
                table: "WhatsAppMessages",
                columns: new[]
                {
                    "WhatsAppConversationId",
                    "Direction",
                    "SentAtUtc"
                },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_WAMessages_Conversation_SentAt_Id",
                table: "WhatsAppMessages",
                columns: new[]
                {
                    "WhatsAppConversationId",
                    "SentAtUtc",
                    "Id"
                },
                descending: new[] { false, true, true });

            // 2. Artık FK yeni indeksler tarafından destekleniyor.
            migrationBuilder.DropIndex(
                name: "IX_WhatsAppMessages_WhatsAppConversationId",
                table: "WhatsAppMessages");

            // 3. Konuşma listesi için indeks.
            migrationBuilder.CreateIndex(
                name: "IX_WAConversations_LastMessage_Id",
                table: "WhatsAppConversations",
                columns: new[]
                {
                    "LastMessageAtUtc",
                    "Id"
                },
                descending: new[] { true, true });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 1. Rollback sırasında önce eski FK indeksini oluştur.
            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_WhatsAppConversationId",
                table: "WhatsAppMessages",
                column: "WhatsAppConversationId");

            // 2. Ardından yeni indeksleri kaldır.
            migrationBuilder.DropIndex(
                name: "IX_WAMessages_Conversation_Direction_SentAt",
                table: "WhatsAppMessages");

            migrationBuilder.DropIndex(
                name: "IX_WAMessages_Conversation_SentAt_Id",
                table: "WhatsAppMessages");

            migrationBuilder.DropIndex(
                name: "IX_WAConversations_LastMessage_Id",
                table: "WhatsAppConversations");
        }
    }
}
