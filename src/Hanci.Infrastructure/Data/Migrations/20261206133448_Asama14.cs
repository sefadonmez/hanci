using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hanci.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Asama14 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "approved_at",
                table: "terminals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "key_hash",
                table: "terminals",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_terminals_key_hash",
                table: "terminals",
                column: "key_hash",
                unique: true,
                filter: "key_hash IS NOT NULL");

            // 1.4 öncesinden kalan cihazlar zaten kullanılıyordu: onaylı sayılır (anahtarlarını ilk bağlantıda alırlar)
            migrationBuilder.Sql("UPDATE terminals SET approved_at = now() WHERE deleted_at IS NULL;");

            // Eski sürümler Caller ID anahtarını ayar kaydıyla birlikte işlem kaydına açık yazıyordu: gizle
            migrationBuilder.Sql("""
                UPDATE audit_logs SET details_json = jsonb_set(details_json, '{CallerId.Key}', '"gizlendi"'::jsonb)
                WHERE action = 'Settings.Saved' AND jsonb_typeof(details_json) = 'object'
                  AND details_json ? 'CallerId.Key' AND coalesce(details_json->>'CallerId.Key', '') <> '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_terminals_key_hash",
                table: "terminals");

            migrationBuilder.DropColumn(
                name: "approved_at",
                table: "terminals");

            migrationBuilder.DropColumn(
                name: "key_hash",
                table: "terminals");
        }
    }
}
