using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddEmlakIcalIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "IcalEtkinlikId",
                table: "EmlakBlokeTarihler",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmlakIcalBaglantilar",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    EmlakId = table.Column<int>(type: "int", nullable: false),
                    Ad = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IcalUrl = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aktif = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SonDenemeUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SonBasariliSenkronizasyonUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SonHata = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BekleyenSilmeImzasi = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BekleyenSilmeSayisi = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmlakIcalBaglantilar", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmlakIcalBaglantilar_Emlaklar_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "Emlaklar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "EmlakIcalEtkinlikler",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    IcalBaglantiId = table.Column<int>(type: "int", nullable: false),
                    ExternalUid = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BaslangicTarihi = table.Column<DateOnly>(type: "date", nullable: false),
                    BitisTarihi = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmlakIcalEtkinlikler", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmlakIcalEtkinlikler_EmlakIcalBaglantilar_IcalBaglantiId",
                        column: x => x.IcalBaglantiId,
                        principalTable: "EmlakIcalBaglantilar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_EmlakBlokeTarihler_IcalEtkinlikId",
                table: "EmlakBlokeTarihler",
                column: "IcalEtkinlikId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmlakIcalBaglantilar_EmlakId",
                table: "EmlakIcalBaglantilar",
                column: "EmlakId");

            migrationBuilder.CreateIndex(
                name: "IX_EmlakIcalEtkinlikler_IcalBaglantiId_ExternalUid",
                table: "EmlakIcalEtkinlikler",
                columns: new[] { "IcalBaglantiId", "ExternalUid" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_EmlakBlokeTarihler_EmlakIcalEtkinlikler_IcalEtkinlikId",
                table: "EmlakBlokeTarihler",
                column: "IcalEtkinlikId",
                principalTable: "EmlakIcalEtkinlikler",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_EmlakBlokeTarihler_EmlakIcalEtkinlikler_IcalEtkinlikId",
                table: "EmlakBlokeTarihler");

            migrationBuilder.DropTable(
                name: "EmlakIcalEtkinlikler");

            migrationBuilder.DropTable(
                name: "EmlakIcalBaglantilar");

            migrationBuilder.DropIndex(
                name: "IX_EmlakBlokeTarihler_IcalEtkinlikId",
                table: "EmlakBlokeTarihler");

            migrationBuilder.DropColumn(
                name: "IcalEtkinlikId",
                table: "EmlakBlokeTarihler");
        }
    }
}
