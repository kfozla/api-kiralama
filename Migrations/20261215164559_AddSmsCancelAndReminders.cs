using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsCancelAndReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CikisHatirlatmaAktif",
                table: "SmsAyarlari",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "CikisHatirlatmaGunOnce",
                table: "SmsAyarlari",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "CikisHatirlatmaSaat",
                table: "SmsAyarlari",
                type: "time(6)",
                nullable: false,
                defaultValue: new TimeSpan(0, 0, 0, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "CikisMesajSablonu",
                table: "SmsAyarlari",
                type: "varchar(1800)",
                maxLength: 1800,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "GirisHatirlatmaAktif",
                table: "SmsAyarlari",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "GirisHatirlatmaGunOnce",
                table: "SmsAyarlari",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "GirisHatirlatmaSaat",
                table: "SmsAyarlari",
                type: "time(6)",
                nullable: false,
                defaultValue: new TimeSpan(0, 0, 0, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "GirisMesajSablonu",
                table: "SmsAyarlari",
                type: "varchar(1800)",
                maxLength: 1800,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "IptalMesajSablonu",
                table: "SmsAyarlari",
                type: "varchar(1800)",
                maxLength: 1800,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IptalOtomatikGonder",
                table: "SmsAyarlari",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CikisHatirlatmaAktif",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "CikisHatirlatmaGunOnce",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "CikisHatirlatmaSaat",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "CikisMesajSablonu",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "GirisHatirlatmaAktif",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "GirisHatirlatmaGunOnce",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "GirisHatirlatmaSaat",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "GirisMesajSablonu",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "IptalMesajSablonu",
                table: "SmsAyarlari");

            migrationBuilder.DropColumn(
                name: "IptalOtomatikGonder",
                table: "SmsAyarlari");
        }
    }
}
