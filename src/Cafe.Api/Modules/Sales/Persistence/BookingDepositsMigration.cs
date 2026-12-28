#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001200_BookingDeposits")]
public sealed class BookingDepositsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_booking_deposit (
          branch_id uuid NOT NULL,deposit_id uuid NOT NULL,booking_id uuid NOT NULL,
          amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
          method text NOT NULL CHECK(length(trim(method)) BETWEEN 1 AND 64),
          evidence_reference text NOT NULL CHECK(length(evidence_reference) BETWEEN 1 AND 160),
          business_date date NOT NULL,journal_id uuid NOT NULL,source_id uuid NOT NULL,
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,deposit_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),UNIQUE(branch_id,evidence_reference),
          FOREIGN KEY(branch_id,booking_id) REFERENCES sales_booking,
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
          FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TABLE sales_booking_deposit_disposition (
          branch_id uuid NOT NULL,disposition_id uuid NOT NULL,deposit_id uuid NOT NULL,booking_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('AppliedToSale','Refunded')),
          sale_id uuid NULL,approved_by uuid NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          evidence_reference text NULL CHECK(evidence_reference IS NULL OR length(evidence_reference) BETWEEN 1 AND 160),
          business_date date NOT NULL,journal_id uuid NOT NULL,source_id uuid NOT NULL,
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,disposition_id),UNIQUE(branch_id,deposit_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),
          FOREIGN KEY(branch_id,deposit_id) REFERENCES sales_booking_deposit,
          FOREIGN KEY(branch_id,booking_id) REFERENCES sales_booking,
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
          FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),
          CHECK((kind='AppliedToSale' AND sale_id IS NOT NULL) OR (kind='Refunded' AND sale_id IS NULL AND approved_by IS NOT NULL AND evidence_reference IS NOT NULL)));
        CREATE TRIGGER sales_booking_deposit_immutable BEFORE UPDATE OR DELETE ON sales_booking_deposit FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_booking_deposit_no_truncate BEFORE TRUNCATE ON sales_booking_deposit FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_booking_deposit_disp_immutable BEFORE UPDATE OR DELETE ON sales_booking_deposit_disposition FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_booking_deposit_disp_no_truncate BEFORE TRUNCATE ON sales_booking_deposit_disposition FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_booking_deposit,sales_booking_deposit_disposition IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_booking_deposit) THEN RAISE EXCEPTION 'Booking deposit history must be preserved'; END IF; END $$;
        DROP TABLE sales_booking_deposit_disposition,sales_booking_deposit;
        """);
}
#endif
