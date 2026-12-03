using System;
using Flowshop.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowshop.Modules.Shipping.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialShipping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "shipping");

            migrationBuilder.CreateTable(
                name: "delivery_methods",
                schema: "shipping",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    PriceCents = table.Column<long>(type: "bigint", nullable: false),
                    FreeOverCents = table.Column<long>(type: "bigint", nullable: true),
                    Estimate = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    CollectionAddress = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_methods", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_methods_TenantId",
                schema: "shipping",
                table: "delivery_methods",
                column: "TenantId");
        
            // Store isolation backstop: see RowLevelSecurity.
            migrationBuilder.Sql(RowLevelSecurity.EnableForTable("shipping", "delivery_methods"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "delivery_methods",
                schema: "shipping");
        }
    }
}
