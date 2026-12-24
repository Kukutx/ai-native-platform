using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AiNative.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224083819_ChatHistoryAsSent : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "history_from_seq",
            table: "conversations",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AlterColumn<string>(
            name: "content_json",
            table: "conversation_messages",
            type: "json",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "jsonb");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "history_from_seq",
            table: "conversations");

        migrationBuilder.AlterColumn<string>(
            name: "content_json",
            table: "conversation_messages",
            type: "jsonb",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "json");
    }
}
