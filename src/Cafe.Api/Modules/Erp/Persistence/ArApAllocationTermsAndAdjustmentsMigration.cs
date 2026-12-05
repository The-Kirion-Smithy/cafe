#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Erp;

[DbContext(typeof(CafeDbContext))]
[Migration("20261204002800_ArApAllocationTermsAndAdjustments")]
public sealed class ArApAllocationTermsAndAdjustmentsMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- R04-D24: Customer & supplier advances / unapplied balances and subsequent applications
        CREATE TABLE erp_party_advance (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          advance_id uuid NOT NULL,
          party_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('AP','AR')),
          original_centavos bigint NOT NULL CHECK(original_centavos > 0),
          remaining_centavos bigint NOT NULL CHECK(remaining_centavos >= 0 AND remaining_centavos <= original_centavos),
          version bigint NOT NULL DEFAULT 0 CHECK(version >= 0),
          settlement_account_id uuid NOT NULL,
          advance_account_id uuid NOT NULL CHECK(advance_account_id <> settlement_account_id),
          journal_id uuid NOT NULL,
          business_date date NOT NULL,
          reference text NOT NULL CHECK(length(trim(reference)) BETWEEN 1 AND 128),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          actor uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, advance_id),
          UNIQUE(branch_id, source_id),
          UNIQUE(branch_id, journal_id),
          FOREIGN KEY(branch_id, party_id) REFERENCES erp_party(branch_id, party_id),
          FOREIGN KEY(branch_id, settlement_account_id) REFERENCES erp_account(branch_id, account_id),
          FOREIGN KEY(branch_id, advance_account_id) REFERENCES erp_account(branch_id, account_id),
          FOREIGN KEY(branch_id, journal_id) REFERENCES erp_journal(branch_id, journal_id)
        );
        CREATE TRIGGER erp_party_advance_no_delete BEFORE DELETE ON erp_party_advance FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_party_advance_no_truncate BEFORE TRUNCATE ON erp_party_advance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_advance_application (
          branch_id uuid NOT NULL,
          application_id uuid NOT NULL,
          advance_id uuid NOT NULL,
          document_id uuid NOT NULL,
          party_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('AP','AR')),
          amount_centavos bigint NOT NULL CHECK(amount_centavos > 0),
          journal_id uuid NOT NULL,
          business_date date NOT NULL,
          actor uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, application_id),
          UNIQUE(branch_id, source_id),
          UNIQUE(branch_id, journal_id),
          FOREIGN KEY(branch_id, advance_id) REFERENCES erp_party_advance(branch_id, advance_id),
          FOREIGN KEY(branch_id, document_id, party_id, kind) REFERENCES erp_open_document(branch_id, document_id, party_id, kind),
          FOREIGN KEY(branch_id, journal_id) REFERENCES erp_journal(branch_id, journal_id)
        );
        CREATE TRIGGER erp_advance_application_immutable BEFORE UPDATE OR DELETE ON erp_advance_application FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_advance_application_no_truncate BEFORE TRUNCATE ON erp_advance_application FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE OR REPLACE FUNCTION erp_check_advance_totals() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE adv erp_party_advance%ROWTYPE; applied numeric;
        BEGIN
          SELECT * INTO STRICT adv FROM erp_party_advance WHERE branch_id=NEW.branch_id AND advance_id=NEW.advance_id;
          SELECT coalesce(sum(amount_centavos),0) INTO applied FROM erp_advance_application WHERE branch_id=adv.branch_id AND advance_id=adv.advance_id;
          IF adv.original_centavos - adv.remaining_centavos <> applied THEN
            RAISE EXCEPTION 'Party advance application totals mismatch';
          END IF;
          RETURN NULL;
        END; $$;
        CREATE CONSTRAINT TRIGGER erp_advance_totals AFTER INSERT OR UPDATE ON erp_party_advance DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_advance_totals();
        CREATE CONSTRAINT TRIGGER erp_advance_app_totals AFTER INSERT ON erp_advance_application DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_advance_totals();

        -- R04-D25: Customer & supplier credit terms, payment terms, grace periods & independent overdue exceptions
        CREATE TABLE erp_party_credit_terms (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          revision_id uuid NOT NULL,
          party_id uuid NOT NULL,
          prior_revision_id uuid NULL,
          role text NOT NULL CHECK(role IN ('Customer','Supplier')),
          credit_limit_centavos bigint NOT NULL CHECK(credit_limit_centavos >= 0),
          payment_terms_days integer NOT NULL CHECK(payment_terms_days BETWEEN 0 AND 365),
          grace_period_days integer NOT NULL CHECK(grace_period_days BETWEEN 0 AND 90),
          block_on_overdue boolean NOT NULL DEFAULT true,
          enabled boolean NOT NULL DEFAULT true,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,
          actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, revision_id),
          UNIQUE(branch_id, source_id),
          UNIQUE(branch_id, party_id, role, revision_id),
          FOREIGN KEY(branch_id, party_id) REFERENCES erp_party(branch_id, party_id),
          FOREIGN KEY(branch_id, party_id, role, prior_revision_id) REFERENCES erp_party_credit_terms(branch_id, party_id, role, revision_id)
        );
        CREATE UNIQUE INDEX erp_party_credit_terms_successor ON erp_party_credit_terms(branch_id, party_id, role, prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_party_credit_terms_immutable BEFORE UPDATE OR DELETE ON erp_party_credit_terms FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_party_credit_terms_no_truncate BEFORE TRUNCATE ON erp_party_credit_terms FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_overdue_exception_approval (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          exception_id uuid NOT NULL,
          party_id uuid NOT NULL,
          document_id uuid NOT NULL,
          requested_by uuid NOT NULL,
          approved_by uuid NOT NULL CHECK(approved_by <> requested_by),
          max_amount_centavos bigint NOT NULL CHECK(max_amount_centavos > 0),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, exception_id),
          UNIQUE(branch_id, document_id),
          UNIQUE(branch_id, source_id),
          FOREIGN KEY(branch_id, party_id) REFERENCES erp_party(branch_id, party_id),
          FOREIGN KEY(branch_id, requested_by) REFERENCES branch_members("BranchId", "ActorId"),
          FOREIGN KEY(branch_id, approved_by) REFERENCES branch_members("BranchId", "ActorId")
        );
        CREATE TRIGGER erp_overdue_exception_approval_immutable BEFORE UPDATE OR DELETE ON erp_overdue_exception_approval FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_overdue_exception_approval_no_truncate BEFORE TRUNCATE ON erp_overdue_exception_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_overdue_exception_use (
          branch_id uuid NOT NULL,
          exception_id uuid NOT NULL,
          document_id uuid NOT NULL,
          actor uuid NOT NULL,
          used_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, exception_id),
          UNIQUE(branch_id, document_id),
          FOREIGN KEY(branch_id, exception_id) REFERENCES erp_overdue_exception_approval(branch_id, exception_id),
          FOREIGN KEY(branch_id, document_id) REFERENCES erp_open_document(branch_id, document_id)
        );
        CREATE TRIGGER erp_overdue_exception_use_immutable BEFORE UPDATE OR DELETE ON erp_overdue_exception_use FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_overdue_exception_use_no_truncate BEFORE TRUNCATE ON erp_overdue_exception_use FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        -- R04-D26: Controlled financial adjustments (bad-debt write-offs, supplier credit notes, negotiated settlements, balance corrections)
        CREATE TABLE erp_balance_adjustment_request (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          adjustment_id uuid NOT NULL,
          document_id uuid NOT NULL,
          party_id uuid NOT NULL,
          document_kind text NOT NULL CHECK(document_kind IN ('AP','AR')),
          adjustment_kind text NOT NULL CHECK(adjustment_kind IN ('BadDebtWriteOff','SupplierCreditNote','NegotiatedSettlement','BalanceCorrection')),
          amount_centavos bigint NOT NULL CHECK(amount_centavos > 0),
          offset_account_id uuid NOT NULL,
          business_date date NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          requested_by uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, adjustment_id),
          UNIQUE(branch_id, source_id),
          CHECK((adjustment_kind <> 'BadDebtWriteOff' OR document_kind = 'AR')
            AND (adjustment_kind <> 'SupplierCreditNote' OR document_kind = 'AP')),
          FOREIGN KEY(branch_id, document_id, party_id, document_kind) REFERENCES erp_open_document(branch_id, document_id, party_id, kind),
          FOREIGN KEY(branch_id, offset_account_id) REFERENCES erp_account(branch_id, account_id),
          FOREIGN KEY(branch_id, requested_by) REFERENCES branch_members("BranchId", "ActorId")
        );
        CREATE TRIGGER erp_balance_adjustment_req_immutable BEFORE UPDATE OR DELETE ON erp_balance_adjustment_request FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_balance_adjustment_req_no_truncate BEFORE TRUNCATE ON erp_balance_adjustment_request FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_balance_adjustment_decision (
          branch_id uuid NOT NULL,
          adjustment_id uuid NOT NULL,
          approved boolean NOT NULL,
          journal_id uuid NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          approved_by uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, adjustment_id),
          UNIQUE(branch_id, source_id),
          CHECK((approved AND journal_id IS NOT NULL) OR (NOT approved AND journal_id IS NULL)),
          FOREIGN KEY(branch_id, adjustment_id) REFERENCES erp_balance_adjustment_request(branch_id, adjustment_id),
          FOREIGN KEY(branch_id, journal_id) REFERENCES erp_journal(branch_id, journal_id),
          FOREIGN KEY(branch_id, approved_by) REFERENCES branch_members("BranchId", "ActorId")
        );
        CREATE UNIQUE INDEX erp_balance_adjustment_dec_journal ON erp_balance_adjustment_decision(branch_id, journal_id) WHERE journal_id IS NOT NULL;
        CREATE TRIGGER erp_balance_adjustment_dec_immutable BEFORE UPDATE OR DELETE ON erp_balance_adjustment_decision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_balance_adjustment_dec_no_truncate BEFORE TRUNCATE ON erp_balance_adjustment_decision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE OR REPLACE FUNCTION erp_guard_adjustment_decision() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE req_actor uuid;
        BEGIN
          SELECT requested_by INTO STRICT req_actor FROM erp_balance_adjustment_request
            WHERE branch_id=NEW.branch_id AND adjustment_id=NEW.adjustment_id;
          IF req_actor = NEW.approved_by THEN
            RAISE EXCEPTION 'Independent approver required for balance adjustment';
          END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER erp_balance_adjustment_dual_custody BEFORE INSERT ON erp_balance_adjustment_decision FOR EACH ROW EXECUTE FUNCTION erp_guard_adjustment_decision();

        -- Extend open document total invariant to verify allocations + advance applications + approved adjustments
        CREATE OR REPLACE FUNCTION erp_check_document_totals() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE d erp_open_document%ROWTYPE; a numeric; adv numeric; adj numeric;
        BEGIN
          SELECT * INTO STRICT d FROM erp_open_document WHERE branch_id=NEW.branch_id AND document_id=NEW.document_id;
          SELECT coalesce(sum(amount_centavos),0) INTO a FROM erp_settlement_allocation WHERE branch_id=d.branch_id AND document_id=d.document_id;
          SELECT coalesce(sum(amount_centavos),0) INTO adv FROM erp_advance_application WHERE branch_id=d.branch_id AND document_id=d.document_id;
          SELECT coalesce(sum(r.amount_centavos),0) INTO adj
            FROM erp_balance_adjustment_request r
            JOIN erp_balance_adjustment_decision dec ON dec.branch_id=r.branch_id AND dec.adjustment_id=r.adjustment_id AND dec.approved
            WHERE r.branch_id=d.branch_id AND r.document_id=d.document_id;
          IF d.principal_centavos - d.outstanding_centavos <> a + adv + adj THEN
            RAISE EXCEPTION 'Document allocation totals mismatch';
          END IF;
          IF d.kind='AP'
             AND NOT EXISTS(SELECT 1 FROM erp_supplier_invoice i JOIN erp_receiving_report rr ON rr.branch_id=i.branch_id AND rr.receipt_id=i.receipt_id AND rr.supplier_id=i.supplier_id WHERE i.branch_id=d.branch_id AND i.invoice_id=d.document_id AND i.supplier_id=d.party_id AND rr.cost_centavos=d.principal_centavos)
             AND NOT EXISTS(SELECT 1 FROM erp_direct_purchase dp WHERE dp.branch_id=d.branch_id AND dp.ap_document_id=d.document_id AND dp.supplier_id=d.party_id AND dp.cost_centavos=d.principal_centavos)
             AND NOT EXISTS(SELECT 1 FROM erp_three_way_match tw JOIN erp_receiving_report rr ON rr.branch_id=tw.branch_id AND rr.receipt_id=tw.receipt_id WHERE tw.branch_id=d.branch_id AND tw.invoice_id=d.document_id AND rr.supplier_id=d.party_id AND tw.invoice_amount_centavos=d.principal_centavos AND (NOT tw.exceeded_tolerance OR tw.approval_id IS NOT NULL))
          THEN RAISE EXCEPTION 'AP must match accepted RR, direct purchase or verified three-way match'; END IF;
          RETURN NULL;
        END; $$;
        CREATE CONSTRAINT TRIGGER erp_doc_advance_totals AFTER INSERT ON erp_advance_application DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_document_totals();
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        LOCK TABLE erp_balance_adjustment_decision, erp_balance_adjustment_request, erp_overdue_exception_use,
          erp_overdue_exception_approval, erp_party_credit_terms, erp_advance_application, erp_party_advance IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_party_advance) OR EXISTS(SELECT 1 FROM erp_party_credit_terms)
             OR EXISTS(SELECT 1 FROM erp_overdue_exception_approval) OR EXISTS(SELECT 1 FROM erp_balance_adjustment_request) THEN
            RAISE EXCEPTION 'AP/AR allocation, credit terms, and balance adjustment history must be preserved';
          END IF;
        END $$;
        DROP TABLE erp_balance_adjustment_decision, erp_balance_adjustment_request, erp_overdue_exception_use,
          erp_overdue_exception_approval, erp_party_credit_terms, erp_advance_application, erp_party_advance;
        DROP FUNCTION IF EXISTS erp_guard_adjustment_decision();
        DROP FUNCTION IF EXISTS erp_check_advance_totals();
        """);
}
#endif
