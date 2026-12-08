using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129090000_ProfilePlaybackAndSync")]
public sealed class ProfilePlaybackAndSync : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("PreferredPlaybackLanguage", "Profiles", "TEXT", maxLength: 5, nullable: true);
        migrationBuilder.AddColumn<string>("SyncId", "Profiles", "TEXT", maxLength: 32, nullable: false, defaultValue: "");
        migrationBuilder.Sql("""UPDATE "Profiles" SET "SyncId" = lower(hex(randomblob(16)))""");
        migrationBuilder.CreateIndex("IX_Profiles_SyncId", "Profiles", "SyncId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_Profiles_SyncId", "Profiles");
        migrationBuilder.DropColumn("SyncId", "Profiles");
        migrationBuilder.DropColumn("PreferredPlaybackLanguage", "Profiles");
    }
}
