using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFixtureSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SessionsJson",
                table: "Fixtures",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SessionsJson",
                table: "Fixtures");
        }
    }
}
