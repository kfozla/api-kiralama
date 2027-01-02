using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class publicapi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RezervasyonTalepleri",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    IstekId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Durum = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RezervasyonId = table.Column<int>(type: "int", nullable: true),
                    OlusturmaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    IslemUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EmlakId = table.Column<int>(type: "int", nullable: false),
                    Villa = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Giris = table.Column<DateOnly>(type: "date", nullable: false),
                    Cikis = table.Column<DateOnly>(type: "date", nullable: false),
                    Kisi = table.Column<int>(type: "int", nullable: false),
                    Konaklama = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Temizlik = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Depozito = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Ad = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Soyad = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Telefon = table.Column<string>(type: "varchar(18)", maxLength: 18, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Email = table.Column<string>(type: "varchar(254)", maxLength: 254, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Not = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AydinlatmaOkunduUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Kod = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RezervasyonTalepleri", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RezervasyonTalepleri_Emlaklar_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "Emlaklar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RezervasyonTalepleri_Rezervasyonlar_RezervasyonId",
                        column: x => x.RezervasyonId,
                        principalTable: "Rezervasyonlar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_RezervasyonTalepleri_Durum_Id",
                table: "RezervasyonTalepleri",
                columns: new[] { "Durum", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RezervasyonTalepleri_EmlakId",
                table: "RezervasyonTalepleri",
                column: "EmlakId");

            migrationBuilder.CreateIndex(
                name: "IX_RezervasyonTalepleri_IstekId",
                table: "RezervasyonTalepleri",
                column: "IstekId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RezervasyonTalepleri_Kod",
                table: "RezervasyonTalepleri",
                column: "Kod",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RezervasyonTalepleri_RezervasyonId",
                table: "RezervasyonTalepleri",
                column: "RezervasyonId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RezervasyonTalepleri");
        }
    }
}
