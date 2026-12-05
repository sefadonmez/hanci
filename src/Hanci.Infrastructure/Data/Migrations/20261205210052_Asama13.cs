using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hanci.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Asama13 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_items_name",
                table: "stock_items");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "stock_items",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AddColumn<decimal>(
                name: "recipe_yield",
                table: "stock_items",
                type: "numeric(14,3)",
                precision: 14,
                scale: 3,
                nullable: false,
                defaultValue: 1m);

            migrationBuilder.AddColumn<Guid>(
                name: "linked_product_id",
                table: "modifiers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_item_id",
                table: "check_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "combo_components",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    combo_product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    portion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(14,3)", precision: 14, scale: 3, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_combo_components", x => x.id);
                    table.CheckConstraint("ck_combo_components_not_self", "combo_product_id <> product_id");
                    table.CheckConstraint("ck_combo_components_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_combo_components_product_portions_portion_id",
                        column: x => x.portion_id,
                        principalTable: "product_portions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_combo_components_products_combo_product_id",
                        column: x => x.combo_product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_combo_components_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_items_name",
                table: "stock_items",
                column: "name",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_modifiers_linked_product_id",
                table: "modifiers",
                column: "linked_product_id");

            migrationBuilder.CreateIndex(
                name: "ix_combo_components_combo_product_id",
                table: "combo_components",
                column: "combo_product_id");

            migrationBuilder.CreateIndex(
                name: "ix_combo_components_portion_id",
                table: "combo_components",
                column: "portion_id");

            migrationBuilder.CreateIndex(
                name: "ix_combo_components_product_id",
                table: "combo_components",
                column: "product_id");

            migrationBuilder.AddForeignKey(
                name: "fk_modifiers_products_linked_product_id",
                table: "modifiers",
                column: "linked_product_id",
                principalTable: "products",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_modifiers_products_linked_product_id",
                table: "modifiers");

            migrationBuilder.DropTable(
                name: "combo_components");

            migrationBuilder.DropIndex(
                name: "ix_stock_items_name",
                table: "stock_items");

            migrationBuilder.DropIndex(
                name: "ix_modifiers_linked_product_id",
                table: "modifiers");

            migrationBuilder.DropColumn(
                name: "recipe_yield",
                table: "stock_items");

            migrationBuilder.DropColumn(
                name: "linked_product_id",
                table: "modifiers");

            migrationBuilder.DropColumn(
                name: "source_item_id",
                table: "check_items");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "stock_items",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.CreateIndex(
                name: "ix_stock_items_name",
                table: "stock_items",
                column: "name",
                unique: true);
        }
    }
}
