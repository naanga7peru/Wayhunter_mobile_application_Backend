using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wayhunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinalizeWayhunterIntegratedSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "Games",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "Games",
                type: "float",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GameCreatorPictures",
                columns: table => new
                {
                    MediaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatorUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    GameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StepNumber = table.Column<int>(type: "int", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ProviderAssetIdHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PrivateMediaReference = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    VerificationStatus = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VerifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameCreatorPictures", x => x.MediaId);
                    table.CheckConstraint("CK_GameCreatorPictures_Expiry", "[ExpiresAtUtc] > [CreatedAtUtc] AND ([VerifiedAtUtc] IS NULL OR ([VerifiedAtUtc] >= [CreatedAtUtc] AND [VerifiedAtUtc] < [ExpiresAtUtc]))");
                    table.CheckConstraint("CK_GameCreatorPictures_State", "([VerificationStatus] = 0 AND [ProviderAssetIdHash] IS NULL AND [PrivateMediaReference] IS NULL AND [VerifiedAtUtc] IS NULL) OR ([VerificationStatus] = 1 AND [ProviderAssetIdHash] IS NOT NULL AND [PrivateMediaReference] IS NOT NULL AND [VerifiedAtUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_GameCreatorPictures_GameSteps_GameId_StepNumber",
                        columns: x => new { x.GameId, x.StepNumber },
                        principalTable: "GameSteps",
                        principalColumns: new[] { "GameId", "StepNumber" });
                    table.ForeignKey(
                        name: "FK_GameCreatorPictures_Users_CreatorUserId",
                        column: x => x.CreatorUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "UserModerationAudit",
                schema: "dbo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    TargetUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserModerationAudit", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameCreatorPictures_CreatorUserId",
                table: "GameCreatorPictures",
                column: "CreatorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GameCreatorPictures_Stage",
                table: "GameCreatorPictures",
                columns: new[] { "GameId", "StepNumber" });

            migrationBuilder.CreateIndex(
                name: "UX_GameCreatorPictures_ProviderAsset",
                table: "GameCreatorPictures",
                column: "ProviderAssetIdHash",
                unique: true,
                filter: "[ProviderAssetIdHash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_GameCreatorPictures_Reservation",
                table: "GameCreatorPictures",
                column: "ReservationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserModerationAudit_TargetUserId_OccurredAtUtc",
                schema: "dbo",
                table: "UserModerationAudit",
                columns: new[] { "TargetUserId", "OccurredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameCreatorPictures");

            migrationBuilder.DropTable(
                name: "UserModerationAudit",
                schema: "dbo");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "Games");
        }
    }
}
