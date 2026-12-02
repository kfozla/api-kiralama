using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class AddInstagramEchoMessageId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EchoMetaMessageId",
                table: "InstagramMessages",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_InstagramMessages_EchoMetaMessageId",
                table: "InstagramMessages",
                column: "EchoMetaMessageId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InstagramMessages_EchoMetaMessageId",
                table: "InstagramMessages");

            migrationBuilder.DropColumn(
                name: "EchoMetaMessageId",
                table: "InstagramMessages");
        }
    }
}
