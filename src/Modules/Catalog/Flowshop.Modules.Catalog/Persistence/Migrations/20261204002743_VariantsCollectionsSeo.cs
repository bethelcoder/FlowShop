using System;
using Flowshop.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Flowshop.Modules.Catalog.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VariantsCollectionsSeo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AddColumn<string>(
                name: "SeoDescription",
                schema: "catalog",
                table: "products",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeoTitle",
                schema: "catalog",
                table: "products",
                type: "character varying(70)",
                maxLength: 70,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                schema: "catalog",
                table: "products",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Active");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                schema: "catalog",
                table: "products",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "images",
                schema: "catalog",
                table: "products",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "options",
                schema: "catalog",
                table: "products",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "collections",
                schema: "catalog",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Handle = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    ImageUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    SeoTitle = table.Column<string>(type: "character varying(70)", maxLength: 70, nullable: true),
                    SeoDescription = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "variants",
                schema: "catalog",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Option1 = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Option2 = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Option3 = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    PriceCents = table.Column<long>(type: "bigint", nullable: false),
                    CompareAtPriceCents = table.Column<long>(type: "bigint", nullable: true),
                    Sku = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TrackInventory = table.Column<bool>(type: "boolean", nullable: false),
                    InventoryQuantity = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_variants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_variants_products_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "catalog",
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "collection_products",
                schema: "catalog",
                columns: table => new
                {
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_products", x => new { x.CollectionId, x.ProductId });
                    table.ForeignKey(
                        name: "FK_collection_products_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalSchema: "catalog",
                        principalTable: "collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_collection_products_products_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "catalog",
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_products_TenantId_Status_CreatedAt",
                schema: "catalog",
                table: "products",
                columns: new[] { "TenantId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_collection_products_ProductId",
                schema: "catalog",
                table: "collection_products",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_collection_products_TenantId_ProductId",
                schema: "catalog",
                table: "collection_products",
                columns: new[] { "TenantId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_collections_TenantId_Handle",
                schema: "catalog",
                table: "collections",
                columns: new[] { "TenantId", "Handle" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_variants_ProductId",
                schema: "catalog",
                table: "variants",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_variants_TenantId_ProductId_Position",
                schema: "catalog",
                table: "variants",
                columns: new[] { "TenantId", "ProductId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_variants_TenantId_Sku",
                schema: "catalog",
                table: "variants",
                columns: new[] { "TenantId", "Sku" });

            // Existing products: Published → Status, one default variant each, the single photo → gallery.
            // The admin role owns these tables; lift FORCE briefly so its data fixes see every store's rows.
            migrationBuilder.Sql("""
                ALTER TABLE catalog.products NO FORCE ROW LEVEL SECURITY;
                UPDATE catalog.products SET
                    "Status" = CASE WHEN "Published" THEN 'Active' ELSE 'Draft' END,
                    "UpdatedAt" = "CreatedAt",
                    images = CASE WHEN "ImageUrl" IS NULL THEN '[]'::jsonb
                                  ELSE jsonb_build_array(jsonb_build_object('Url', "ImageUrl", 'Alt', NULL)) END,
                    options = '[]'::jsonb;
                INSERT INTO catalog.variants ("Id", "TenantId", "ProductId", "PriceCents", "CompareAtPriceCents", "TrackInventory", "InventoryQuantity", "Position")
                SELECT gen_random_uuid(), "TenantId", "Id", "PriceCents", "CompareAtPriceCents", false, 0, 0 FROM catalog.products;
                ALTER TABLE catalog.products FORCE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropColumn(
                name: "Published",
                schema: "catalog",
                table: "products");

            // Store isolation backstop for the new store-owned tables: see RowLevelSecurity.
            migrationBuilder.Sql(RowLevelSecurity.EnableForTable("catalog", "variants"));
            migrationBuilder.Sql(RowLevelSecurity.EnableForTable("catalog", "collections"));
            migrationBuilder.Sql(RowLevelSecurity.EnableForTable("catalog", "collection_products"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "collection_products",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "variants",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "collections",
                schema: "catalog");

            migrationBuilder.DropIndex(
                name: "IX_products_TenantId_Status_CreatedAt",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "SeoDescription",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "SeoTitle",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "Status",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "images",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "options",
                schema: "catalog",
                table: "products");

            migrationBuilder.AddColumn<bool>(
                name: "Published",
                schema: "catalog",
                table: "products",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }
    }
}
