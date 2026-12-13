using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddRezervasyonGenelIndirim : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "GenelIndirimDegeri",
                table: "Rezervasyonlar",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "GenelIndirimTipi",
                table: "Rezervasyonlar",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "GenelIndirimTutari",
                table: "Rezervasyonlar",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GenelIndirimDegeri",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "GenelIndirimTipi",
                table: "Rezervasyonlar");

            migrationBuilder.DropColumn(
                name: "GenelIndirimTutari",
                table: "Rezervasyonlar");
        }
    }
}
