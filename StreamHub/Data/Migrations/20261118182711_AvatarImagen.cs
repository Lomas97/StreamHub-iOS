using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreamHub.Data.Migrations
{
    /// <inheritdoc />
    public partial class AvatarImagen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AvatarImage",
                table: "Profiles",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AvatarImage",
                table: "Profiles");
        }
    }
}
