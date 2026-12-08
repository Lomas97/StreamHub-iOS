using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203092000_PersonalListSyncIdentity")]
public sealed class PersonalListSyncIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("SyncId", "PersonalLists", "TEXT", maxLength: 32, nullable: false, defaultValue: "");
        migrationBuilder.Sql("""UPDATE "PersonalLists" SET "SyncId" = lower(hex(randomblob(16)))""");
        migrationBuilder.CreateIndex("IX_PersonalLists_ProfileId_SyncId", "PersonalLists", ["ProfileId", "SyncId"], unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_PersonalLists_ProfileId_SyncId", "PersonalLists");
        migrationBuilder.DropColumn("SyncId", "PersonalLists");
    }
}
