using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001100_FinanceAuthority")]
public sealed class FinanceAuthorityMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 ALTER TABLE sales_drawer_operation DROP CONSTRAINT sales_drawer_operation_kind_check;
 ALTER TABLE sales_drawer_operation ADD CONSTRAINT sales_drawer_operation_kind_check CHECK(kind IN ('CashIn','CashOut','Drop','Expense'));
 CREATE TABLE erp_finance_approval(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,action text NOT NULL CHECK(action IN ('ar_originate','mixed_reversal')),
 requester_id uuid NOT NULL,approved_by uuid NOT NULL,approved_session_id uuid NOT NULL,
 digest text NOT NULL CHECK(digest ~ '^[0-9A-Fa-f]{64}$'),expires_at timestamptz NOT NULL,consumed_at timestamptz,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,approval_id),FOREIGN KEY(branch_id,requester_id) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(approved_session_id,approved_by) REFERENCES sessions("Id","ActorId"),
 CHECK(requester_id<>approved_by),CHECK(expires_at>created_at),CHECK(consumed_at IS NULL OR consumed_at BETWEEN created_at AND expires_at));
 CREATE FUNCTION erp_guard_finance_approval() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Financial approval immutable'; END IF;
 IF OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR (to_jsonb(NEW)-'consumed_at')<>(to_jsonb(OLD)-'consumed_at') THEN RAISE EXCEPTION 'Financial approval must be consumed exactly once'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_finance_approval_guard BEFORE UPDATE OR DELETE ON erp_finance_approval FOR EACH ROW EXECUTE FUNCTION erp_guard_finance_approval();
 CREATE TRIGGER erp_finance_approval_no_truncate BEFORE TRUNCATE ON erp_finance_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 ALTER TABLE sales_tender ADD UNIQUE(branch_id,sale_id,tender_id);
 CREATE TABLE sales_tender_reversal_evidence(
 branch_id uuid NOT NULL,evidence_id uuid NOT NULL,approval_id uuid NOT NULL,sale_id uuid NOT NULL,tender_id uuid NOT NULL,original_journal_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('Cash','ManualClearing')),amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
 cash_exchange_id uuid,external_reference text,actor_id uuid NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,evidence_id),UNIQUE(branch_id,tender_id),UNIQUE(branch_id,original_journal_id),
 FOREIGN KEY(branch_id,sale_id,tender_id) REFERENCES sales_tender(branch_id,sale_id,tender_id),
 FOREIGN KEY(branch_id,original_journal_id) REFERENCES erp_journal,
 FOREIGN KEY(branch_id,approval_id) REFERENCES erp_finance_approval,
 FOREIGN KEY(branch_id,actor_id) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,cash_exchange_id) REFERENCES sales_exchange,
 CHECK((kind='Cash' AND cash_exchange_id IS NOT NULL AND external_reference IS NULL) OR (kind='ManualClearing' AND cash_exchange_id IS NULL AND external_reference IS NOT NULL AND length(trim(external_reference)) BETWEEN 1 AND 160)));
 CREATE UNIQUE INDEX sales_reversal_external_unique ON sales_tender_reversal_evidence(branch_id,upper(trim(external_reference))) WHERE kind='ManualClearing';
 CREATE FUNCTION sales_check_reversal_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT EXISTS(SELECT 1 FROM sales_tender t JOIN erp_journal j ON j.branch_id=t.branch_id AND j.journal_id=NEW.original_journal_id
 JOIN erp_finance_approval a ON a.branch_id=t.branch_id AND a.approval_id=NEW.approval_id
 WHERE t.branch_id=NEW.branch_id AND t.tender_id=NEW.tender_id AND t.sale_id=NEW.sale_id AND t.kind=NEW.kind AND t.state='Confirmed' AND t.applied_centavos=NEW.amount_centavos
 AND j.subject_id=NEW.sale_id AND j.source_event_id=t.tender_id AND j.reversal_of IS NULL
 AND j.posting_type=CASE WHEN NEW.kind='Cash' THEN 'tender_cash' ELSE 'tender_clearing' END
 AND a.action='mixed_reversal' AND a.requester_id=NEW.actor_id AND a.consumed_at IS NOT NULL)
 THEN RAISE EXCEPTION 'Reversal evidence must match original tender and consumed approval'; END IF;
 IF NEW.kind='Cash' AND NOT EXISTS(SELECT 1 FROM sales_exchange e JOIN sales_cash_movement m ON m.branch_id=e.branch_id AND m.shift_id=e.shift_id AND m.source_id=e.exchange_id
 WHERE e.branch_id=NEW.branch_id AND e.exchange_id=NEW.cash_exchange_id AND e.sale_id=NEW.sale_id AND e.kind='Refund' AND e.state='Applied' AND m.direction=-1 AND m.amount_centavos=e.applied_centavos AND m.actor_id=NEW.actor_id
 AND e.applied_centavos=(SELECT sum(amount_centavos) FROM sales_tender_reversal_evidence WHERE branch_id=NEW.branch_id AND cash_exchange_id=NEW.cash_exchange_id))
 THEN RAISE EXCEPTION 'Cash reversal evidence does not match applied refund custody'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_reversal_evidence_lineage AFTER INSERT ON sales_tender_reversal_evidence DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_check_reversal_evidence();
 CREATE TRIGGER sales_reversal_evidence_immutable BEFORE UPDATE OR DELETE ON sales_tender_reversal_evidence FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_reversal_evidence_no_truncate BEFORE TRUNCATE ON sales_tender_reversal_evidence FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE erp_credit_policy(
 branch_id uuid PRIMARY KEY REFERENCES branches("Id"),enabled boolean NOT NULL,max_customer_outstanding_centavos bigint NOT NULL CHECK(max_customer_outstanding_centavos>0),
 version bigint NOT NULL CHECK(version>=0),policy_reference text NOT NULL CHECK(length(trim(policy_reference)) BETWEEN 1 AND 200),approved_by uuid NOT NULL,approved_at timestamptz NOT NULL,
 FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"));
 CREATE TABLE erp_credit_invoice(
 branch_id uuid NOT NULL,document_id uuid NOT NULL,customer_id uuid NOT NULL,normalized_reference text NOT NULL CHECK(length(trim(normalized_reference)) BETWEEN 1 AND 160),
 approval_id uuid NOT NULL,policy_version bigint NOT NULL CHECK(policy_version>=0),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
 PRIMARY KEY(branch_id,document_id),UNIQUE(branch_id,customer_id,normalized_reference),UNIQUE(branch_id,approval_id),
 FOREIGN KEY(branch_id,document_id,customer_id) REFERENCES erp_open_document(branch_id,document_id,party_id),
 FOREIGN KEY(branch_id,approval_id) REFERENCES erp_finance_approval);
 CREATE FUNCTION erp_check_credit_invoice() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT EXISTS(SELECT 1 FROM erp_open_document d JOIN erp_credit_policy p ON p.branch_id=d.branch_id JOIN erp_finance_approval a ON a.branch_id=d.branch_id AND a.approval_id=NEW.approval_id
 WHERE d.branch_id=NEW.branch_id AND d.document_id=NEW.document_id AND d.party_id=NEW.customer_id AND d.kind='AR' AND p.enabled AND p.version=NEW.policy_version
 AND a.action='ar_originate' AND a.consumed_at IS NOT NULL
 AND (SELECT coalesce(sum(outstanding_centavos),0) FROM erp_open_document WHERE branch_id=d.branch_id AND party_id=d.party_id AND kind='AR')<=p.max_customer_outstanding_centavos)
 THEN RAISE EXCEPTION 'Credit invoice requires current approved policy and consumed approval'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER erp_credit_invoice_lineage AFTER INSERT ON erp_credit_invoice DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_credit_invoice();
 CREATE TRIGGER erp_credit_invoice_immutable BEFORE UPDATE OR DELETE ON erp_credit_invoice FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_credit_invoice_no_truncate BEFORE TRUNCATE ON erp_credit_invoice FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
