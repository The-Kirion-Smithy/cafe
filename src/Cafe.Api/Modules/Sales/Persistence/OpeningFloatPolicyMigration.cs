#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002000_OpeningFloatPolicy")]
public sealed class OpeningFloatPolicyMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_opening_float_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,drawer_id uuid NOT NULL,
          amount_centavos bigint NOT NULL CHECK(amount_centavos>=0),enabled boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),
          UNIQUE(branch_id,drawer_id,revision_id),
          FOREIGN KEY(branch_id,drawer_id) REFERENCES sales_register(branch_id,drawer_id),
          FOREIGN KEY(branch_id,drawer_id,prior_revision_id) REFERENCES sales_opening_float_policy(branch_id,drawer_id,revision_id));
        CREATE UNIQUE INDEX opening_float_policy_successor ON sales_opening_float_policy(branch_id,drawer_id,prior_revision_id) NULLS NOT DISTINCT;
        ALTER TABLE sales_shift ADD CONSTRAINT sales_shift_opening_drawer_identity UNIQUE(branch_id,shift_id,drawer_id);
        CREATE TABLE sales_opening_funding (
          branch_id uuid NOT NULL,shift_id uuid NOT NULL,policy_revision_id uuid NOT NULL,
          drawer_id uuid NOT NULL,counted_centavos bigint NOT NULL CHECK(counted_centavos>=0),
          evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,shift_id),FOREIGN KEY(branch_id,shift_id,drawer_id) REFERENCES sales_shift(branch_id,shift_id,drawer_id),
          FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),
          FOREIGN KEY(branch_id,drawer_id,policy_revision_id) REFERENCES sales_opening_float_policy(branch_id,drawer_id,revision_id));
        CREATE FUNCTION sales_guard_opening_funding() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS (
            SELECT 1 FROM sales_shift sh JOIN sales_opening_float_policy p
              ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id AND p.revision_id=NEW.policy_revision_id
            WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id AND sh.drawer_id=NEW.drawer_id
              AND sh.cashier_id=NEW.actor AND sh.opening_centavos=NEW.counted_centavos
              AND p.amount_centavos=NEW.counted_centavos AND p.enabled
              AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
          ) THEN RAISE EXCEPTION 'Opening funding count, policy or custody mismatch'; END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER opening_funding_guard BEFORE INSERT ON sales_opening_funding FOR EACH ROW EXECUTE FUNCTION sales_guard_opening_funding();
        CREATE TRIGGER opening_float_policy_immutable BEFORE UPDATE OR DELETE ON sales_opening_float_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER opening_float_policy_no_truncate BEFORE TRUNCATE ON sales_opening_float_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER opening_funding_immutable BEFORE UPDATE OR DELETE ON sales_opening_funding FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER opening_funding_no_truncate BEFORE TRUNCATE ON sales_opening_funding FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_opening_funding,sales_opening_float_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_opening_funding) OR EXISTS(SELECT 1 FROM sales_opening_float_policy)
          THEN RAISE EXCEPTION 'Opening funding history must be preserved'; END IF; END $$;
        DROP TABLE sales_opening_funding;
        DROP FUNCTION sales_guard_opening_funding();
        ALTER TABLE sales_shift DROP CONSTRAINT sales_shift_opening_drawer_identity;
        DROP TABLE sales_opening_float_policy;
        """);
}
#endif
