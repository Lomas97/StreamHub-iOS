using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124022000_SeriesSubscriptions")]
public sealed class SeriesSubscriptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("SeriesFollows", table => new
        {
            ProfileId = table.Column<int>("INTEGER", nullable: false),
            TmdbId = table.Column<int>("INTEGER", nullable: false),
            Following = table.Column<bool>("INTEGER", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_SeriesFollows", row => new { row.ProfileId, row.TmdbId });
            table.ForeignKey("FK_SeriesFollows_Profiles_ProfileId", row => row.ProfileId, "Profiles", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateTable("NotificationReceipts", table => new
        {
            ProfileId = table.Column<int>("INTEGER", nullable: false),
            NotificationId = table.Column<string>("TEXT", maxLength: 80, nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_NotificationReceipts", row => new { row.ProfileId, row.NotificationId });
            table.ForeignKey("FK_NotificationReceipts_Profiles_ProfileId", row => row.ProfileId, "Profiles", "Id", onDelete: ReferentialAction.Cascade);
        });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("NotificationReceipts");
        migrationBuilder.DropTable("SeriesFollows");
    }
}
