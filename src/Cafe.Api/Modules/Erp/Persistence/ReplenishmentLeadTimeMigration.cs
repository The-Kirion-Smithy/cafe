#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001600_ReplenishmentLeadTime")]
public sealed class ReplenishmentLeadTimeMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        ALTER TABLE erp_replenishment_policy ADD COLUMN supplier_lead_time_days integer NULL,
          ADD COLUMN consumption_window_days integer NULL,
          ADD CONSTRAINT replenishment_lead_time_bounds CHECK (
            (supplier_lead_time_days IS NULL AND consumption_window_days IS NULL) OR
            (supplier_lead_time_days IS NOT NULL AND consumption_window_days IS NOT NULL AND
             supplier_lead_time_days BETWEEN 0 AND 3650 AND consumption_window_days BETWEEN 1 AND 3650));
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_replenishment_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM erp_replenishment_policy WHERE supplier_lead_time_days IS NOT NULL)
          THEN RAISE EXCEPTION 'Configured replenishment history must be preserved'; END IF; END $$;
        ALTER TABLE erp_replenishment_policy DROP CONSTRAINT replenishment_lead_time_bounds,
          DROP COLUMN supplier_lead_time_days,DROP COLUMN consumption_window_days;
        """);
}
#endif
