#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002400_CashCustodyAndExpensePolicy")]
public sealed class CashCustodyAndExpensePolicyMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_expense_category_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,category_id uuid NOT NULL,high_risk boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),
          UNIQUE(branch_id,category_id,revision_id),
          FOREIGN KEY(branch_id,category_id) REFERENCES sales_expense_category(branch_id,category_id),
          FOREIGN KEY(branch_id,category_id,prior_revision_id) REFERENCES sales_expense_category_policy(branch_id,category_id,revision_id));
        CREATE UNIQUE INDEX expense_category_policy_successor ON sales_expense_category_policy(branch_id,category_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER expense_category_policy_immutable BEFORE UPDATE OR DELETE ON sales_expense_category_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_category_policy_no_truncate BEFORE TRUNCATE ON sales_expense_category_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        ALTER TABLE sales_daily_expense_schedule
          ADD COLUMN preauthorized boolean NOT NULL DEFAULT false,
          ADD COLUMN actor_session_id uuid NULL;

        ALTER TABLE sales_opening_float_policy
          ADD COLUMN funding_mode text NOT NULL DEFAULT 'FixedFloat' CHECK(funding_mode IN ('FixedFloat','PriorShiftTransfer','Hybrid')),
          ADD COLUMN allow_additional_funding boolean NOT NULL DEFAULT false;

        CREATE TABLE sales_shift_cash_transfer (
          branch_id uuid NOT NULL,transfer_id uuid NOT NULL,from_shift_id uuid NOT NULL,
          from_count_version bigint NOT NULL,drawer_id uuid NOT NULL,
          amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
          handed_over_by uuid NOT NULL,verified_by uuid NOT NULL CHECK(verified_by<>handed_over_by),
          evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,transfer_id),UNIQUE(branch_id,from_shift_id),
          FOREIGN KEY(branch_id,from_shift_id,from_count_version) REFERENCES sales_count,
          FOREIGN KEY(branch_id,drawer_id) REFERENCES sales_register(branch_id,drawer_id),
          FOREIGN KEY(branch_id,verified_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER shift_cash_transfer_immutable BEFORE UPDATE OR DELETE ON sales_shift_cash_transfer FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER shift_cash_transfer_no_truncate BEFORE TRUNCATE ON sales_shift_cash_transfer FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_shift_cash_transfer_acceptance (
          branch_id uuid NOT NULL,transfer_id uuid NOT NULL,shift_id uuid NOT NULL,
          accepted_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,transfer_id),UNIQUE(branch_id,shift_id),
          FOREIGN KEY(branch_id,transfer_id) REFERENCES sales_shift_cash_transfer(branch_id,transfer_id),
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift(branch_id,shift_id));
        CREATE TRIGGER shift_cash_transfer_acceptance_immutable BEFORE UPDATE OR DELETE ON sales_shift_cash_transfer_acceptance FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER shift_cash_transfer_acceptance_no_truncate BEFORE TRUNCATE ON sales_shift_cash_transfer_acceptance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_opening_additional_funding (
          branch_id uuid NOT NULL REFERENCES branches("Id"),approval_id uuid NOT NULL,
          drawer_id uuid NOT NULL,cashier_id uuid NOT NULL,
          approved_by uuid NOT NULL CHECK(approved_by<>cashier_id),
          amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),
          FOREIGN KEY(branch_id,drawer_id) REFERENCES sales_register(branch_id,drawer_id),
          FOREIGN KEY(branch_id,cashier_id) REFERENCES branch_members("BranchId","ActorId"),
          FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER opening_additional_funding_immutable BEFORE UPDATE OR DELETE ON sales_opening_additional_funding FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER opening_additional_funding_no_truncate BEFORE TRUNCATE ON sales_opening_additional_funding FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_opening_additional_funding_use (
          branch_id uuid NOT NULL,approval_id uuid NOT NULL,shift_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,shift_id),
          FOREIGN KEY(branch_id,approval_id) REFERENCES sales_opening_additional_funding(branch_id,approval_id),
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift(branch_id,shift_id));
        CREATE TRIGGER opening_additional_funding_use_immutable BEFORE UPDATE OR DELETE ON sales_opening_additional_funding_use FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER opening_additional_funding_use_no_truncate BEFORE TRUNCATE ON sales_opening_additional_funding_use FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        ALTER TABLE sales_opening_funding
          ADD COLUMN transfer_id uuid NULL,
          ADD COLUMN additional_funding_id uuid NULL,
          ADD CONSTRAINT sales_opening_funding_transfer_fk FOREIGN KEY(branch_id,transfer_id) REFERENCES sales_shift_cash_transfer(branch_id,transfer_id),
          ADD CONSTRAINT sales_opening_funding_add_fk FOREIGN KEY(branch_id,additional_funding_id) REFERENCES sales_opening_additional_funding(branch_id,approval_id);

        CREATE OR REPLACE FUNCTION sales_guard_opening_funding() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
          pol_amount bigint; pol_enabled boolean; pol_mode text; pol_allow_add boolean;
          tx_amount bigint := 0; add_amount bigint := 0; expected_total bigint;
        BEGIN
          SELECT p.amount_centavos,p.enabled,p.funding_mode,p.allow_additional_funding
          INTO pol_amount,pol_enabled,pol_mode,pol_allow_add
          FROM sales_shift sh JOIN sales_opening_float_policy p
            ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id AND p.revision_id=NEW.policy_revision_id
          WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id AND sh.drawer_id=NEW.drawer_id
            AND sh.cashier_id=NEW.actor AND sh.opening_centavos=NEW.counted_centavos
            AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id);
          IF NOT FOUND OR NOT pol_enabled THEN
            RAISE EXCEPTION 'Opening funding count, policy or custody mismatch';
          END IF;
          IF NEW.transfer_id IS NOT NULL THEN
            IF pol_mode = 'FixedFloat' THEN RAISE EXCEPTION 'Fixed float policy does not accept prior-shift transfer'; END IF;
            SELECT t.amount_centavos INTO tx_amount FROM sales_shift_cash_transfer t
            JOIN sales_shift prev ON prev.branch_id=t.branch_id AND prev.shift_id=t.from_shift_id AND prev.state='Closed'
            WHERE t.branch_id=NEW.branch_id AND t.transfer_id=NEW.transfer_id AND t.drawer_id=NEW.drawer_id;
            IF NOT FOUND THEN RAISE EXCEPTION 'Verified closed prior-shift transfer required'; END IF;
          ELSIF pol_mode = 'PriorShiftTransfer' THEN
            RAISE EXCEPTION 'Prior-shift transfer policy requires verified transfer';
          END IF;
          IF NEW.additional_funding_id IS NOT NULL THEN
            IF NOT pol_allow_add THEN RAISE EXCEPTION 'Additional opening funding not enabled by policy'; END IF;
            SELECT a.amount_centavos INTO add_amount FROM sales_opening_additional_funding a
            WHERE a.branch_id=NEW.branch_id AND a.approval_id=NEW.additional_funding_id
              AND a.drawer_id=NEW.drawer_id AND a.cashier_id=NEW.actor;
            IF NOT FOUND THEN RAISE EXCEPTION 'Independent approved additional opening funding required'; END IF;
          END IF;
          expected_total := CASE pol_mode
            WHEN 'FixedFloat' THEN pol_amount + add_amount
            WHEN 'PriorShiftTransfer' THEN tx_amount + add_amount
            ELSE (CASE WHEN NEW.transfer_id IS NOT NULL THEN tx_amount ELSE pol_amount END) + add_amount
          END;
          IF NEW.counted_centavos <> expected_total THEN
            RAISE EXCEPTION 'Opening funding count, policy or custody mismatch';
          END IF;
          RETURN NEW;
        END; $$;

        ALTER TABLE sales_closing_disposition_policy
          DROP CONSTRAINT IF EXISTS sales_closing_disposition_policy_mode_check,
          ADD CONSTRAINT sales_closing_disposition_policy_mode_check CHECK(mode IN ('FullTurnover','RetainedFloat','NextShiftTransfer','TreasuryDeposit')),
          ADD COLUMN retained_float_centavos bigint NOT NULL DEFAULT 0 CHECK(retained_float_centavos>=0);

        CREATE TABLE sales_closing_treasury_deposit (
          branch_id uuid NOT NULL,deposit_id uuid NOT NULL,shift_id uuid NOT NULL,
          count_version bigint NOT NULL,amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
          treasury_reference text NOT NULL CHECK(length(trim(treasury_reference)) BETWEEN 1 AND 160),
          verified_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,deposit_id),UNIQUE(branch_id,shift_id),
          FOREIGN KEY(branch_id,shift_id,count_version) REFERENCES sales_count,
          FOREIGN KEY(branch_id,verified_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER closing_treasury_deposit_immutable BEFORE UPDATE OR DELETE ON sales_closing_treasury_deposit FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER closing_treasury_deposit_no_truncate BEFORE TRUNCATE ON sales_closing_treasury_deposit FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discrepancy_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,
          minor_threshold_centavos bigint NOT NULL CHECK(minor_threshold_centavos>=0),
          investigation_threshold_centavos bigint NOT NULL CHECK(investigation_threshold_centavos>=minor_threshold_centavos),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),
          FOREIGN KEY(branch_id,prior_revision_id) REFERENCES sales_discrepancy_policy(branch_id,revision_id));
        CREATE UNIQUE INDEX discrepancy_policy_successor ON sales_discrepancy_policy(branch_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER discrepancy_policy_immutable BEFORE UPDATE OR DELETE ON sales_discrepancy_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER discrepancy_policy_no_truncate BEFORE TRUNCATE ON sales_discrepancy_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discrepancy_investigation (
          branch_id uuid NOT NULL,investigation_id uuid NOT NULL,shift_id uuid NOT NULL,
          count_version bigint NOT NULL,variance_centavos bigint NOT NULL CHECK(variance_centavos<>0),
          root_cause text NOT NULL CHECK(length(trim(root_cause)) BETWEEN 1 AND 160),
          findings text NOT NULL CHECK(length(trim(findings)) BETWEEN 1 AND 500),
          investigated_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,investigation_id),UNIQUE(branch_id,shift_id,count_version),
          FOREIGN KEY(branch_id,shift_id,count_version) REFERENCES sales_count,
          FOREIGN KEY(branch_id,investigated_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER discrepancy_investigation_immutable BEFORE UPDATE OR DELETE ON sales_discrepancy_investigation FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER discrepancy_investigation_no_truncate BEFORE TRUNCATE ON sales_discrepancy_investigation FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE OR REPLACE FUNCTION sales_guard_close_disposition() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
          current_revision uuid; current_enabled boolean; current_mode text; current_retained bigint;
          cnt_expected bigint; cnt_actual bigint; cnt_variance bigint;
          disc_enabled boolean; disc_inv_threshold bigint;
          drop_total bigint;
        BEGIN
          SELECT c.expected_centavos,c.actual_centavos INTO cnt_expected,cnt_actual
          FROM sales_count c WHERE c.branch_id=NEW.branch_id AND c.shift_id=NEW.shift_id AND c.count_version=NEW.count_version;
          cnt_variance := abs(cnt_actual - cnt_expected);

          SELECT dp.enabled,dp.investigation_threshold_centavos INTO disc_enabled,disc_inv_threshold
          FROM sales_discrepancy_policy dp
          WHERE dp.branch_id=NEW.branch_id
            AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=dp.branch_id AND n.prior_revision_id=dp.revision_id);
          IF FOUND AND disc_enabled AND cnt_variance > disc_inv_threshold THEN
            IF NOT EXISTS(
              SELECT 1 FROM sales_discrepancy_investigation inv JOIN sales_shift sh ON sh.branch_id=inv.branch_id AND sh.shift_id=inv.shift_id
              WHERE inv.branch_id=NEW.branch_id AND inv.shift_id=NEW.shift_id AND inv.count_version=NEW.count_version
                AND inv.investigated_by<>sh.cashier_id
            ) THEN RAISE EXCEPTION 'Significant cash discrepancy requires independent investigation before close'; END IF;
          END IF;

          SELECT p.revision_id,p.enabled,p.mode,p.retained_float_centavos
          INTO current_revision,current_enabled,current_mode,current_retained
          FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
          WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id
            AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id);
          IF current_revision IS NULL THEN
            IF NEW.disposition_policy_revision_id IS NOT NULL THEN RAISE EXCEPTION 'Unexpected closing disposition policy'; END IF;
            RETURN NEW;
          END IF;
          IF NOT current_enabled OR NEW.disposition_policy_revision_id IS DISTINCT FROM current_revision THEN
            RAISE EXCEPTION 'Full turnover disposition incomplete';
          END IF;
          IF EXISTS(
            SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=NEW.branch_id AND o.shift_id=NEW.shift_id
              AND o.kind='Drop' AND o.state='Applied' AND NOT EXISTS(
                SELECT 1 FROM sales_drop_recipient_ack a WHERE a.branch_id=o.branch_id AND a.operation_id=o.operation_id
                  AND a.shift_id=o.shift_id AND a.count_version=NEW.count_version AND a.amount_centavos=o.amount_centavos)
          ) THEN RAISE EXCEPTION 'Full turnover disposition incomplete'; END IF;

          IF current_mode = 'FullTurnover' THEN
            IF cnt_actual <> 0 OR cnt_expected <> 0 THEN RAISE EXCEPTION 'Full turnover disposition incomplete'; END IF;
          ELSIF current_mode = 'RetainedFloat' THEN
            IF cnt_actual <> current_retained THEN RAISE EXCEPTION 'Retained float closing count does not match policy'; END IF;
          ELSIF current_mode = 'NextShiftTransfer' THEN
            IF cnt_actual > 0 AND NOT EXISTS(
              SELECT 1 FROM sales_shift_cash_transfer t WHERE t.branch_id=NEW.branch_id AND t.from_shift_id=NEW.shift_id
                AND t.from_count_version=NEW.count_version AND t.amount_centavos=cnt_actual
            ) THEN RAISE EXCEPTION 'Next-shift cash transfer verification required before close'; END IF;
          ELSIF current_mode = 'TreasuryDeposit' THEN
            SELECT COALESCE(sum(o.amount_centavos),0)::bigint INTO drop_total
            FROM sales_drawer_operation o WHERE o.branch_id=NEW.branch_id AND o.shift_id=NEW.shift_id AND o.kind='Drop' AND o.state='Applied';
            IF cnt_actual <> 0 OR cnt_expected <> 0 THEN RAISE EXCEPTION 'Treasury deposit mode requires zero remaining drawer cash'; END IF;
            IF drop_total > 0 AND NOT EXISTS(
              SELECT 1 FROM sales_closing_treasury_deposit td WHERE td.branch_id=NEW.branch_id AND td.shift_id=NEW.shift_id
                AND td.count_version=NEW.count_version AND td.amount_centavos=drop_total
            ) THEN RAISE EXCEPTION 'Verified treasury deposit reference required before close'; END IF;
          END IF;
          RETURN NEW;
        END; $$;
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_discrepancy_investigation,sales_discrepancy_policy,sales_closing_treasury_deposit,
          sales_opening_additional_funding_use,sales_opening_additional_funding,sales_shift_cash_transfer_acceptance,
          sales_shift_cash_transfer,sales_expense_category_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_expense_category_policy) OR EXISTS(SELECT 1 FROM sales_shift_cash_transfer)
             OR EXISTS(SELECT 1 FROM sales_opening_additional_funding) OR EXISTS(SELECT 1 FROM sales_closing_treasury_deposit)
             OR EXISTS(SELECT 1 FROM sales_discrepancy_policy) OR EXISTS(SELECT 1 FROM sales_discrepancy_investigation) THEN
            RAISE EXCEPTION 'Cash custody and expense policy history must be preserved';
          END IF;
        END $$;
        ALTER TABLE sales_opening_funding DROP CONSTRAINT sales_opening_funding_transfer_fk, DROP CONSTRAINT sales_opening_funding_add_fk,
          DROP COLUMN transfer_id, DROP COLUMN additional_funding_id;
        DROP TABLE sales_discrepancy_investigation,sales_discrepancy_policy,sales_closing_treasury_deposit,
          sales_opening_additional_funding_use,sales_opening_additional_funding,sales_shift_cash_transfer_acceptance,
          sales_shift_cash_transfer,sales_expense_category_policy;
        ALTER TABLE sales_closing_disposition_policy DROP COLUMN retained_float_centavos;
        ALTER TABLE sales_opening_float_policy DROP COLUMN funding_mode, DROP COLUMN allow_additional_funding;
        ALTER TABLE sales_daily_expense_schedule DROP COLUMN preauthorized, DROP COLUMN actor_session_id;
        """);
}
#endif
