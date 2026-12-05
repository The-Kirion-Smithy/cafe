#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001400_NonStockAndPolicies")]
public sealed class NonStockAndPoliciesMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_variant_stock_strategy (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,variant_id uuid NOT NULL,prior_revision_id uuid NULL,
          strategy text NOT NULL CHECK(strategy IN ('packaged_tracked','recipe_driven','non_stock_service')),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,variant_id,revision_id),
          FOREIGN KEY(branch_id,variant_id) REFERENCES sales_catalog,
          FOREIGN KEY(branch_id,variant_id,prior_revision_id) REFERENCES sales_variant_stock_strategy(branch_id,variant_id,revision_id));
        CREATE UNIQUE INDEX sales_variant_stock_strategy_successor ON sales_variant_stock_strategy(branch_id,variant_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER sales_variant_stock_strategy_immutable BEFORE UPDATE OR DELETE ON sales_variant_stock_strategy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_variant_stock_strategy_no_truncate BEFORE TRUNCATE ON sales_variant_stock_strategy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_branch_policy (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,policy_key text NOT NULL CHECK(length(policy_key) BETWEEN 1 AND 64),
          prior_revision_id uuid NULL,value_json jsonb NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,policy_key,revision_id),
          FOREIGN KEY(branch_id) REFERENCES branches("Id"),
          FOREIGN KEY(branch_id,policy_key,prior_revision_id) REFERENCES erp_branch_policy(branch_id,policy_key,revision_id));
        CREATE UNIQUE INDEX erp_branch_policy_successor ON erp_branch_policy(branch_id,policy_key,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_branch_policy_immutable BEFORE UPDATE OR DELETE ON erp_branch_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_branch_policy_no_truncate BEFORE TRUNCATE ON erp_branch_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_variant_stock_strategy,erp_branch_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_variant_stock_strategy) OR EXISTS(SELECT 1 FROM erp_branch_policy) THEN RAISE EXCEPTION 'Stock strategy and policy history must be preserved'; END IF; END $$;
        DROP TABLE erp_branch_policy,sales_variant_stock_strategy;
        """);
}
#endif
