using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialAdminBootstrap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "InitialAdminCreated",
                table: "Installation",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InitialAdminCreated",
                table: "Installation");
        }
    }
}
