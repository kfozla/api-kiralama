using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class seo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmlakSeo",
                columns: table => new
                {
                    EmlakId = table.Column<int>(type: "int", nullable: false),
                    Slug = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Baslik = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aciklama = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    H1 = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Odak = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Kelimeler = table.Column<string>(type: "varchar(1200)", maxLength: 1200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Ozet = table.Column<string>(type: "varchar(700)", maxLength: 700, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Icerik = table.Column<string>(type: "longtext", maxLength: 100000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OgBaslik = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OgAciklama = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OgFotografId = table.Column<int>(type: "int", nullable: true),
                    TwitterCard = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Indeks = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Takip = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Sitemap = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    GorselIndeks = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    BuyukOnizleme = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Canonical = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Surum = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmlakSeo", x => x.EmlakId);
                    table.ForeignKey(
                        name: "FK_EmlakSeo_EmlakFotograflari_OgFotografId",
                        column: x => x.OgFotografId,
                        principalTable: "EmlakFotograflari",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_EmlakSeo_Emlaklar_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "Emlaklar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SeoAdresleri",
                columns: table => new
                {
                    Slug = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EmlakId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoAdresleri", x => x.Slug);
                    table.ForeignKey(
                        name: "FK_SeoAdresleri_EmlakSeo_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "EmlakSeo",
                        principalColumn: "EmlakId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_EmlakSeo_OgFotografId",
                table: "EmlakSeo",
                column: "OgFotografId");

            migrationBuilder.CreateIndex(
                name: "IX_EmlakSeo_Slug",
                table: "EmlakSeo",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeoAdresleri_EmlakId",
                table: "SeoAdresleri",
                column: "EmlakId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SeoAdresleri");

            migrationBuilder.DropTable(
                name: "EmlakSeo");
        }
    }
}
