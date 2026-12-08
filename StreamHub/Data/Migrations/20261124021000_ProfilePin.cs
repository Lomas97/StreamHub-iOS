using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StreamHub.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124021000_ProfilePin")]
public sealed class ProfilePin : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("PinHash", "Profiles", "TEXT", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("PinHash", "Profiles");
}
