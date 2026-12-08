using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124015000_PersonalLists")]
public sealed class PersonalLists : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("PersonalLists", table => new
        {
            Id = table.Column<int>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            ProfileId = table.Column<int>("INTEGER", nullable: false),
            Name = table.Column<string>("TEXT", maxLength: 60, nullable: false),
            Description = table.Column<string>("TEXT", maxLength: 500, nullable: false),
            ItemsJson = table.Column<string>("TEXT", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_PersonalLists", row => row.Id);
            table.ForeignKey("FK_PersonalLists_Profiles_ProfileId", row => row.ProfileId,
                "Profiles", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_PersonalLists_ProfileId_Name", "PersonalLists", new[] { "ProfileId", "Name" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("PersonalLists");
}
