using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPerUserWorkspaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OwnerUserId",
                table: "Providers",
                type: "TEXT",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "UserChannelStates",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSeenAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PlayedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PlayCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserChannelStates", x => new { x.WorkspaceId, x.ChannelId });
                    table.ForeignKey(
                        name: "FK_UserChannelStates_Channels_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Providers_OwnerUserId",
                table: "Providers",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserChannelStates_ChannelId_WorkspaceId",
                table: "UserChannelStates",
                columns: new[] { "ChannelId", "WorkspaceId" });

            migrationBuilder.CreateIndex(
                name: "IX_UserChannelStates_WorkspaceId_IsFavorite",
                table: "UserChannelStates",
                columns: new[] { "WorkspaceId", "IsFavorite" });

            // Preserve legacy favourites and watch history before dropping the
            // channel-level columns. Unauthenticated installations used the
            // explicit shared workspace; owned providers map to their owner.
            migrationBuilder.Sql("""
                INSERT INTO "UserChannelStates" ("WorkspaceId", "ChannelId", "IsFavorite", "LastSeenAtUtc", "PlayedAtUtc", "PlayCount")
                SELECT COALESCE(p."OwnerUserId", 'shared'), c."Id", c."IsFavorite", c."LastSeenAtUtc", c."PlayedAtUtc", c."PlayCount"
                FROM "Channels" c
                INNER JOIN "Providers" p ON p."Id" = c."ProviderId"
                WHERE c."IsFavorite" = 1 OR c."PlayCount" > 0;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Channels_IsAvailable_Category_IsFavorite_Name",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "IsFavorite",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "LastSeenAtUtc",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "PlayCount",
                table: "Channels");

            migrationBuilder.DropColumn(
                name: "PlayedAtUtc",
                table: "Channels");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_IsAvailable_Category_Name",
                table: "Channels",
                columns: new[] { "IsAvailable", "Category", "Name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Channels_IsAvailable_Category_Name",
                table: "Channels");

            migrationBuilder.AddColumn<bool>(
                name: "IsFavorite",
                table: "Channels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAtUtc",
                table: "Channels",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<int>(
                name: "PlayCount",
                table: "Channels",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "PlayedAtUtc",
                table: "Channels",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.Sql("""
                UPDATE "Channels"
                SET "IsFavorite" = COALESCE((SELECT s."IsFavorite" FROM "UserChannelStates" s WHERE s."ChannelId" = "Channels"."Id" ORDER BY s."IsFavorite" DESC LIMIT 1), 0),
                    "LastSeenAtUtc" = COALESCE((SELECT s."LastSeenAtUtc" FROM "UserChannelStates" s WHERE s."ChannelId" = "Channels"."Id" ORDER BY s."LastSeenAtUtc" DESC LIMIT 1), "LastSeenAtUtc"),
                    "PlayedAtUtc" = COALESCE((SELECT s."PlayedAtUtc" FROM "UserChannelStates" s WHERE s."ChannelId" = "Channels"."Id" ORDER BY s."PlayedAtUtc" DESC LIMIT 1), "PlayedAtUtc"),
                    "PlayCount" = COALESCE((SELECT MAX(s."PlayCount") FROM "UserChannelStates" s WHERE s."ChannelId" = "Channels"."Id"), 0);
                """);

            migrationBuilder.DropTable(
                name: "UserChannelStates");

            migrationBuilder.DropIndex(
                name: "IX_Providers_OwnerUserId",
                table: "Providers");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "Providers");

            migrationBuilder.CreateIndex(
                name: "IX_Channels_IsAvailable_Category_IsFavorite_Name",
                table: "Channels",
                columns: new[] { "IsAvailable", "Category", "IsFavorite", "Name" });
        }
    }
}
