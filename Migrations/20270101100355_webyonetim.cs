using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class webyonetim : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SeoAdresleri_EmlakSeo_EmlakId",
                table: "SeoAdresleri");

            migrationBuilder.AlterColumn<int>(
                name: "EmlakId",
                table: "SeoAdresleri",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<bool>(
                name: "Elle",
                table: "SeoAdresleri",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "WebId",
                table: "SeoAdresleri",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WebKayitlari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Tur = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Tekil = table.Column<string>(type: "varchar(190)", maxLength: 190, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BolgeId = table.Column<int>(type: "int", nullable: true),
                    Surum = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GuncellemeUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Veri = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebKayitlari", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebKayitlari_Bolgeler_BolgeId",
                        column: x => x.BolgeId,
                        principalTable: "Bolgeler",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WebUyelik",
                columns: table => new
                {
                    WebId = table.Column<int>(type: "int", nullable: false),
                    EmlakId = table.Column<int>(type: "int", nullable: false),
                    Durum = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Sira = table.Column<int>(type: "int", nullable: false),
                    Vitrin = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebUyelik", x => new { x.WebId, x.EmlakId });
                    table.ForeignKey(
                        name: "FK_WebUyelik_Emlaklar_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "Emlaklar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WebUyelik_WebKayitlari_WebId",
                        column: x => x.WebId,
                        principalTable: "WebKayitlari",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_SeoAdresleri_WebId",
                table: "SeoAdresleri",
                column: "WebId");

            migrationBuilder.CreateIndex(
                name: "IX_WebKayitlari_BolgeId",
                table: "WebKayitlari",
                column: "BolgeId");

            migrationBuilder.CreateIndex(
                name: "IX_WebKayitlari_Tekil",
                table: "WebKayitlari",
                column: "Tekil",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebKayitlari_Tur",
                table: "WebKayitlari",
                column: "Tur");

            migrationBuilder.CreateIndex(
                name: "IX_WebUyelik_EmlakId",
                table: "WebUyelik",
                column: "EmlakId");

            migrationBuilder.AddForeignKey(
                name: "FK_SeoAdresleri_VillaSeo",
                table: "SeoAdresleri",
                column: "EmlakId",
                principalTable: "EmlakSeo",
                principalColumn: "EmlakId",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_SeoAdresleri_WebKayitlari_WebId",
                table: "SeoAdresleri",
                column: "WebId",
                principalTable: "WebKayitlari",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SeoAdresleri_VillaSeo",
                table: "SeoAdresleri");

            migrationBuilder.DropForeignKey(
                name: "FK_SeoAdresleri_WebKayitlari_WebId",
                table: "SeoAdresleri");

            migrationBuilder.DropTable(
                name: "WebUyelik");

            migrationBuilder.DropTable(
                name: "WebKayitlari");

            migrationBuilder.DropIndex(
                name: "IX_SeoAdresleri_WebId",
                table: "SeoAdresleri");

            migrationBuilder.DropColumn(
                name: "Elle",
                table: "SeoAdresleri");

            migrationBuilder.DropColumn(
                name: "WebId",
                table: "SeoAdresleri");

            migrationBuilder.AlterColumn<int>(
                name: "EmlakId",
                table: "SeoAdresleri",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SeoAdresleri_EmlakSeo_EmlakId",
                table: "SeoAdresleri",
                column: "EmlakId",
                principalTable: "EmlakSeo",
                principalColumn: "EmlakId",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
