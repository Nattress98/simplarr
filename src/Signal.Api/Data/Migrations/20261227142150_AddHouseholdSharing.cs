using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHouseholdSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HouseholdOwnerUserId",
                table: "AspNetUsers",
                type: "TEXT",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HouseholdInvites",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    InviterUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    HouseholdOwnerUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    TokenHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HouseholdInvites", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_HouseholdOwnerUserId",
                table: "AspNetUsers",
                column: "HouseholdOwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdInvites_HouseholdOwnerUserId_AcceptedAtUtc_RevokedAtUtc",
                table: "HouseholdInvites",
                columns: new[] { "HouseholdOwnerUserId", "AcceptedAtUtc", "RevokedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdInvites_HouseholdOwnerUserId_Email",
                table: "HouseholdInvites",
                columns: new[] { "HouseholdOwnerUserId", "Email" });

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdInvites_TokenHash",
                table: "HouseholdInvites",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HouseholdInvites");

            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_HouseholdOwnerUserId",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "HouseholdOwnerUserId",
                table: "AspNetUsers");
        }
    }
}
