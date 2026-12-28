#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002700_InventoryProcurementGovernance")]
public sealed class InventoryProcurementGovernanceMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_company_policy_default (
          revision_id uuid NOT NULL PRIMARY KEY,policy_key text NOT NULL CHECK(length(trim(policy_key)) BETWEEN 1 AND 80),
          prior_revision_id uuid NULL,value_json jsonb NOT NULL,locked boolean NOT NULL DEFAULT false,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL UNIQUE,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          UNIQUE(policy_key,revision_id),
          FOREIGN KEY(policy_key,prior_revision_id) REFERENCES erp_company_policy_default(policy_key,revision_id));
        CREATE UNIQUE INDEX erp_company_policy_successor ON erp_company_policy_default(policy_key,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_company_policy_immutable BEFORE UPDATE OR DELETE ON erp_company_policy_default FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_company_policy_no_truncate BEFORE TRUNCATE ON erp_company_policy_default FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_stock_adjustment_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          max_self_adjust_qty numeric(24,6) NOT NULL CHECK(max_self_adjust_qty>=0),
          max_self_adjust_centavos bigint NOT NULL CHECK(max_self_adjust_centavos>=0),
          investigation_qty numeric(24,6) NOT NULL CHECK(investigation_qty>=max_self_adjust_qty),
          investigation_centavos bigint NOT NULL CHECK(investigation_centavos>=max_self_adjust_centavos),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,prior_revision_id) REFERENCES erp_stock_adjustment_policy(branch_id,revision_id));
        CREATE UNIQUE INDEX erp_stock_adjustment_policy_successor ON erp_stock_adjustment_policy(branch_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_stock_adjustment_policy_immutable BEFORE UPDATE OR DELETE ON erp_stock_adjustment_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_stock_adjustment_policy_no_truncate BEFORE TRUNCATE ON erp_stock_adjustment_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_stock_discrepancy_investigation (
          branch_id uuid NOT NULL,investigation_id uuid NOT NULL,request_id uuid NOT NULL,
          variance_qty numeric(24,6) NOT NULL CHECK(variance_qty>=0),variance_centavos bigint NOT NULL CHECK(variance_centavos>=0),
          root_cause text NOT NULL CHECK(length(trim(root_cause)) BETWEEN 1 AND 160),
          findings text NOT NULL CHECK(length(trim(findings)) BETWEEN 1 AND 500),
          investigated_by uuid NOT NULL,source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,investigation_id),UNIQUE(branch_id,request_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,request_id) REFERENCES erp_stock_command(branch_id,request_id),
          FOREIGN KEY(branch_id,investigated_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER erp_stock_discrepancy_investigation_immutable BEFORE UPDATE OR DELETE ON erp_stock_discrepancy_investigation FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_stock_discrepancy_investigation_no_truncate BEFORE TRUNCATE ON erp_stock_discrepancy_investigation FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_cycle_count_session (
          branch_id uuid NOT NULL REFERENCES branches("Id"),session_id uuid NOT NULL,
          mode text NOT NULL CHECK(mode IN ('Full','Selective','Continuous')),
          location_id uuid NOT NULL,freeze_items boolean NOT NULL DEFAULT false,
          state text NOT NULL CHECK(state IN ('Open','Closed')),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          opened_by uuid NOT NULL,closed_by uuid NULL,source_id uuid NOT NULL,
          opened_at timestamptz NOT NULL DEFAULT clock_timestamp(),closed_at timestamptz NULL,
          PRIMARY KEY(branch_id,session_id),UNIQUE(branch_id,source_id));

        CREATE TABLE erp_cycle_count_line (
          branch_id uuid NOT NULL,session_id uuid NOT NULL,item_id uuid NOT NULL,
          baseline_qty numeric(24,6) NOT NULL CHECK(baseline_qty>=0),baseline_version bigint NOT NULL CHECK(baseline_version>=0),
          counted_qty numeric(24,6) NULL CHECK(counted_qty IS NULL OR counted_qty>=0),
          concurrent_net_delta numeric(24,6) NOT NULL DEFAULT 0,
          adjusted_variance numeric(24,6) NULL,
          counted_by uuid NULL,counted_at timestamptz NULL,
          PRIMARY KEY(branch_id,session_id,item_id),
          FOREIGN KEY(branch_id,session_id) REFERENCES erp_cycle_count_session(branch_id,session_id));

        CREATE TABLE erp_procurement_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          supplier_id uuid NULL,
          direct_purchase_limit_centavos bigint NOT NULL CHECK(direct_purchase_limit_centavos>=0),
          receiving_qty_tolerance_bps integer NOT NULL CHECK(receiving_qty_tolerance_bps BETWEEN 0 AND 10000),
          receiving_price_tolerance_bps integer NOT NULL CHECK(receiving_price_tolerance_bps BETWEEN 0 AND 10000),
          three_way_match_mode text NOT NULL CHECK(three_way_match_mode IN ('Strict','Tolerance','SimplifiedDirect')),
          invoice_variance_tolerance_centavos bigint NOT NULL CHECK(invoice_variance_tolerance_centavos>=0),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,prior_revision_id) REFERENCES erp_procurement_policy(branch_id,revision_id));
        CREATE UNIQUE INDEX erp_procurement_policy_successor ON erp_procurement_policy(branch_id,supplier_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_procurement_policy_immutable BEFORE UPDATE OR DELETE ON erp_procurement_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_procurement_policy_no_truncate BEFORE TRUNCATE ON erp_procurement_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_direct_purchase (
          branch_id uuid NOT NULL,purchase_id uuid NOT NULL,supplier_id uuid NOT NULL,
          location_id uuid NOT NULL,item_id uuid NOT NULL,quantity numeric(24,6) NOT NULL CHECK(quantity>0),
          cost_centavos bigint NOT NULL CHECK(cost_centavos>0),
          supplier_reference text NOT NULL CHECK(length(trim(supplier_reference)) BETWEEN 1 AND 128),
          movement_id uuid NOT NULL,receipt_journal_id uuid NOT NULL,invoice_journal_id uuid NOT NULL,
          ap_document_id uuid NOT NULL,policy_revision_id uuid NOT NULL,
          business_date date NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          actor uuid NOT NULL,source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,purchase_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,supplier_id,supplier_reference),
          FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement(branch_id,movement_id),
          FOREIGN KEY(branch_id,receipt_journal_id) REFERENCES erp_journal(branch_id,journal_id),
          FOREIGN KEY(branch_id,invoice_journal_id) REFERENCES erp_journal(branch_id,journal_id),
          FOREIGN KEY(branch_id,ap_document_id) REFERENCES erp_open_document(branch_id,document_id),
          FOREIGN KEY(branch_id,policy_revision_id) REFERENCES erp_procurement_policy(branch_id,revision_id));
        CREATE TRIGGER erp_direct_purchase_immutable BEFORE UPDATE OR DELETE ON erp_direct_purchase FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_direct_purchase_no_truncate BEFORE TRUNCATE ON erp_direct_purchase FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_receiving_variance_approval (
          branch_id uuid NOT NULL,approval_id uuid NOT NULL,order_id uuid NOT NULL,receipt_id uuid NOT NULL,
          actual_qty numeric(24,6) NOT NULL CHECK(actual_qty>0),actual_cost_centavos bigint NOT NULL CHECK(actual_cost_centavos>=0),
          requested_by uuid NOT NULL,approved_by uuid NOT NULL CHECK(approved_by<>requested_by),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,receipt_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,order_id) REFERENCES erp_purchase_order(branch_id,order_id));
        CREATE TRIGGER erp_receiving_variance_approval_immutable BEFORE UPDATE OR DELETE ON erp_receiving_variance_approval FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_receiving_variance_approval_no_truncate BEFORE TRUNCATE ON erp_receiving_variance_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_receiving_variance (
          branch_id uuid NOT NULL,receipt_id uuid NOT NULL,order_id uuid NOT NULL,
          expected_qty numeric(24,6) NOT NULL,actual_qty numeric(24,6) NOT NULL,
          expected_cost_centavos bigint NOT NULL,actual_cost_centavos bigint NOT NULL,
          qty_variance_bps integer NOT NULL,price_variance_bps integer NOT NULL,
          exceeded_tolerance boolean NOT NULL,approval_id uuid NULL,
          movement_id uuid NOT NULL,journal_id uuid NULL,
          business_date date NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,receipt_id),
          CHECK(NOT exceeded_tolerance OR approval_id IS NOT NULL),
          FOREIGN KEY(branch_id,order_id) REFERENCES erp_purchase_order(branch_id,order_id),
          FOREIGN KEY(branch_id,approval_id) REFERENCES erp_receiving_variance_approval(branch_id,approval_id));
        CREATE TRIGGER erp_receiving_variance_immutable BEFORE UPDATE OR DELETE ON erp_receiving_variance FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_receiving_variance_no_truncate BEFORE TRUNCATE ON erp_receiving_variance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_three_way_exception_approval (
          branch_id uuid NOT NULL,approval_id uuid NOT NULL,invoice_id uuid NOT NULL,receipt_id uuid NOT NULL,
          invoice_amount_centavos bigint NOT NULL CHECK(invoice_amount_centavos>0),
          requested_by uuid NOT NULL,approved_by uuid NOT NULL CHECK(approved_by<>requested_by),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,invoice_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,receipt_id) REFERENCES erp_receiving_report(branch_id,receipt_id));
        CREATE TRIGGER erp_three_way_exception_approval_immutable BEFORE UPDATE OR DELETE ON erp_three_way_exception_approval FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_three_way_exception_approval_no_truncate BEFORE TRUNCATE ON erp_three_way_exception_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_three_way_match (
          branch_id uuid NOT NULL,invoice_id uuid NOT NULL,order_id uuid NOT NULL,receipt_id uuid NOT NULL,
          po_total_centavos bigint NOT NULL,rr_cost_centavos bigint NOT NULL,invoice_amount_centavos bigint NOT NULL,
          variance_centavos bigint NOT NULL,exceeded_tolerance boolean NOT NULL,
          approval_id uuid NULL,journal_id uuid NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,invoice_id),
          CHECK(NOT exceeded_tolerance OR approval_id IS NOT NULL),
          FOREIGN KEY(branch_id,order_id) REFERENCES erp_purchase_order(branch_id,order_id),
          FOREIGN KEY(branch_id,receipt_id) REFERENCES erp_receiving_report(branch_id,receipt_id),
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id),
          FOREIGN KEY(branch_id,approval_id) REFERENCES erp_three_way_exception_approval(branch_id,approval_id));
        CREATE TRIGGER erp_three_way_match_immutable BEFORE UPDATE OR DELETE ON erp_three_way_match FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_three_way_match_no_truncate BEFORE TRUNCATE ON erp_three_way_match FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE OR REPLACE FUNCTION erp_check_document_totals() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE d erp_open_document%ROWTYPE; a numeric;
        BEGIN
          SELECT * INTO STRICT d FROM erp_open_document WHERE branch_id=NEW.branch_id AND document_id=NEW.document_id;
          SELECT coalesce(sum(amount_centavos),0) INTO a FROM erp_settlement_allocation WHERE branch_id=d.branch_id AND document_id=d.document_id;
          IF d.principal_centavos-d.outstanding_centavos<>a THEN RAISE EXCEPTION 'Document allocation totals mismatch'; END IF;
          IF d.kind='AP'
             AND NOT EXISTS(SELECT 1 FROM erp_supplier_invoice i JOIN erp_receiving_report rr ON rr.branch_id=i.branch_id AND rr.receipt_id=i.receipt_id AND rr.supplier_id=i.supplier_id WHERE i.branch_id=d.branch_id AND i.invoice_id=d.document_id AND i.supplier_id=d.party_id AND rr.cost_centavos=d.principal_centavos)
             AND NOT EXISTS(SELECT 1 FROM erp_direct_purchase dp WHERE dp.branch_id=d.branch_id AND dp.ap_document_id=d.document_id AND dp.supplier_id=d.party_id AND dp.cost_centavos=d.principal_centavos)
             AND NOT EXISTS(SELECT 1 FROM erp_three_way_match tw JOIN erp_receiving_report rr ON rr.branch_id=tw.branch_id AND rr.receipt_id=tw.receipt_id WHERE tw.branch_id=d.branch_id AND tw.invoice_id=d.document_id AND rr.supplier_id=d.party_id AND tw.invoice_amount_centavos=d.principal_centavos AND (NOT tw.exceeded_tolerance OR tw.approval_id IS NOT NULL))
          THEN RAISE EXCEPTION 'AP must match accepted RR, direct purchase or verified three-way match'; END IF;
          RETURN NULL;
        END; $$;
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_three_way_match,erp_three_way_exception_approval,erp_receiving_variance,erp_receiving_variance_approval,
          erp_direct_purchase,erp_procurement_policy,erp_cycle_count_line,erp_cycle_count_session,
          erp_stock_discrepancy_investigation,erp_stock_adjustment_policy,erp_company_policy_default IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_company_policy_default) OR EXISTS(SELECT 1 FROM erp_stock_adjustment_policy)
             OR EXISTS(SELECT 1 FROM erp_cycle_count_session) OR EXISTS(SELECT 1 FROM erp_procurement_policy)
             OR EXISTS(SELECT 1 FROM erp_direct_purchase) OR EXISTS(SELECT 1 FROM erp_receiving_variance)
             OR EXISTS(SELECT 1 FROM erp_three_way_match) THEN
            RAISE EXCEPTION 'Inventory and procurement governance history must be preserved';
          END IF;
        END $$;
        DROP TABLE erp_three_way_match,erp_three_way_exception_approval,erp_receiving_variance,erp_receiving_variance_approval,
          erp_direct_purchase,erp_procurement_policy,erp_cycle_count_line,erp_cycle_count_session,
          erp_stock_discrepancy_investigation,erp_stock_adjustment_policy,erp_company_policy_default;
        """);
}
#endif
