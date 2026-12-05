#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000500_ReplenishmentPolicy")]
public sealed class ReplenishmentMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_replenishment_policy (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
          prior_revision_id uuid NULL,reorder_quantity numeric NOT NULL CHECK(reorder_quantity>=0 AND reorder_quantity<1000000000000000000 AND scale(reorder_quantity)<=6),
          target_quantity numeric NOT NULL CHECK(target_quantity>=reorder_quantity AND target_quantity<1000000000000000000 AND scale(target_quantity)<=6),
          enabled boolean NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,location_id,item_id,revision_id),
          FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
          FOREIGN KEY(branch_id,location_id,item_id,prior_revision_id) REFERENCES erp_replenishment_policy(branch_id,location_id,item_id,revision_id));
        CREATE UNIQUE INDEX replenishment_successor ON erp_replenishment_policy(branch_id,location_id,item_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER replenishment_immutable BEFORE UPDATE OR DELETE ON erp_replenishment_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER replenishment_no_truncate BEFORE TRUNCATE ON erp_replenishment_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_replenishment_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM erp_replenishment_policy) THEN RAISE EXCEPTION 'Replenishment history must be preserved'; END IF; END $$;
        DROP TABLE erp_replenishment_policy;
        """);
}
#endif
