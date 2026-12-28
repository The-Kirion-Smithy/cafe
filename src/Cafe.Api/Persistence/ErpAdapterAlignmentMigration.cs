using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000500_ErpAdapterAlignment")]
public sealed class ErpAdapterAlignmentMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 -- Prequalification-only schema alignment: no operational ERP rows existed in prior candidate.
 CREATE TABLE erp_reservation_order (
 branch_id uuid NOT NULL REFERENCES branches("Id"), order_id uuid NOT NULL, snapshot_id uuid NOT NULL,
 confirmation_source uuid NOT NULL, state text NOT NULL CHECK(state IN ('reserved','consumed','released')),
 PRIMARY KEY(branch_id,order_id), UNIQUE(branch_id,confirmation_source));
 ALTER TABLE erp_stock_reservation DROP COLUMN recipe_snapshot;
 ALTER TABLE erp_stock_reservation ADD FOREIGN KEY(branch_id,order_id) REFERENCES erp_reservation_order;
 ALTER TABLE erp_account ALTER COLUMN classification SET DEFAULT 'unclassified';
 ALTER TABLE erp_period ALTER COLUMN version SET DEFAULT 0;
 CREATE TABLE erp_posting_map (
 branch_id uuid NOT NULL, posting_type text NOT NULL, debit_account_id uuid NOT NULL, credit_account_id uuid NOT NULL,
 policy_approved boolean NOT NULL DEFAULT false, PRIMARY KEY(branch_id,posting_type),
 FOREIGN KEY(branch_id,debit_account_id) REFERENCES erp_account, FOREIGN KEY(branch_id,credit_account_id) REFERENCES erp_account,
 CHECK(debit_account_id<>credit_account_id));
 ALTER TABLE erp_journal ADD COLUMN subject_id uuid NOT NULL, ADD COLUMN approval_id uuid NULL,
 ADD COLUMN approved_by uuid NULL, ADD COLUMN reason text NOT NULL DEFAULT '',
 ADD CHECK((approval_id IS NULL)=(approved_by IS NULL)), ADD CHECK(approved_by IS NULL OR approved_by<>actor),
 ADD CHECK(reversal_of IS NULL OR approval_id IS NOT NULL);
 CREATE UNIQUE INDEX erp_single_journal_approval ON erp_journal(branch_id,approval_id) WHERE approval_id IS NOT NULL;
 ALTER TABLE erp_stock_movement ADD COLUMN subject_id uuid NOT NULL, ADD COLUMN journal_id uuid NULL,
 ADD COLUMN approval_id uuid NULL, ADD COLUMN approved_by uuid NULL,
 ADD FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
 ADD CHECK(effect_kind IN ('receive','reserve','consume','release','return')),
 ADD CHECK((effect_kind='return')=(original_movement_id IS NOT NULL)),
 ADD CHECK((approval_id IS NULL)=(approved_by IS NULL)), ADD CHECK(approved_by IS NULL OR approved_by<>actor),
 ADD CHECK(effect_kind<>'return' OR approval_id IS NOT NULL);
 CREATE UNIQUE INDEX erp_single_stock_return ON erp_stock_movement(branch_id,original_movement_id) WHERE effect_kind='return';
 CREATE UNIQUE INDEX erp_single_return_approval ON erp_stock_movement(branch_id,approval_id) WHERE approval_id IS NOT NULL;
 CREATE FUNCTION erp_guard_full_reversal() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.reversal_of IS NOT NULL THEN
  IF NOT EXISTS (SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.journal_id=NEW.reversal_of AND j.subject_id=NEW.subject_id AND j.reversal_of IS NULL)
   THEN RAISE EXCEPTION 'Invalid original journal'; END IF;
  IF EXISTS (
   WITH original AS (SELECT account_id,sum(debit_centavos) d,sum(credit_centavos) c FROM erp_journal_line WHERE branch_id=NEW.branch_id AND journal_id=NEW.reversal_of GROUP BY account_id),
   reversal AS (SELECT account_id,sum(debit_centavos) d,sum(credit_centavos) c FROM erp_journal_line WHERE branch_id=NEW.branch_id AND journal_id=NEW.journal_id GROUP BY account_id)
   SELECT 1 FROM original o FULL OUTER JOIN reversal r USING(account_id) WHERE o.d IS DISTINCT FROM r.c OR o.c IS DISTINCT FROM r.d
  ) THEN RAISE EXCEPTION 'Reversal must exactly reverse original account amounts'; END IF;
 END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER erp_full_reversal AFTER INSERT ON erp_journal DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_guard_full_reversal();
 CREATE TRIGGER erp_receipt_no_truncate BEFORE TRUNCATE ON erp_operation_receipt FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_receipt_immutable BEFORE UPDATE OR DELETE ON mutation_receipts FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_receipt_no_truncate BEFORE TRUNCATE ON mutation_receipts FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified backup.");
}
