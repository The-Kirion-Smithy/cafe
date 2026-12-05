#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002600_PricingDiscountsAndCreditPrep")]
public sealed class PricingDiscountsAndCreditPrepMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_price_schedule (
          branch_id uuid NOT NULL REFERENCES branches("Id"),price_id uuid NOT NULL,
          variant_id uuid NOT NULL,
          scope text NOT NULL CHECK(scope IN ('CompanyBase','BranchOverride','ChannelOverride')),
          channel text NOT NULL CHECK((scope='ChannelOverride' AND channel IN ('Counter','DineIn','Takeout','Delivery')) OR (scope<>'ChannelOverride' AND channel='ALL')),
          unit_centavos bigint NOT NULL CHECK(unit_centavos>0),
          effective_from date NOT NULL,effective_to date NULL CHECK(effective_to IS NULL OR effective_to>=effective_from),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,price_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,variant_id) REFERENCES sales_catalog(branch_id,variant_id));
        CREATE TRIGGER sales_price_schedule_immutable BEFORE UPDATE OR DELETE ON sales_price_schedule FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_price_schedule_no_truncate BEFORE TRUNCATE ON sales_price_schedule FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discount_governance (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          max_combined_bps integer NOT NULL CHECK(max_combined_bps BETWEEN 0 AND 10000),
          max_combined_centavos bigint NULL CHECK(max_combined_centavos IS NULL OR max_combined_centavos>=0),
          min_selling_price_centavos bigint NOT NULL CHECK(min_selling_price_centavos>=0),
          allow_stacking_default boolean NOT NULL DEFAULT false,
          discretionary_approval_threshold_centavos bigint NOT NULL CHECK(discretionary_approval_threshold_centavos>=0),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),
          FOREIGN KEY(branch_id,prior_revision_id) REFERENCES sales_discount_governance(branch_id,revision_id));
        CREATE UNIQUE INDEX discount_governance_successor ON sales_discount_governance(branch_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER discount_governance_immutable BEFORE UPDATE OR DELETE ON sales_discount_governance FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER discount_governance_no_truncate BEFORE TRUNCATE ON sales_discount_governance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discount_rule (
          branch_id uuid NOT NULL REFERENCES branches("Id"),rule_id uuid NOT NULL,
          code text NOT NULL CHECK(length(trim(code)) BETWEEN 1 AND 40),
          name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 120),
          kind text NOT NULL CHECK(kind IN ('Scheduled','Product','Customer','Quantity','Discretionary','Statutory')),
          percentage_bps integer NOT NULL CHECK(percentage_bps BETWEEN 0 AND 10000),
          fixed_centavos bigint NOT NULL CHECK(fixed_centavos>=0),
          min_quantity integer NOT NULL CHECK(min_quantity>=1),
          variant_id uuid NULL,customer_id uuid NULL,
          effective_from date NULL,effective_to date NULL CHECK(effective_to IS NULL OR effective_from IS NULL OR effective_to>=effective_from),
          priority integer NOT NULL CHECK(priority>=1),
          stackable boolean NOT NULL DEFAULT false,
          compatibility_group text NULL CHECK(compatibility_group IS NULL OR length(trim(compatibility_group)) BETWEEN 1 AND 40),
          requires_approval boolean NOT NULL DEFAULT false,
          max_discount_centavos bigint NULL CHECK(max_discount_centavos IS NULL OR max_discount_centavos>0),
          enabled boolean NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,rule_id),UNIQUE(branch_id,source_id),
          CHECK(percentage_bps>0 OR fixed_centavos>0));
        CREATE TRIGGER sales_discount_rule_immutable BEFORE UPDATE OR DELETE ON sales_discount_rule FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_discount_rule_no_truncate BEFORE TRUNCATE ON sales_discount_rule FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discount_approval (
          branch_id uuid NOT NULL REFERENCES branches("Id"),approval_id uuid NOT NULL,shift_id uuid NOT NULL,
          requested_by uuid NOT NULL,approved_by uuid NOT NULL CHECK(approved_by<>requested_by),
          max_discount_centavos bigint NOT NULL CHECK(max_discount_centavos>0),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift(branch_id,shift_id),
          FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"),
          FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER sales_discount_approval_immutable BEFORE UPDATE OR DELETE ON sales_discount_approval FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_discount_approval_no_truncate BEFORE TRUNCATE ON sales_discount_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_discount_approval_use (
          branch_id uuid NOT NULL,approval_id uuid NOT NULL,sale_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,sale_id),
          FOREIGN KEY(branch_id,approval_id) REFERENCES sales_discount_approval(branch_id,approval_id),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id));
        CREATE TRIGGER sales_discount_approval_use_immutable BEFORE UPDATE OR DELETE ON sales_discount_approval_use FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_discount_approval_use_no_truncate BEFORE TRUNCATE ON sales_discount_approval_use FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_order_pricing (
          branch_id uuid NOT NULL,sale_id uuid NOT NULL,channel text NOT NULL,
          gross_subtotal_centavos bigint NOT NULL CHECK(gross_subtotal_centavos>0),
          discount_total_centavos bigint NOT NULL CHECK(discount_total_centavos>=0),
          net_total_centavos bigint NOT NULL CHECK(net_total_centavos>0 AND gross_subtotal_centavos-discount_total_centavos=net_total_centavos),
          applied_rules_json jsonb NOT NULL,discount_approval_id uuid NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,sale_id),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id),
          FOREIGN KEY(branch_id,discount_approval_id) REFERENCES sales_discount_approval(branch_id,approval_id));
        CREATE TRIGGER sales_order_pricing_immutable BEFORE UPDATE OR DELETE ON sales_order_pricing FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_order_pricing_no_truncate BEFORE TRUNCATE ON sales_order_pricing FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_credit_prep_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          enabled boolean NOT NULL,max_order_credit_centavos bigint NOT NULL CHECK(max_order_credit_centavos>0),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),
          FOREIGN KEY(branch_id,prior_revision_id) REFERENCES sales_credit_prep_policy(branch_id,revision_id));
        CREATE UNIQUE INDEX credit_prep_policy_successor ON sales_credit_prep_policy(branch_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER credit_prep_policy_immutable BEFORE UPDATE OR DELETE ON sales_credit_prep_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER credit_prep_policy_no_truncate BEFORE TRUNCATE ON sales_credit_prep_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_credit_prep_entitlement (
          branch_id uuid NOT NULL,entitlement_id uuid NOT NULL,sale_id uuid NOT NULL,
          customer_id uuid NOT NULL,policy_revision_id uuid NOT NULL,
          ar_document_id uuid NOT NULL,ar_journal_id uuid NOT NULL,
          authorized_amount_centavos bigint NOT NULL CHECK(authorized_amount_centavos>0),
          requested_by uuid NOT NULL,approved_by uuid NOT NULL CHECK(approved_by<>requested_by),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,entitlement_id),UNIQUE(branch_id,sale_id),UNIQUE(branch_id,ar_document_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id),
          FOREIGN KEY(branch_id,policy_revision_id) REFERENCES sales_credit_prep_policy(branch_id,revision_id),
          FOREIGN KEY(branch_id,ar_document_id) REFERENCES erp_open_document(branch_id,document_id),
          FOREIGN KEY(branch_id,ar_journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE TRIGGER credit_prep_entitlement_immutable BEFORE UPDATE OR DELETE ON sales_credit_prep_entitlement FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER credit_prep_entitlement_no_truncate BEFORE TRUNCATE ON sales_credit_prep_entitlement FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_credit_prep_entitlement,sales_credit_prep_policy,sales_order_pricing,
          sales_discount_approval_use,sales_discount_approval,sales_discount_rule,
          sales_discount_governance,sales_price_schedule IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_price_schedule) OR EXISTS(SELECT 1 FROM sales_discount_rule)
             OR EXISTS(SELECT 1 FROM sales_discount_governance) OR EXISTS(SELECT 1 FROM sales_order_pricing)
             OR EXISTS(SELECT 1 FROM sales_credit_prep_policy) OR EXISTS(SELECT 1 FROM sales_credit_prep_entitlement) THEN
            RAISE EXCEPTION 'Pricing, discount and credit entitlement history must be preserved';
          END IF;
        END $$;
        DROP TABLE sales_credit_prep_entitlement,sales_credit_prep_policy,sales_order_pricing,
          sales_discount_approval_use,sales_discount_approval,sales_discount_rule,
          sales_discount_governance,sales_price_schedule;
        """);
}
#endif
