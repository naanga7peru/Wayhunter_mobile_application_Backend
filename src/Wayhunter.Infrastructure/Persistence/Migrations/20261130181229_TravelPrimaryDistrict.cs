using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Wayhunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TravelPrimaryDistrict : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF ISNULL(CONVERT(int, SERVERPROPERTY('IsLocalDB')), 0) <> 1
                   OR DB_NAME() COLLATE Latin1_General_100_BIN2 <> N'Wayhunter_Test_AdminBrowserCatalog_Admin7'
                   OR ISNULL(CONVERT(nvarchar(128), SERVERPROPERTY('InstanceName')), N'')
                      <> ISNULL(CONVERT(nvarchar(128), SESSION_CONTEXT(N'WayhunterDistrictLocalDbInstance')), N'')
                   OR ISNULL(CONVERT(nvarchar(32), SESSION_CONTEXT(N'WayhunterDistrictEnvironment')), N'') <> N'Development'
                   OR ISNULL(CONVERT(nvarchar(32), CONNECTIONPROPERTY('auth_scheme')), N'') NOT IN (N'NTLM', N'KERBEROS')
                    THROW 51130, 'District migration requires the verified private Development target.', 1;
                """);

            migrationBuilder.AddColumn<string>(
                name: "PrimaryDistrictCode",
                table: "Trips",
                type: "varchar(5)",
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.CreateTable(
                name: "TravelDistrictReference",
                columns: table => new
                {
                    DistrictCode = table.Column<string>(type: "varchar(5)", nullable: false, collation: "Latin1_General_100_BIN2"),
                    DistrictName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    ReferenceVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TravelDistrictReference", x => x.DistrictCode);
                });

            migrationBuilder.InsertData(
                table: "TravelDistrictReference",
                columns: new[] { "DistrictCode", "DistrictName", "IsActive", "ReferenceVersion" },
                values: new object[,]
                {
                    { "LK-11", "Colombo", true, "lk-iso-dcs-2024-v1" },
                    { "LK-12", "Gampaha", true, "lk-iso-dcs-2024-v1" },
                    { "LK-13", "Kalutara", true, "lk-iso-dcs-2024-v1" },
                    { "LK-21", "Kandy", true, "lk-iso-dcs-2024-v1" },
                    { "LK-22", "Matale", true, "lk-iso-dcs-2024-v1" },
                    { "LK-23", "Nuwara Eliya", true, "lk-iso-dcs-2024-v1" },
                    { "LK-31", "Galle", true, "lk-iso-dcs-2024-v1" },
                    { "LK-32", "Matara", true, "lk-iso-dcs-2024-v1" },
                    { "LK-33", "Hambantota", true, "lk-iso-dcs-2024-v1" },
                    { "LK-41", "Jaffna", true, "lk-iso-dcs-2024-v1" },
                    { "LK-42", "Kilinochchi", true, "lk-iso-dcs-2024-v1" },
                    { "LK-43", "Mannar", true, "lk-iso-dcs-2024-v1" },
                    { "LK-44", "Vavuniya", true, "lk-iso-dcs-2024-v1" },
                    { "LK-45", "Mullaitivu", true, "lk-iso-dcs-2024-v1" },
                    { "LK-51", "Batticaloa", true, "lk-iso-dcs-2024-v1" },
                    { "LK-52", "Ampara", true, "lk-iso-dcs-2024-v1" },
                    { "LK-53", "Trincomalee", true, "lk-iso-dcs-2024-v1" },
                    { "LK-61", "Kurunegala", true, "lk-iso-dcs-2024-v1" },
                    { "LK-62", "Puttalam", true, "lk-iso-dcs-2024-v1" },
                    { "LK-71", "Anuradhapura", true, "lk-iso-dcs-2024-v1" },
                    { "LK-72", "Polonnaruwa", true, "lk-iso-dcs-2024-v1" },
                    { "LK-81", "Badulla", true, "lk-iso-dcs-2024-v1" },
                    { "LK-82", "Moneragala", true, "lk-iso-dcs-2024-v1" },
                    { "LK-91", "Ratnapura", true, "lk-iso-dcs-2024-v1" },
                    { "LK-92", "Kegalle", true, "lk-iso-dcs-2024-v1" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Trips_PrimaryDistrictCode",
                table: "Trips",
                column: "PrimaryDistrictCode");

            migrationBuilder.AddForeignKey(
                name: "FK_Trips_TravelDistrictReference_PrimaryDistrictCode",
                table: "Trips",
                column: "PrimaryDistrictCode",
                principalTable: "TravelDistrictReference",
                principalColumn: "DistrictCode");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Trips_TravelDistrictReference_PrimaryDistrictCode",
                table: "Trips");

            migrationBuilder.DropTable(
                name: "TravelDistrictReference");

            migrationBuilder.DropIndex(
                name: "IX_Trips_PrimaryDistrictCode",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "PrimaryDistrictCode",
                table: "Trips");
        }
    }
}
