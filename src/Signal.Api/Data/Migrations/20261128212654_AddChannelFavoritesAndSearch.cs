using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Signal.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChannelFavoritesAndSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SearchText", table: "Channels", type: "TEXT", maxLength: 1800,
                nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<bool>(
                name: "IsFavorite", table: "Channels", type: "INTEGER",
                nullable: false, defaultValue: false);
            migrationBuilder.DropIndex(name: "IX_Channels_IsAvailable_Category_Name", table: "Channels");
            migrationBuilder.CreateIndex(
                name: "IX_Channels_IsAvailable_Category_IsFavorite_Name", table: "Channels",
                columns: new[] { "IsAvailable", "Category", "IsFavorite", "Name" });
            migrationBuilder.CreateIndex(name: "IX_Channels_IsAvailable_Language", table: "Channels", columns: new[] { "IsAvailable", "Language" });
            migrationBuilder.CreateIndex(name: "IX_Channels_IsAvailable_Quality", table: "Channels", columns: new[] { "IsAvailable", "Quality" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Channels_IsAvailable_Quality", table: "Channels");
            migrationBuilder.DropIndex(name: "IX_Channels_IsAvailable_Language", table: "Channels");
            migrationBuilder.DropIndex(name: "IX_Channels_IsAvailable_Category_IsFavorite_Name", table: "Channels");
            migrationBuilder.CreateIndex(name: "IX_Channels_IsAvailable_Category_Name", table: "Channels", columns: new[] { "IsAvailable", "Category", "Name" });
            migrationBuilder.DropColumn(name: "IsFavorite", table: "Channels");
            migrationBuilder.DropColumn(name: "SearchText", table: "Channels");
        }
    }
}
