using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wayhunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddM1UserFollowRelationships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserFollowRelationships",
                columns: table => new
                {
                    FollowerUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    FollowedUserId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AcceptedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserFollowRelationships", x => new { x.FollowerUserId, x.FollowedUserId });
                    table.CheckConstraint("CK_UserFollowRelationships_DecisionOrder", "[AcceptedAtUtc] IS NULL OR [AcceptedAtUtc] >= [RequestedAtUtc]");
                    table.CheckConstraint("CK_UserFollowRelationships_NoSelfFollow", "[FollowerUserId] <> [FollowedUserId]");
                    table.ForeignKey(
                        name: "FK_UserFollowRelationships_Users_FollowedUserId",
                        column: x => x.FollowedUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_UserFollowRelationships_Users_FollowerUserId",
                        column: x => x.FollowerUserId,
                        principalTable: "Users",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserFollowRelationships_FollowedUserId_FollowerUserId",
                table: "UserFollowRelationships",
                columns: new[] { "FollowedUserId", "FollowerUserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserFollowRelationships");
        }
    }
}
