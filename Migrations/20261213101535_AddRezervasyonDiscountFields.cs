using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddRezervasyonDiscountFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AcenteIndirimDegeri",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "AcenteIndirimTipi",
                table: "Rezervasyonlar",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "AcenteIndirimTutari",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "BazKomisyonTutari",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "BrutKonaklamaTutari",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "EvSahibiIndirimDegeri",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "EvSahibiIndirimTipi",
                table: "Rezervasyonlar",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "EvSahibiIndirimTutari",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "IndirimTutari",
                table: "Rezervasyonlar",
                type: "decimal(65,30)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "TemizlikUcretiAlinsin",
                table: "Rezervasyonlar",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcenteIndirimDegeri",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "AcenteIndirimTipi",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "AcenteIndirimTutari",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "BazKomisyonTutari",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "BrutKonaklamaTutari",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "EvSahibiIndirimDegeri",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "EvSahibiIndirimTipi",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "EvSahibiIndirimTutari",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "IndirimTutari",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "TemizlikUcretiAlinsin",
                table: "Rezervasyonlar");
        }
    }
}
