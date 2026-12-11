using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RuItUnion.FeedbackBot.Data.Migrations;

/// <inheritdoc />
public partial class _20261211010438_QueueUnixMin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<DateTime>(
            name: "LockedFrom",
            schema: "FeedbackBot",
            table: "Topics",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc),
            oldClrType: typeof(DateTime),
            oldType: "timestamp with time zone",
            oldDefaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

        migrationBuilder.AlterColumn<DateTime>(
            name: "LastAssignmentTime",
            schema: "FeedbackBot",
            table: "Queue",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc),
            oldClrType: typeof(DateTime),
            oldType: "timestamp with time zone",
            oldDefaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<DateTime>(
            name: "LockedFrom",
            schema: "FeedbackBot",
            table: "Topics",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
            oldClrType: typeof(DateTime),
            oldType: "timestamp with time zone",
            oldDefaultValue: new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc));

        migrationBuilder.AlterColumn<DateTime>(
            name: "LastAssignmentTime",
            schema: "FeedbackBot",
            table: "Queue",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
            oldClrType: typeof(DateTime),
            oldType: "timestamp with time zone",
            oldDefaultValue: new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc));
    }
}
