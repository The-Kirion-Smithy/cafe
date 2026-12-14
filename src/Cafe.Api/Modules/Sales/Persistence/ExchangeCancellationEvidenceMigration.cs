#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261215000200_ExchangeCancellationEvidence")]
public sealed class ExchangeCancellationEvidenceMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE sales_exchange_cancel_evidence (
          branch_id uuid NOT NULL,
          approval_id uuid NOT NULL,
          shift_id uuid NOT NULL,
          sale_id uuid NOT NULL,
          exchange_id uuid NOT NULL,
          shift_version bigint NOT NULL,
          custody_epoch bigint NOT NULL,
          certification text NOT NULL CHECK (certification IN ('NoExchangeOccurred','CashReturned')),
          evidence_reference text NOT NULL CHECK (length(trim(evidence_reference)) BETWEEN 1 AND 160),
          reason text NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY (branch_id, approval_id),
          FOREIGN KEY (branch_id, approval_id) REFERENCES sales_approval(branch_id, approval_id),
          FOREIGN KEY (branch_id, shift_id) REFERENCES sales_shift(branch_id, shift_id),
          FOREIGN KEY (branch_id, sale_id) REFERENCES sales_order(branch_id, sale_id),
          FOREIGN KEY (branch_id, exchange_id) REFERENCES sales_exchange(branch_id, exchange_id)
        );
        CREATE TRIGGER exchange_cancel_evidence_immutable BEFORE UPDATE OR DELETE ON sales_exchange_cancel_evidence
          FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER exchange_cancel_evidence_no_truncate BEFORE TRUNCATE ON sales_exchange_cancel_evidence
          FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("Restore a verified backup; retain cancellation evidence.");
}
#endif
