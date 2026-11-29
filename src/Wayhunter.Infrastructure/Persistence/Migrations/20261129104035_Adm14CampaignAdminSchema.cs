using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wayhunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Adm14CampaignAdminSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CampaignAdminAudits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignAdminAudits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CampaignSponsors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignSponsors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AdminCampaigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    SponsorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetDistrict = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    BudgetCoins = table.Column<long>(type: "bigint", nullable: false),
                    StartAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminCampaigns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdminCampaigns_CampaignSponsors_SponsorId",
                        column: x => x.SponsorId,
                        principalTable: "CampaignSponsors",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CampaignContentAuthorizations",
                columns: table => new
                {
                    SponsorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    ContentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    VerifiedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    VerifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignContentAuthorizations", x => new { x.SponsorId, x.Type, x.ContentId });
                    table.ForeignKey(
                        name: "FK_CampaignContentAuthorizations_CampaignSponsors_SponsorId",
                        column: x => x.SponsorId,
                        principalTable: "CampaignSponsors",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdminCampaigns_SponsorId",
                table: "AdminCampaigns",
                column: "SponsorId");

            migrationBuilder.CreateIndex(
                name: "IX_CampaignAdminAudits_RecordId_AtUtc",
                table: "CampaignAdminAudits",
                columns: new[] { "RecordId", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdminCampaigns");

            migrationBuilder.DropTable(
                name: "CampaignAdminAudits");

            migrationBuilder.DropTable(
                name: "CampaignContentAuthorizations");

            migrationBuilder.DropTable(
                name: "CampaignSponsors");
        }
    }
}
