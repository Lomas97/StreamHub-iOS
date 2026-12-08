using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203090000_LibrarySyncBaseline")]
public sealed class LibrarySyncBaseline : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("SyncBaselineJson", "Profiles", "TEXT", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("SyncBaselineJson", "Profiles");
}
