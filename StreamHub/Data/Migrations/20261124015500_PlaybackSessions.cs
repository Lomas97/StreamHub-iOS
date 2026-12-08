using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124015500_PlaybackSessions")]
public sealed class PlaybackSessions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("PlaybackSessions", table => new
        {
            Id = table.Column<string>("TEXT", maxLength: 32, nullable: false),
            ProfileId = table.Column<int>("INTEGER", nullable: false),
            TmdbId = table.Column<int>("INTEGER", nullable: false),
            MediaType = table.Column<string>("TEXT", maxLength: 10, nullable: false),
            SeasonNumber = table.Column<int>("INTEGER", nullable: false),
            EpisodeNumber = table.Column<int>("INTEGER", nullable: false),
            StartedAt = table.Column<DateTime>("TEXT", nullable: false),
            LastActivity = table.Column<DateTime>("TEXT", nullable: false),
            EffectiveSeconds = table.Column<double>("REAL", nullable: false),
            Completed = table.Column<bool>("INTEGER", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_PlaybackSessions", row => row.Id);
            table.ForeignKey("FK_PlaybackSessions_Profiles_ProfileId", row => row.ProfileId,
                "Profiles", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_PlaybackSessions_ProfileId_LastActivity", "PlaybackSessions", new[] { "ProfileId", "LastActivity" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("PlaybackSessions");
}
