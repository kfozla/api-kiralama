using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class fatura2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NesAyarlari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Surum = table.Column<int>(type: "int", nullable: false),
                    Ortam = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aktif = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DurumTakibi = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Degistiren = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NesAyarlari", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "NesOrtamAyarlari",
                columns: table => new
                {
                    Ortam = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NesPanelKaydiId = table.Column<int>(type: "int", nullable: false),
                    Sifreli = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Bilgi = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SonKontrolUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NesOrtamAyarlari", x => x.Ortam);
                    table.ForeignKey(
                        name: "FK_NesOrtamAyarlari_NesAyarlari_NesPanelKaydiId",
                        column: x => x.NesPanelKaydiId,
                        principalTable: "NesAyarlari",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_NesOrtamAyarlari_NesPanelKaydiId",
                table: "NesOrtamAyarlari",
                column: "NesPanelKaydiId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NesOrtamAyarlari");

            migrationBuilder.DropTable(
                name: "NesAyarlari");
        }
    }
}
