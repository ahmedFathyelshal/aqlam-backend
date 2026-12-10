using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AqlamAcademy.Migrators.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class AddRefundsAndLedgerImmutability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LedgerEntries_PaymentId_Account",
                schema: "Payments",
                table: "LedgerEntries");

            migrationBuilder.AddColumn<string>(
                name: "RefundReason",
                schema: "Payments",
                table: "Payments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundedAtUtc",
                schema: "Payments",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RefundedByUserId",
                schema: "Payments",
                table: "Payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsReversal",
                schema: "Payments",
                table: "LedgerEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_LedgerEntries_PaymentId_Account_IsReversal",
                schema: "Payments",
                table: "LedgerEntries",
                columns: new[] { "PaymentId", "Account", "IsReversal" },
                unique: true,
                filter: "\"PaymentId\" IS NOT NULL");

            // The ledger is append-only (story 48): the database itself refuses to change or remove a line,
            // whoever asks (application bug, script, or someone with direct access). Corrections are new lines.
            migrationBuilder.Sql(@"
                CREATE OR REPLACE FUNCTION ""Payments"".""ledger_is_append_only""() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'Ledger lines are append-only: % is not allowed. Book a correcting transaction instead.', TG_OP
                        USING ERRCODE = 'restrict_violation';
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER ""ledger_no_update_delete""
                    BEFORE UPDATE OR DELETE ON ""Payments"".""LedgerEntries""
                    FOR EACH ROW EXECUTE FUNCTION ""Payments"".""ledger_is_append_only""();

                CREATE TRIGGER ""ledger_no_truncate""
                    BEFORE TRUNCATE ON ""Payments"".""LedgerEntries""
                    FOR EACH STATEMENT EXECUTE FUNCTION ""Payments"".""ledger_is_append_only""();
            ");

            // The earlier column was added with a default of 0 to an existing fee row, which would let any age pay.
            migrationBuilder.Sql(@"UPDATE ""Payments"".""PlatformFees"" SET ""MinimumPayingAge"" = 18 WHERE ""MinimumPayingAge"" < 13;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                DROP TRIGGER IF EXISTS ""ledger_no_truncate"" ON ""Payments"".""LedgerEntries"";
                DROP TRIGGER IF EXISTS ""ledger_no_update_delete"" ON ""Payments"".""LedgerEntries"";
                DROP FUNCTION IF EXISTS ""Payments"".""ledger_is_append_only""();
            ");

            migrationBuilder.DropIndex(
                name: "IX_LedgerEntries_PaymentId_Account_IsReversal",
                schema: "Payments",
                table: "LedgerEntries");

            migrationBuilder.DropColumn(
                name: "RefundReason",
                schema: "Payments",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "RefundedAtUtc",
                schema: "Payments",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "RefundedByUserId",
                schema: "Payments",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "IsReversal",
                schema: "Payments",
                table: "LedgerEntries");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerEntries_PaymentId_Account",
                schema: "Payments",
                table: "LedgerEntries",
                columns: new[] { "PaymentId", "Account" },
                unique: true,
                filter: "\"PaymentId\" IS NOT NULL");
        }
    }
}
