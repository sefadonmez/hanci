using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hanci.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeliveryCustomers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "change_for",
                table: "checks",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "courier_id",
                table: "checks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "customer_id",
                table: "checks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_name",
                table: "checks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_phone",
                table: "checks",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "delivery_address",
                table: "checks",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "delivery_directions",
                table: "checks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "dispatched_at",
                table: "checks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "planned_payment_method_id",
                table: "checks",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "customers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    address = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    directions = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    order_count = table.Column<int>(type: "integer", nullable: false),
                    last_order_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customers", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_checks_courier_id",
                table: "checks",
                column: "courier_id");

            migrationBuilder.CreateIndex(
                name: "ix_checks_customer_id",
                table: "checks",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_checks_planned_payment_method_id",
                table: "checks",
                column: "planned_payment_method_id");

            migrationBuilder.CreateIndex(
                name: "ix_customers_phone",
                table: "customers",
                column: "phone",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_checks_customers_customer_id",
                table: "checks",
                column: "customer_id",
                principalTable: "customers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_checks_payment_methods_planned_payment_method_id",
                table: "checks",
                column: "planned_payment_method_id",
                principalTable: "payment_methods",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_checks_users_courier_id",
                table: "checks",
                column: "courier_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_checks_customers_customer_id",
                table: "checks");

            migrationBuilder.DropForeignKey(
                name: "fk_checks_payment_methods_planned_payment_method_id",
                table: "checks");

            migrationBuilder.DropForeignKey(
                name: "fk_checks_users_courier_id",
                table: "checks");

            migrationBuilder.DropTable(
                name: "customers");

            migrationBuilder.DropIndex(
                name: "ix_checks_courier_id",
                table: "checks");

            migrationBuilder.DropIndex(
                name: "ix_checks_customer_id",
                table: "checks");

            migrationBuilder.DropIndex(
                name: "ix_checks_planned_payment_method_id",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "change_for",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "courier_id",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "customer_id",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "customer_name",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "customer_phone",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "delivery_address",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "delivery_directions",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "dispatched_at",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "planned_payment_method_id",
                table: "checks");
        }
    }
}
