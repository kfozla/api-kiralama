using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace api_kiralama.Migrations
{
    /// <inheritdoc />
    public partial class emlaktanim : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmlakTanim",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Tur = table.Column<string>(type: "varchar(12)", maxLength: 12, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Ad = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Ikon = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aktif = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Sira = table.Column<int>(type: "int", nullable: false),
                    Adet = table.Column<int>(type: "int", nullable: false),
                    Goster = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Durum = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aciklama = table.Column<string>(type: "varchar(400)", maxLength: 400, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmlakTanim", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "OzellikGrubu",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Ad = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OzellikGrubu", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "CevreYeri",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Ad = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TanimId = table.Column<int>(type: "int", nullable: false),
                    BolgeId = table.Column<int>(type: "int", nullable: false),
                    Latitude = table.Column<double>(type: "double", nullable: false),
                    Longitude = table.Column<double>(type: "double", nullable: false),
                    Aktif = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CevreYeri", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CevreYeri_Bolgeler_BolgeId",
                        column: x => x.BolgeId,
                        principalTable: "Bolgeler",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CevreYeri_EmlakTanim_TanimId",
                        column: x => x.TanimId,
                        principalTable: "EmlakTanim",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "VillaTercih",
                columns: table => new
                {
                    EmlakId = table.Column<int>(type: "int", nullable: false),
                    TanimId = table.Column<int>(type: "int", nullable: false),
                    Durum = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Aciklama = table.Column<string>(type: "varchar(400)", maxLength: 400, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VillaTercih", x => new { x.EmlakId, x.TanimId });
                    table.ForeignKey(
                        name: "FK_VillaTercih_EmlakTanim_TanimId",
                        column: x => x.TanimId,
                        principalTable: "EmlakTanim",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VillaTercih_Emlaklar_EmlakId",
                        column: x => x.EmlakId,
                        principalTable: "Emlaklar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "EmlakTanim",
                columns: new[] { "Id", "Aciklama", "Ad", "Adet", "Aktif", "Durum", "Goster", "Ikon", "Sira", "Tur" },
                values: new object[,]
                {
                    { 1, "", "Plaj", 3, true, "", false, "Waves", 10, "mesafe" },
                    { 2, "", "Market", 1, true, "", false, "ShoppingCart", 20, "mesafe" },
                    { 3, "", "Restoran", 1, true, "", false, "Utensils", 30, "mesafe" },
                    { 4, "", "Havalimanı", 2, true, "", false, "Plane", 40, "mesafe" },
                    { 5, "", "Hastane", 1, true, "", false, "Hospital", 50, "mesafe" },
                    { 6, "", "Eczane", 1, true, "", false, "Pill", 60, "mesafe" },
                    { 7, "", "Şehir merkezi", 1, true, "", false, "Building2", 70, "mesafe" },
                    { 8, "", "Otogar", 1, true, "", false, "Bus", 80, "mesafe" },
                    { 11, "", "Sigara", 1, true, "yasak", true, "CigaretteOff", 110, "kural" },
                    { 12, "", "Evcil hayvan", 1, true, "yasak", true, "PawPrint", 120, "kural" },
                    { 13, "", "Parti ve etkinlik", 1, true, "yasak", true, "PartyPopper", 130, "kural" },
                    { 14, "", "Bebek", 1, true, "izinli", true, "Baby", 140, "kural" },
                    { 15, "", "Çocuk", 1, true, "izinli", true, "Users", 150, "kural" },
                    { 16, "", "Ekstra misafir", 1, true, "kosullu", true, "UserPlus", 160, "kural" },
                    { 17, "", "Yüksek sesli müzik", 1, true, "yasak", false, "Music", 170, "kural" },
                    { 21, "", "Elektrik", 1, true, "dahil", true, "Zap", 210, "hizmet" },
                    { 22, "", "Su", 1, true, "dahil", true, "Droplets", 220, "hizmet" },
                    { 23, "", "İnternet", 1, true, "dahil", true, "Wifi", 230, "hizmet" },
                    { 24, "", "Havuz bakımı", 1, true, "dahil", true, "Waves", 240, "hizmet" },
                    { 25, "", "Bahçe bakımı", 1, true, "dahil", true, "Trees", 250, "hizmet" },
                    { 26, "", "Nevresim", 1, true, "dahil", true, "BedDouble", 260, "hizmet" },
                    { 27, "", "Havlu", 1, true, "dahil", true, "Shirt", 270, "hizmet" },
                    { 28, "", "Havuz ısıtma", 1, true, "ek", false, "Flame", 280, "hizmet" },
                    { 29, "", "Havalimanı transferi", 1, true, "ek", false, "Car", 290, "hizmet" },
                    { 30, "", "Kahvaltı", 1, true, "haric", false, "Coffee", 300, "hizmet" }
                });

            migrationBuilder.InsertData(
                table: "OzellikGrubu",
                columns: new[] { "Id", "Ad" },
                values: new object[,]
                {
                    { 0, "Genel" },
                    { 1, "Mutfak" },
                    { 2, "Salon" },
                    { 3, "Havuz ve Bahçe" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmlakOzellikleri_Kategori",
                table: "EmlakOzellikleri",
                column: "Kategori");

            migrationBuilder.CreateIndex(
                name: "IX_CevreYeri_BolgeId",
                table: "CevreYeri",
                column: "BolgeId");

            migrationBuilder.CreateIndex(
                name: "IX_CevreYeri_TanimId_BolgeId_Ad",
                table: "CevreYeri",
                columns: new[] { "TanimId", "BolgeId", "Ad" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmlakTanim_Tur_Ad",
                table: "EmlakTanim",
                columns: new[] { "Tur", "Ad" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OzellikGrubu_Ad",
                table: "OzellikGrubu",
                column: "Ad",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VillaTercih_TanimId",
                table: "VillaTercih",
                column: "TanimId");

            migrationBuilder.AddForeignKey(
                name: "FK_EmlakOzellikleri_OzellikGrubu_Kategori",
                table: "EmlakOzellikleri",
                column: "Kategori",
                principalTable: "OzellikGrubu",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_EmlakOzellikleri_OzellikGrubu_Kategori",
                table: "EmlakOzellikleri");

            migrationBuilder.DropTable(
                name: "CevreYeri");

            migrationBuilder.DropTable(
                name: "OzellikGrubu");

            migrationBuilder.DropTable(
                name: "VillaTercih");

            migrationBuilder.DropTable(
                name: "EmlakTanim");

            migrationBuilder.DropIndex(
                name: "IX_EmlakOzellikleri_Kategori",
                table: "EmlakOzellikleri");
        }
    }
}
