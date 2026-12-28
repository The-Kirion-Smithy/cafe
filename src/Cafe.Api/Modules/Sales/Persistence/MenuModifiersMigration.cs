#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000600_MenuModifiers")]
public sealed class MenuModifiersMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_modifier_revision (
          branch_id uuid NOT NULL REFERENCES branches("Id"),variant_id uuid NOT NULL,revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          groups_json jsonb NOT NULL CHECK(jsonb_typeof(groups_json)='array'),actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,variant_id,revision_id),
          FOREIGN KEY(branch_id,variant_id,prior_revision_id) REFERENCES sales_modifier_revision(branch_id,variant_id,revision_id));
        CREATE UNIQUE INDEX modifier_successor ON sales_modifier_revision(branch_id,variant_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER modifier_revision_immutable BEFORE UPDATE OR DELETE ON sales_modifier_revision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER modifier_revision_no_truncate BEFORE TRUNCATE ON sales_modifier_revision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_modifier_revision IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_modifier_revision) THEN RAISE EXCEPTION 'Modifier history must be preserved'; END IF; END $$;
        DROP TABLE sales_modifier_revision;
        """);
}
#endif
