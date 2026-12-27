using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFixtureExactStartTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasExactStartTime",
                table: "Fixtures",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasExactStartTime",
                table: "Fixtures");
        }
    }
}
