using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddVillaOtomasyonKaynaklari : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OtomasyonDriveKlasorId",
                table: "Emlaklar",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "OtomasyonFiyatKaynakUrl",
                table: "Emlaklar",
                type: "varchar(2048)",
                maxLength: 2048,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "OtomasyonKaynakUrl",
                table: "Emlaklar",
                type: "varchar(2048)",
                maxLength: 2048,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OtomasyonDriveKlasorId",
                table: "Emlaklar");

            migrationBuilder.DropColumn(
                name: "OtomasyonFiyatKaynakUrl",
                table: "Emlaklar");

            migrationBuilder.DropColumn(
                name: "OtomasyonKaynakUrl",
                table: "Emlaklar");
        }
    }
}
