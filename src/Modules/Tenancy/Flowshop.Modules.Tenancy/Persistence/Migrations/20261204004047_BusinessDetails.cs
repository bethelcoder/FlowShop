using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowshop.Modules.Tenancy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BusinessAddress",
                schema: "tenancy",
                table: "stores",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                schema: "tenancy",
                table: "stores",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactPhone",
                schema: "tenancy",
                table: "stores",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegalName",
                schema: "tenancy",
                table: "stores",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VatNumber",
                schema: "tenancy",
                table: "stores",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BusinessAddress",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "ContactEmail",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "ContactPhone",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "LegalName",
                schema: "tenancy",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "VatNumber",
                schema: "tenancy",
                table: "stores");
        }
    }
}
