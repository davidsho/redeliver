using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class EditedCopies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "OriginalSequence",
            table: "AuditEntries",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OriginalStream",
            table: "AuditEntries",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "OriginalSequence",
            table: "AuditEntries");

        migrationBuilder.DropColumn(
            name: "OriginalStream",
            table: "AuditEntries");
    }
}
