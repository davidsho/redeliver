using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class AuditOrder : Migration
{
    private static readonly string[] TimeAndId = ["At", "Id"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_AuditEntries_At_Id",
            table: "AuditEntries",
            columns: TimeAndId);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AuditEntries_At_Id",
            table: "AuditEntries");
    }
}
