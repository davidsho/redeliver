using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class FailureStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "Failures",
            type: "text",
            nullable: false,
            defaultValue: "Open");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Status",
            table: "Failures");
    }
}
