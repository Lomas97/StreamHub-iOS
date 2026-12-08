using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203093000_ProgressResetBarrier")]
public sealed class ProgressResetBarrier : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>("ResetAt", "WatchProgress", "TEXT", nullable: true);
        migrationBuilder.Sql("""
            UPDATE "WatchProgress" SET "ResetAt" = "UpdatedAt"
            WHERE "Watched" = 0 AND "PositionPercent" = 0 AND COALESCE("PositionSeconds", 0) = 0
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("ResetAt", "WatchProgress");
}
