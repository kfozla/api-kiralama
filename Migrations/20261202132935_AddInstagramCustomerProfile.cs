using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddInstagramCustomerProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomerProfilePictureUrl",
                table: "InstagramConversations",
                type: "varchar(2048)",
                maxLength: 2048,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "CustomerUsername",
                table: "InstagramConversations",
                type: "varchar(150)",
                maxLength: 150,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ProfileLastSyncedAtUtc",
                table: "InstagramConversations",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CustomerProfilePictureUrl",
                table: "InstagramConversations");

            migrationBuilder.DropColumn(
                name: "CustomerUsername",
                table: "InstagramConversations");

            migrationBuilder.DropColumn(
                name: "ProfileLastSyncedAtUtc",
                table: "InstagramConversations");
        }
    }
}
