using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSportsBroadcasts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The sports prototype used hard-coded identifiers and denormalised
            // stream URLs. Rebuild the tables so external identifiers are the
            // synchronisation key and broadcasts reference channels by id.
            migrationBuilder.DropTable(name: "Matches");
            migrationBuilder.DropTable(name: "Fixtures");
            migrationBuilder.DropTable(name: "Teams");
            migrationBuilder.DropTable(name: "Competitions");

            migrationBuilder.CreateTable(
                name: "Competitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    LogoUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Region = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Country = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Competitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Teams",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ShortName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    LogoUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Country = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Teams", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Fixtures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CompetitionId = table.Column<int>(type: "INTEGER", nullable: false),
                    HomeTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    AwayTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    HomeScore = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayScore = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Fixtures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Fixtures_Competitions_CompetitionId",
                        column: x => x.CompetitionId,
                        principalTable: "Competitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Fixtures_Teams_AwayTeamId",
                        column: x => x.AwayTeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Fixtures_Teams_HomeTeamId",
                        column: x => x.HomeTeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Broadcasts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FixtureId = table.Column<int>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProgrammeTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    StartUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    MatchConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Broadcasts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Broadcasts_Channels_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Broadcasts_Fixtures_FixtureId",
                        column: x => x.FixtureId,
                        principalTable: "Fixtures",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(name: "IX_Competitions_ExternalId", table: "Competitions", column: "ExternalId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Competitions_Name", table: "Competitions", column: "Name");
            migrationBuilder.CreateIndex(name: "IX_Teams_ExternalId", table: "Teams", column: "ExternalId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Teams_Name", table: "Teams", column: "Name");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_ExternalId", table: "Fixtures", column: "ExternalId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Fixtures_CompetitionId", table: "Fixtures", column: "CompetitionId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_HomeTeamId", table: "Fixtures", column: "HomeTeamId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_AwayTeamId", table: "Fixtures", column: "AwayTeamId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_ScheduledAtUtc", table: "Fixtures", column: "ScheduledAtUtc");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_Status", table: "Fixtures", column: "Status");
            migrationBuilder.CreateIndex(name: "IX_Broadcasts_ChannelId", table: "Broadcasts", column: "ChannelId");
            migrationBuilder.CreateIndex(name: "IX_Broadcasts_FixtureId_ChannelId", table: "Broadcasts", columns: new[] { "FixtureId", "ChannelId" }, unique: true);
            migrationBuilder.CreateIndex(name: "IX_Broadcasts_StartUtc", table: "Broadcasts", column: "StartUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Broadcasts");
            migrationBuilder.DropTable(name: "Fixtures");
            migrationBuilder.DropTable(name: "Teams");
            migrationBuilder.DropTable(name: "Competitions");

            migrationBuilder.CreateTable(
                name: "Competitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    LogoUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Region = table.Column<string>(type: "TEXT", nullable: true),
                    Country = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_Competitions", x => x.Id));

            migrationBuilder.CreateTable(
                name: "Teams",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    LogoUrl = table.Column<string>(type: "TEXT", nullable: true),
                    ShortName = table.Column<string>(type: "TEXT", nullable: true),
                    Region = table.Column<string>(type: "TEXT", nullable: true),
                    Country = table.Column<string>(type: "TEXT", nullable: true),
                    CompetitionId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Teams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Teams_Competitions_CompetitionId",
                        column: x => x.CompetitionId,
                        principalTable: "Competitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Fixtures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompetitionId = table.Column<int>(type: "INTEGER", nullable: false),
                    HomeTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    AwayTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: true),
                    HomeScore = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayScore = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Fixtures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Fixtures_Competitions_CompetitionId",
                        column: x => x.CompetitionId,
                        principalTable: "Competitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Fixtures_Teams_AwayTeamId",
                        column: x => x.AwayTeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Fixtures_Teams_HomeTeamId",
                        column: x => x.HomeTeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Matches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FixtureId = table.Column<int>(type: "INTEGER", nullable: false),
                    CompetitionId = table.Column<int>(type: "INTEGER", nullable: false),
                    HomeTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    AwayTeamId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: true),
                    HomeScore = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayScore = table.Column<int>(type: "INTEGER", nullable: true),
                    CompetitionName = table.Column<string>(type: "TEXT", nullable: true),
                    CompetitionLogoUrl = table.Column<string>(type: "TEXT", nullable: true),
                    CompetitionRegion = table.Column<string>(type: "TEXT", nullable: true),
                    CompetitionCountry = table.Column<string>(type: "TEXT", nullable: true),
                    HomeTeamName = table.Column<string>(type: "TEXT", nullable: true),
                    HomeTeamLogoUrl = table.Column<string>(type: "TEXT", nullable: true),
                    HomeTeamShortName = table.Column<string>(type: "TEXT", nullable: true),
                    HomeTeamRegion = table.Column<string>(type: "TEXT", nullable: true),
                    HomeTeamCountry = table.Column<string>(type: "TEXT", nullable: true),
                    AwayTeamName = table.Column<string>(type: "TEXT", nullable: true),
                    AwayTeamLogoUrl = table.Column<string>(type: "TEXT", nullable: true),
                    AwayTeamShortName = table.Column<string>(type: "TEXT", nullable: true),
                    AwayTeamRegion = table.Column<string>(type: "TEXT", nullable: true),
                    AwayTeamCountry = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ChannelIds = table.Column<string>(type: "TEXT", nullable: false),
                    StreamUrls = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Matches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Matches_Fixtures_FixtureId",
                        column: x => x.FixtureId,
                        principalTable: "Fixtures",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(name: "IX_Competitions_Name", table: "Competitions", column: "Name");
            migrationBuilder.CreateIndex(name: "IX_Teams_CompetitionId", table: "Teams", column: "CompetitionId");
            migrationBuilder.CreateIndex(name: "IX_Teams_Name", table: "Teams", column: "Name");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_AwayTeamId", table: "Fixtures", column: "AwayTeamId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_CompetitionId", table: "Fixtures", column: "CompetitionId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_HomeTeamId", table: "Fixtures", column: "HomeTeamId");
            migrationBuilder.CreateIndex(name: "IX_Fixtures_ScheduledAtUtc", table: "Fixtures", column: "ScheduledAtUtc");
            migrationBuilder.CreateIndex(name: "IX_Matches_FixtureId", table: "Matches", column: "FixtureId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Matches_Status", table: "Matches", column: "Status");
        }
    }
}
