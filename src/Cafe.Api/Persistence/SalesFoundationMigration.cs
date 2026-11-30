using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000400_SalesFoundation")]
public sealed class SalesFoundationMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 CREATE TABLE sales_shift (
 branch_id uuid NOT NULL REFERENCES branches("Id"), shift_id uuid NOT NULL, drawer_id uuid NOT NULL,
 terminal_id uuid NOT NULL, cashier_id uuid NOT NULL, business_date date NOT NULL, opened_at timestamptz NOT NULL,
 version bigint NOT NULL CHECK(version>=0), custody_epoch bigint NOT NULL CHECK(custody_epoch>0), state text NOT NULL CHECK(state IN ('Open','Counted','Closed')),
 opening_centavos bigint NOT NULL CHECK(opening_centavos>=0), PRIMARY KEY(branch_id,shift_id),
 FOREIGN KEY(branch_id,cashier_id) REFERENCES branch_members("BranchId","ActorId"), UNIQUE(branch_id,drawer_id,custody_epoch));
 CREATE UNIQUE INDEX sales_one_active_drawer ON sales_shift(branch_id,drawer_id) WHERE state<>'Closed';
 CREATE TABLE sales_cash_movement (
 branch_id uuid NOT NULL, movement_id uuid NOT NULL, shift_id uuid NOT NULL, source_id uuid NOT NULL,
 actor_id uuid NOT NULL, movement_type text NOT NULL, amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
 direction smallint NOT NULL CHECK(direction IN (-1,1)), reason text NOT NULL, occurred_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,movement_id), UNIQUE(branch_id,source_id), FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift);
 CREATE TABLE sales_count (
 branch_id uuid NOT NULL, shift_id uuid NOT NULL, count_version bigint NOT NULL,
 actor_id uuid NOT NULL, actual_centavos bigint NOT NULL CHECK(actual_centavos>=0), expected_centavos bigint NOT NULL,
 occurred_at timestamptz NOT NULL, PRIMARY KEY(branch_id,shift_id,count_version), FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift);
 CREATE TABLE sales_close (
 branch_id uuid NOT NULL, shift_id uuid NOT NULL, count_version bigint NOT NULL, closed_at timestamptz NOT NULL,
 approved_by uuid NULL, PRIMARY KEY(branch_id,shift_id), FOREIGN KEY(branch_id,shift_id,count_version) REFERENCES sales_count);
 CREATE TABLE sales_order (
 branch_id uuid NOT NULL, sale_id uuid NOT NULL, shift_id uuid NOT NULL, state text NOT NULL,
 version bigint NOT NULL CHECK(version>=0), bill_snapshot jsonb NOT NULL, confirmed_at timestamptz NULL,
 PRIMARY KEY(branch_id,sale_id), FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift);
 CREATE TABLE sales_tender (
 branch_id uuid NOT NULL, tender_id uuid NOT NULL, sale_id uuid NOT NULL, kind text NOT NULL,
 state text NOT NULL, applied_centavos bigint NOT NULL CHECK(applied_centavos>0), received_centavos bigint NOT NULL CHECK(received_centavos>=applied_centavos),
 channel text NULL, evidence_reference text NULL, confirmer_id uuid NULL,
 PRIMARY KEY(branch_id,tender_id), FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order,
 CHECK((channel IS NULL)=(evidence_reference IS NULL)));
 CREATE UNIQUE INDEX sales_unique_evidence ON sales_tender(branch_id,channel,evidence_reference) WHERE evidence_reference IS NOT NULL;
 CREATE TABLE sales_reversal (
 branch_id uuid NOT NULL, reversal_id uuid NOT NULL, original_tender_id uuid NOT NULL, amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
 actor_id uuid NOT NULL, approved_by uuid NOT NULL, approval_id uuid NOT NULL, reason text NOT NULL,
 PRIMARY KEY(branch_id,reversal_id,original_tender_id), UNIQUE(branch_id,original_tender_id), UNIQUE(branch_id,approval_id,original_tender_id),
 FOREIGN KEY(branch_id,original_tender_id) REFERENCES sales_tender, CHECK(actor_id<>approved_by));
 ALTER TABLE outbox ADD UNIQUE ("BranchId","Id");
 CREATE TABLE sales_ticket (
 branch_id uuid NOT NULL, sale_id uuid NOT NULL, outbox_id uuid NOT NULL UNIQUE, delivered_at timestamptz NULL,
 PRIMARY KEY(branch_id,sale_id), FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order,
 FOREIGN KEY(branch_id,outbox_id) REFERENCES outbox("BranchId","Id"));
 CREATE TRIGGER sales_cash_immutable BEFORE UPDATE OR DELETE ON sales_cash_movement FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_count_immutable BEFORE UPDATE OR DELETE ON sales_count FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_close_immutable BEFORE UPDATE OR DELETE ON sales_close FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_reversal_immutable BEFORE UPDATE OR DELETE ON sales_reversal FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified backup.");
}
