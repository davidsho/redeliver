using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class Replays : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Version",
            table: "Failures",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Detail",
            table: "AuditEntries",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "FailureId",
            table: "AuditEntries",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Subject",
            table: "AuditEntries",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Version",
            table: "Failures");

        migrationBuilder.DropColumn(
            name: "Detail",
            table: "AuditEntries");

        migrationBuilder.DropColumn(
            name: "FailureId",
            table: "AuditEntries");

        migrationBuilder.DropColumn(
            name: "Subject",
            table: "AuditEntries");
    }
}
