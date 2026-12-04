using System;
using Flowshop.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowshop.Modules.Shipping.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CourierSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Provider",
                schema: "shipping",
                table: "delivery_methods",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None"); // existing options keep their flat price

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "shipping",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BobGoKeyProtected = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    BobGoKeyHint = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    BobGoSandbox = table.Column<bool>(type: "boolean", nullable: false),
                    ShipFromCompany = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ShipFromStreet = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ShipFromSuburb = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ShipFromCity = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ShipFromProvince = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ShipFromPostalCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    DefaultWeightGrams = table.Column<int>(type: "integer", nullable: false),
                    PargoMapToken = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_settings_TenantId",
                schema: "shipping",
                table: "settings",
                column: "TenantId",
                unique: true);

            // Store isolation backstop: see RowLevelSecurity.
            migrationBuilder.Sql(RowLevelSecurity.EnableForTable("shipping", "settings"));
            migrationBuilder.Sql(RowLevelSecurity.GrantToApp("shipping", "settings"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "settings",
                schema: "shipping");

            migrationBuilder.DropColumn(
                name: "Provider",
                schema: "shipping",
                table: "delivery_methods");
        }
    }
}
