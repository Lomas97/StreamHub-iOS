using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124014500_ExactPlaybackProgress")]
public sealed class ExactPlaybackProgress : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>("PositionSeconds", "WatchProgress", "REAL", nullable: true);
        migrationBuilder.AddColumn<double>("DurationSeconds", "WatchProgress", "REAL", nullable: true);
        migrationBuilder.AddColumn<bool>("HiddenFromContinue", "WatchProgress", "INTEGER", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("PositionSeconds", "WatchProgress");
        migrationBuilder.DropColumn("DurationSeconds", "WatchProgress");
        migrationBuilder.DropColumn("HiddenFromContinue", "WatchProgress");
    }
}
