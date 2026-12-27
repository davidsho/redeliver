using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Redeliver.Migrations;

/// <inheritdoc />
public partial class SingleSignOn : Migration
{
    private static readonly string[] IssuerAndSubject = ["Issuer", "Subject"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "Users",
            type: "text",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AddColumn<string>(
            name: "Issuer",
            table: "Users",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Subject",
            table: "Users",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "EndsAt",
            table: "Sessions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Users_Issuer_Subject",
            table: "Users",
            columns: IssuerAndSubject,
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Users_Issuer_Subject",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "Issuer",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "Subject",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "EndsAt",
            table: "Sessions");

        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "Users",
            type: "text",
            nullable: false,
            defaultValue: "",
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);
    }
}
