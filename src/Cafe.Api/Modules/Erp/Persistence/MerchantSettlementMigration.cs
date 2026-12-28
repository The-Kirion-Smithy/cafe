#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002300_MerchantSettlement")]
public sealed class MerchantSettlementMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_merchant_settlement_policy (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          channel text NOT NULL CHECK(channel IN ('GCASH','MAYA','CARD','BANK')),
          clearing_account_id uuid NOT NULL,settlement_account_id uuid NOT NULL,fee_expense_account_id uuid NOT NULL,
          settlement_delay_days integer NOT NULL CHECK(settlement_delay_days BETWEEN 0 AND 30),
          fee_basis_points integer NOT NULL CHECK(fee_basis_points BETWEEN 0 AND 10000),
          fixed_fee_centavos bigint NOT NULL CHECK(fixed_fee_centavos >= 0),
          fee_rounding_mode text NOT NULL CHECK(fee_rounding_mode IN ('HALF_UP','FLOOR','CEILING')),
          variance_tolerance_centavos bigint NOT NULL CHECK(variance_tolerance_centavos >= 0),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,channel,revision_id),
          CHECK(clearing_account_id<>settlement_account_id AND clearing_account_id<>fee_expense_account_id AND settlement_account_id<>fee_expense_account_id),
          FOREIGN KEY(branch_id,clearing_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,settlement_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,fee_expense_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,channel,prior_revision_id) REFERENCES erp_merchant_settlement_policy(branch_id,channel,revision_id));
        CREATE UNIQUE INDEX erp_merchant_settlement_policy_successor ON erp_merchant_settlement_policy(branch_id,channel,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_merchant_settlement_policy_immutable BEFORE UPDATE OR DELETE ON erp_merchant_settlement_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_merchant_settlement_policy_no_truncate BEFORE TRUNCATE ON erp_merchant_settlement_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_merchant_settlement_batch (
          branch_id uuid NOT NULL,batch_id uuid NOT NULL,
          channel text NOT NULL CHECK(channel IN ('GCASH','MAYA','CARD','BANK')),
          policy_revision_id uuid NOT NULL,
          statement_reference text NOT NULL CHECK(length(trim(statement_reference)) BETWEEN 1 AND 128),
          deposit_date date NOT NULL,
          gross_centavos bigint NOT NULL CHECK(gross_centavos > 0),
          expected_fee_centavos bigint NOT NULL CHECK(expected_fee_centavos >= 0),
          expected_net_centavos bigint NOT NULL CHECK(expected_net_centavos > 0 AND gross_centavos - expected_fee_centavos = expected_net_centavos),
          actual_deposit_centavos bigint NOT NULL CHECK(actual_deposit_centavos > 0),
          actual_fee_centavos bigint NOT NULL CHECK(actual_fee_centavos >= 0),
          variance_centavos bigint NOT NULL CHECK(variance_centavos = actual_deposit_centavos - expected_net_centavos),
          state text NOT NULL CHECK(state IN ('PendingReview','DiscrepancyReview','Posted','Rejected')),
          discrepancy_reason text NULL CHECK(discrepancy_reason IS NULL OR length(trim(discrepancy_reason)) BETWEEN 1 AND 500),
          prepared_by uuid NOT NULL,source_id uuid NOT NULL,
          approved_by uuid NULL CHECK(approved_by IS NULL OR approved_by <> prepared_by),
          approval_source_id uuid NULL,journal_id uuid NULL,
          decision_reason text NULL CHECK(decision_reason IS NULL OR length(trim(decision_reason)) BETWEEN 1 AND 500),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),decided_at timestamptz NULL,
          PRIMARY KEY(branch_id,batch_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,channel,policy_revision_id) REFERENCES erp_merchant_settlement_policy(branch_id,channel,revision_id),
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE UNIQUE INDEX erp_merchant_settlement_batch_ref_active ON erp_merchant_settlement_batch(branch_id,channel,statement_reference) WHERE state <> 'Rejected';

        CREATE TABLE erp_merchant_settlement_item (
          branch_id uuid NOT NULL,batch_id uuid NOT NULL,tender_id uuid NOT NULL,original_journal_id uuid NOT NULL,
          tender_business_date date NOT NULL,expected_settlement_date date NOT NULL,
          gross_centavos bigint NOT NULL CHECK(gross_centavos > 0),
          expected_fee_centavos bigint NOT NULL CHECK(expected_fee_centavos >= 0),
          expected_net_centavos bigint NOT NULL CHECK(expected_net_centavos > 0 AND gross_centavos - expected_fee_centavos = expected_net_centavos),
          PRIMARY KEY(branch_id,batch_id,tender_id),
          FOREIGN KEY(branch_id,batch_id) REFERENCES erp_merchant_settlement_batch(branch_id,batch_id),
          FOREIGN KEY(branch_id,original_journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE TRIGGER erp_merchant_settlement_item_immutable BEFORE UPDATE OR DELETE ON erp_merchant_settlement_item FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_merchant_settlement_item_no_truncate BEFORE TRUNCATE ON erp_merchant_settlement_item FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_merchant_settled_tender (
          branch_id uuid NOT NULL,tender_id uuid NOT NULL,batch_id uuid NOT NULL,journal_id uuid NOT NULL,
          settled_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,tender_id),
          FOREIGN KEY(branch_id,batch_id,tender_id) REFERENCES erp_merchant_settlement_item(branch_id,batch_id,tender_id),
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE TRIGGER erp_merchant_settled_tender_immutable BEFORE UPDATE OR DELETE ON erp_merchant_settled_tender FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_merchant_settled_tender_no_truncate BEFORE TRUNCATE ON erp_merchant_settled_tender FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE FUNCTION erp_guard_merchant_settlement_batch() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Merchant settlement batches are immutable'; END IF;
          IF TG_OP = 'UPDATE' THEN
            IF OLD.state IN ('Posted','Rejected') THEN RAISE EXCEPTION 'Decided merchant settlement batch is immutable'; END IF;
            IF NEW.channel<>OLD.channel OR NEW.policy_revision_id<>OLD.policy_revision_id OR NEW.statement_reference<>OLD.statement_reference
               OR NEW.deposit_date<>OLD.deposit_date OR NEW.gross_centavos<>OLD.gross_centavos
               OR NEW.expected_fee_centavos<>OLD.expected_fee_centavos OR NEW.expected_net_centavos<>OLD.expected_net_centavos
               OR NEW.actual_deposit_centavos<>OLD.actual_deposit_centavos OR NEW.actual_fee_centavos<>OLD.actual_fee_centavos
               OR NEW.variance_centavos<>OLD.variance_centavos OR NEW.prepared_by<>OLD.prepared_by OR NEW.source_id<>OLD.source_id THEN
              RAISE EXCEPTION 'Merchant settlement batch financials are immutable';
            END IF;
          END IF;
          IF NEW.state = 'Posted' THEN
            IF NEW.approved_by IS NULL OR NEW.approved_by = NEW.prepared_by OR NEW.journal_id IS NULL OR NEW.decided_at IS NULL THEN
              RAISE EXCEPTION 'Posted merchant settlement requires independent approval and journal';
            END IF;
            IF NEW.actual_deposit_centavos + NEW.actual_fee_centavos <> NEW.gross_centavos THEN
              RAISE EXCEPTION 'Unexplained merchant settlement clearing variance cannot auto-post';
            END IF;
          ELSIF NEW.state = 'Rejected' THEN
            IF NEW.approved_by IS NULL OR NEW.approved_by = NEW.prepared_by OR NEW.journal_id IS NOT NULL OR NEW.decided_at IS NULL THEN
              RAISE EXCEPTION 'Rejected merchant settlement requires independent decision without journal';
            END IF;
          ELSE
            IF NEW.approved_by IS NOT NULL OR NEW.journal_id IS NOT NULL OR NEW.decided_at IS NOT NULL THEN
              RAISE EXCEPTION 'Pending merchant settlement cannot carry decision or journal';
            END IF;
          END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER erp_merchant_settlement_batch_guard BEFORE INSERT OR UPDATE OR DELETE ON erp_merchant_settlement_batch FOR EACH ROW EXECUTE FUNCTION erp_guard_merchant_settlement_batch();
        CREATE TRIGGER erp_merchant_settlement_batch_no_truncate BEFORE TRUNCATE ON erp_merchant_settlement_batch FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_merchant_settled_tender,erp_merchant_settlement_item,erp_merchant_settlement_batch,erp_merchant_settlement_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_merchant_settlement_policy) OR EXISTS(SELECT 1 FROM erp_merchant_settlement_batch) THEN
            RAISE EXCEPTION 'Merchant settlement history must be preserved';
          END IF;
        END $$;
        DROP TABLE erp_merchant_settled_tender,erp_merchant_settlement_item,erp_merchant_settlement_batch,erp_merchant_settlement_policy;
        DROP FUNCTION erp_guard_merchant_settlement_batch();
        """);
}
#endif
