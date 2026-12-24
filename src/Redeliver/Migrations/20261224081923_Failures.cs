using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class Failures : Migration
{
    private static readonly string[] TimeAndId = ["AnnouncedAt", "Id"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Failures",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                AnnouncementId = table.Column<string>(type: "text", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Stream = table.Column<string>(type: "text", nullable: false),
                Consumer = table.Column<string>(type: "text", nullable: false),
                Sequence = table.Column<long>(type: "bigint", nullable: false),
                Deliveries = table.Column<long>(type: "bigint", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: true),
                AnnouncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Subject = table.Column<string>(type: "text", nullable: true),
                Headers = table.Column<byte[]>(type: "bytea", nullable: true),
                Body = table.Column<byte[]>(type: "bytea", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Failures", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Failures_AnnouncedAt_Id",
            table: "Failures",
            columns: TimeAndId);

        migrationBuilder.CreateIndex(
            name: "IX_Failures_AnnouncementId",
            table: "Failures",
            column: "AnnouncementId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Failures");
    }
}
