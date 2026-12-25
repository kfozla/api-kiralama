using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class fatura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NesFaturalar",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Ortam = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SaticiNo = table.Column<string>(type: "varchar(11)", maxLength: 11, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RezervasyonId = table.Column<int>(type: "int", nullable: true),
                    AktifRezervasyonId = table.Column<int>(type: "int", nullable: true),
                    ETTN = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    IstekId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Numara = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Belge = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Asama = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AliciAdi = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Tarih = table.Column<DateOnly>(type: "date", nullable: false),
                    Matrah = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Kdv = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Toplam = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    KdvOrani = table.Column<int>(type: "int", nullable: false),
                    Veri = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Ubl = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NesDurumu = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RaporDurumu = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Yanit = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HataKodu = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OlusturmaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SorguUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    IptalTalebi = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Surum = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NesFaturalar", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NesFaturalar_Rezervasyonlar_RezervasyonId",
                        column: x => x.RezervasyonId,
                        principalTable: "Rezervasyonlar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "NesFaturaIslemleri",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    FaturaId = table.Column<long>(type: "bigint", nullable: false),
                    Islem = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Asama = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Kullanici = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TarihUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NesFaturaIslemleri", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NesFaturaIslemleri_NesFaturalar_FaturaId",
                        column: x => x.FaturaId,
                        principalTable: "NesFaturalar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturaIslemleri_FaturaId",
                table: "NesFaturaIslemleri",
                column: "FaturaId");

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_ETTN",
                table: "NesFaturalar",
                column: "ETTN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_Ortam_AktifRezervasyonId",
                table: "NesFaturalar",
                columns: new[] { "Ortam", "AktifRezervasyonId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_Ortam_IstekId",
                table: "NesFaturalar",
                columns: new[] { "Ortam", "IstekId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_Ortam_SorguUtc",
                table: "NesFaturalar",
                columns: new[] { "Ortam", "SorguUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_Ortam_Tarih",
                table: "NesFaturalar",
                columns: new[] { "Ortam", "Tarih" });

            migrationBuilder.CreateIndex(
                name: "IX_NesFaturalar_RezervasyonId",
                table: "NesFaturalar",
                column: "RezervasyonId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NesFaturaIslemleri");

            migrationBuilder.DropTable(
                name: "NesFaturalar");
        }
    }
}
