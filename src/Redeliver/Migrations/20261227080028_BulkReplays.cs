using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class BulkReplays : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "BulkReplayId",
            table: "AuditEntries",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "BulkReplays",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Username = table.Column<string>(type: "text", nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Rate = table.Column<int>(type: "integer", nullable: false),
                Stream = table.Column<string>(type: "text", nullable: true),
                Consumer = table.Column<string>(type: "text", nullable: true),
                Subject = table.Column<string>(type: "text", nullable: true),
                From = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                State = table.Column<string>(type: "text", nullable: false),
                Problem = table.Column<string>(type: "text", nullable: true),
                Total = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BulkReplays", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "BulkReplayItems",
            columns: table => new
            {
                BulkReplayId = table.Column<long>(type: "bigint", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                FailureId = table.Column<long>(type: "bigint", nullable: false),
                Version = table.Column<int>(type: "integer", nullable: false),
                Outcome = table.Column<string>(type: "text", nullable: false),
                Detail = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BulkReplayItems", x => new { x.BulkReplayId, x.Position });
                table.ForeignKey(
                    name: "FK_BulkReplayItems_BulkReplays_BulkReplayId",
                    column: x => x.BulkReplayId,
                    principalTable: "BulkReplays",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BulkReplayItems");

        migrationBuilder.DropTable(
            name: "BulkReplays");

        migrationBuilder.DropColumn(
            name: "BulkReplayId",
            table: "AuditEntries");
    }
}
