using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class aimaliyet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiButce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Surum = table.Column<int>(type: "int", nullable: false),
                    Sira = table.Column<long>(type: "bigint", nullable: false),
                    LimitSent = table.Column<long>(type: "bigint", nullable: false),
                    Durdur = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Tarifeler = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Degistiren = table.Column<long>(type: "bigint", nullable: true),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiButce", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "AiKullanimlar",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    BaslamaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Ay = table.Column<int>(type: "int", nullable: false),
                    Gun = table.Column<int>(type: "int", nullable: false),
                    Kaynak = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Model = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Durum = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HttpKod = table.Column<int>(type: "int", nullable: true),
                    Giris = table.Column<int>(type: "int", nullable: false),
                    Onbellek = table.Column<int>(type: "int", nullable: false),
                    Cikis = table.Column<int>(type: "int", nullable: false),
                    Tutar = table.Column<long>(type: "bigint", nullable: false),
                    Ayrilan = table.Column<long>(type: "bigint", nullable: false),
                    GirisFiyati = table.Column<long>(type: "bigint", nullable: true),
                    OnbellekFiyati = table.Column<long>(type: "bigint", nullable: true),
                    CikisFiyati = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiKullanimlar", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "AiButce",
                columns: new[] { "Id", "DegisimUtc", "Degistiren", "Durdur", "LimitSent", "Sira", "Surum", "Tarifeler" },
                values: new object[] { 1, null, null, false, 0L, 0L, 0, "[]" });

            migrationBuilder.CreateIndex(
                name: "IX_AiKullanimlar_Ay_Durum",
                table: "AiKullanimlar",
                columns: new[] { "Ay", "Durum" });

            migrationBuilder.CreateIndex(
                name: "IX_AiKullanimlar_Ay_Gun",
                table: "AiKullanimlar",
                columns: new[] { "Ay", "Gun" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiButce");

            migrationBuilder.DropTable(
                name: "AiKullanimlar");
        }
    }
}
