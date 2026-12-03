using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hanci.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Asama12 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "active_days",
                table: "price_lists",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "active_from",
                table: "price_lists",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "active_to",
                table: "price_lists",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "tip_amount",
                table: "payments",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ready_at",
                table: "kitchen_tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ready_by_id",
                table: "kitchen_tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "account_balance",
                table: "customers",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "consent_at",
                table: "customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "credit_limit",
                table: "customers",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "loyalty_points",
                table: "customers",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "customers",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "call_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    line = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    check_id = table.Column<Guid>(type: "uuid", nullable: true),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handled_by_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_call_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_call_logs_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_call_logs_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_call_logs_users_handled_by_id",
                        column: x => x.handled_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "customer_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ledger = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    check_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payment_method_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_transactions", x => x.id);
                    table.ForeignKey(
                        name: "fk_customer_transactions_cash_sessions_cash_session_id",
                        column: x => x.cash_session_id,
                        principalTable: "cash_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_transactions_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_transactions_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_transactions_payment_methods_payment_method_id",
                        column: x => x.payment_method_id,
                        principalTable: "payment_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_transactions_payments_payment_id",
                        column: x => x.payment_id,
                        principalTable: "payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_transactions_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    guest_count = table.Column<int>(type: "integer", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    table_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservations", x => x.id);
                    table.CheckConstraint("ck_reservations_duration", "duration_minutes > 0");
                    table.CheckConstraint("ck_reservations_guest_count", "guest_count > 0");
                    table.ForeignKey(
                        name: "fk_reservations_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_reservations_tables_table_id",
                        column: x => x.table_id,
                        principalTable: "dining_tables",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_reservations_users_created_by_id",
                        column: x => x.created_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff_shifts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    terminal_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_shifts", x => x.id);
                    table.ForeignKey(
                        name: "fk_staff_shifts_terminals_terminal_id",
                        column: x => x.terminal_id,
                        principalTable: "terminals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_staff_shifts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_payments_tip",
                table: "payments",
                sql: "tip_amount >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_kitchen_tickets_ready_by_id",
                table: "kitchen_tickets",
                column: "ready_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_kitchen_tickets_waiting",
                table: "kitchen_tickets",
                column: "created_at",
                filter: "ready_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_call_logs_check_id",
                table: "call_logs",
                column: "check_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_logs_customer_id",
                table: "call_logs",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_logs_handled_by_id",
                table: "call_logs",
                column: "handled_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_logs_received_at",
                table: "call_logs",
                column: "received_at");

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_cash_session_id",
                table: "customer_transactions",
                column: "cash_session_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_check_id",
                table: "customer_transactions",
                column: "check_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_customer_id_created_at",
                table: "customer_transactions",
                columns: new[] { "customer_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_payment_id",
                table: "customer_transactions",
                column: "payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_payment_method_id",
                table: "customer_transactions",
                column: "payment_method_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_transactions_user_id",
                table: "customer_transactions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_at",
                table: "reservations",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_created_by_id",
                table: "reservations",
                column: "created_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_customer_id",
                table: "reservations",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_table_id",
                table: "reservations",
                column: "table_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_shifts_started_at",
                table: "staff_shifts",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_staff_shifts_terminal_id",
                table: "staff_shifts",
                column: "terminal_id");

            migrationBuilder.CreateIndex(
                name: "ux_staff_shifts_one_open_per_user",
                table: "staff_shifts",
                column: "user_id",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_kitchen_tickets_users_ready_by_id",
                table: "kitchen_tickets",
                column: "ready_by_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Yeni yetkiler: mevcut kurulumlarda ayar yetkisi olan roller (Yönetici) cari ve rezervasyonu da yönetebilsin;
            // ödeme alabilen roller (Kasiyer) rezervasyon girebilsin.
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (role_id, permission)
                SELECT role_id, 'ManageCustomerAccounts' FROM role_permissions WHERE permission = 'ManageSettings'
                ON CONFLICT DO NOTHING;
                INSERT INTO role_permissions (role_id, permission)
                SELECT DISTINCT role_id, 'ManageReservations' FROM role_permissions WHERE permission IN ('ManageSettings', 'TakePayment')
                ON CONFLICT DO NOTHING;
                """);

            // Yeni ödeme tipleri (sadece müşterisi olan hesaplarda görünür)
            migrationBuilder.Sql("""
                INSERT INTO payment_methods (id, name, kind, sort_order, is_active)
                SELECT gen_random_uuid(), 'Veresiye (Cari)', 4, 20, TRUE WHERE NOT EXISTS (SELECT 1 FROM payment_methods WHERE kind = 4);
                INSERT INTO payment_methods (id, name, kind, sort_order, is_active)
                SELECT gen_random_uuid(), 'Puan', 5, 21, TRUE WHERE NOT EXISTS (SELECT 1 FROM payment_methods WHERE kind = 5);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_kitchen_tickets_users_ready_by_id",
                table: "kitchen_tickets");

            migrationBuilder.DropTable(
                name: "call_logs");

            migrationBuilder.DropTable(
                name: "customer_transactions");

            migrationBuilder.DropTable(
                name: "reservations");

            migrationBuilder.DropTable(
                name: "staff_shifts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payments_tip",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "ix_kitchen_tickets_ready_by_id",
                table: "kitchen_tickets");

            migrationBuilder.DropIndex(
                name: "ix_kitchen_tickets_waiting",
                table: "kitchen_tickets");

            migrationBuilder.DropColumn(
                name: "active_days",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "active_from",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "active_to",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "tip_amount",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "ready_at",
                table: "kitchen_tickets");

            migrationBuilder.DropColumn(
                name: "ready_by_id",
                table: "kitchen_tickets");

            migrationBuilder.DropColumn(
                name: "account_balance",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "consent_at",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "credit_limit",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "loyalty_points",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "customers");
        }
    }
}
