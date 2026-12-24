using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddAiSatisV1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiGorevler",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    WhatsAppMessageId = table.Column<long>(type: "bigint", nullable: true),
                    InstagramMessageId = table.Column<long>(type: "bigint", nullable: true),
                    OlusturmaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Durum = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CevapId = table.Column<long>(type: "bigint", nullable: true),
                    TeklifId = table.Column<int>(type: "int", nullable: true),
                    RezervasyonId = table.Column<int>(type: "int", nullable: true),
                    Hata = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Token = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiGorevler", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiGorevler_InstagramMessages_InstagramMessageId",
                        column: x => x.InstagramMessageId,
                        principalTable: "InstagramMessages",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AiGorevler_WhatsAppMessages_WhatsAppMessageId",
                        column: x => x.WhatsAppMessageId,
                        principalTable: "WhatsAppMessages",
                        principalColumn: "Id");
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "AiSatisAyarlari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Ayarlar = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSatisAyarlari", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "AiSohbetler",
                columns: table => new
                {
                    Anahtar = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Bellek = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Manuel = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Sebep = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Oneri = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GuncellemeUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DevirUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Surum = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSohbetler", x => x.Anahtar);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_AiGorevler_Durum_OlusturmaUtc",
                table: "AiGorevler",
                columns: new[] { "Durum", "OlusturmaUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiGorevler_InstagramMessageId",
                table: "AiGorevler",
                column: "InstagramMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiGorevler_WhatsAppMessageId",
                table: "AiGorevler",
                column: "WhatsAppMessageId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiGorevler");

            migrationBuilder.DropTable(
                name: "AiSatisAyarlari");

            migrationBuilder.DropTable(
                name: "AiSohbetler");
        }
    }
}
