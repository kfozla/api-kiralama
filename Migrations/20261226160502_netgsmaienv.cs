using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class netgsmaienv : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "NetgsmSurum",
                table: "SmsGonderimler",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Sandbox",
                table: "SmsGonderimler",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NetgsmAyarlari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Surum = table.Column<int>(type: "int", nullable: false),
                    Sandbox = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Bagli = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CanliGonderim = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    TestBaslik = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CanliBaslik = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TestKullanici = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TestSifreli = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CanliSifreli = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Degistiren = table.Column<long>(type: "bigint", nullable: false),
                    DegisimUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    TestDogrulamaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CanliDogrulamaUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NetgsmAyarlari", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NetgsmAyarlari");

            migrationBuilder.DropColumn(
                name: "NetgsmSurum",
                table: "SmsGonderimler");

            migrationBuilder.DropColumn(
                name: "Sandbox",
                table: "SmsGonderimler");
        }
    }
}
