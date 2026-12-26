using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class aienvvarmigration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "YapayZekaAyarlari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Surum = table.Column<int>(type: "int", nullable: false),
                    Degistiren = table.Column<long>(type: "bigint", nullable: false),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SatisBaslangicUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Aktif = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Ayarlar = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OpenAiSifre = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DriveSifre = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YapayZekaAyarlari", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "YapayZekaAyarlari");
        }
    }
}
