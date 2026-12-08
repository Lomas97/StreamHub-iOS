using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203100000_PlaybackSessionSyncIndex")]
public sealed class PlaybackSessionSyncIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateIndex("IX_PlaybackSessions_ProfileId_Id", "PlaybackSessions", ["ProfileId", "Id"]);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropIndex("IX_PlaybackSessions_ProfileId_Id", "PlaybackSessions");
}
