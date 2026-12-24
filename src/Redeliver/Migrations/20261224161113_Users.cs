using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class Users : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsDisabled",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "MustChangePassword",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "AffectedUsername",
            table: "AuditEntries",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsDisabled",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "MustChangePassword",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "AffectedUsername",
            table: "AuditEntries");
    }
}
