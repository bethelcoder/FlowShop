using System;
using Flowshop.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowshop.Modules.Tenancy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OnboardingAndOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ThemeChosenAt",
                schema: "tenancy",
                table: "stores",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThemeSettings",
                schema: "tenancy",
                table: "stores",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WentLiveAt",
                schema: "tenancy",
                table: "stores",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "tenancy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2100)", maxLength: 2100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_messages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_NextAttemptAt",
                schema: "tenancy",
                table: "outbox_messages",
                column: "NextAttemptAt",
                filter: "\"ProcessedAt\" IS NULL");
        
            // Platform-level outbox (not store-owned): the app role reads and updates it, no RLS.
            migrationBuilder.Sql(RowLevelSecurity.GrantToApp("tenancy", "outbox_messages"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "tenancy");

            migrationBuilder.DropColumn(
                name: "ThemeChosenAt",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "ThemeSettings",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "WentLiveAt",
                schema: "tenancy",
                table: "stores");
        }
    }
}
