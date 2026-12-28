#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001100_OrderDraftsChannelsKitchen")]
public sealed class OrderDraftsChannelsKitchenMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_channel_policy (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,variant_id uuid NOT NULL,prior_revision_id uuid NULL,
          counter_enabled boolean NOT NULL,dine_in_enabled boolean NOT NULL,takeout_enabled boolean NOT NULL,delivery_enabled boolean NOT NULL,
          kitchen_station text NOT NULL CHECK(length(kitchen_station) BETWEEN 1 AND 64),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,variant_id,revision_id),
          FOREIGN KEY(branch_id,variant_id) REFERENCES sales_catalog,
          FOREIGN KEY(branch_id,variant_id,prior_revision_id) REFERENCES sales_channel_policy(branch_id,variant_id,revision_id));
        CREATE UNIQUE INDEX sales_channel_policy_successor ON sales_channel_policy(branch_id,variant_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER sales_channel_policy_immutable BEFORE UPDATE OR DELETE ON sales_channel_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_channel_policy_no_truncate BEFORE TRUNCATE ON sales_channel_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_order_draft (
          branch_id uuid NOT NULL,draft_id uuid NOT NULL,
          channel text NOT NULL CHECK(channel IN ('Counter','DineIn','Takeout')),
          table_label text NULL CHECK(table_label IS NULL OR length(trim(table_label)) BETWEEN 1 AND 40),
          notes text NULL CHECK(notes IS NULL OR length(trim(notes))<=300),
          lines_json jsonb NOT NULL CHECK(jsonb_typeof(lines_json)='array' AND jsonb_array_length(lines_json) BETWEEN 1 AND 100),
          state text NOT NULL CHECK(state IN ('Parked','Resumed','Cancelled')),
          version bigint NOT NULL CHECK(version>=0),
          created_by uuid NOT NULL,updated_by uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,draft_id),
          FOREIGN KEY(branch_id) REFERENCES branches("Id"),
          FOREIGN KEY(branch_id,created_by) REFERENCES branch_members("BranchId","ActorId"),
          FOREIGN KEY(branch_id,updated_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE INDEX sales_order_draft_state ON sales_order_draft(branch_id,state,updated_at DESC);
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_channel_policy,sales_order_draft IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_channel_policy) OR EXISTS(SELECT 1 FROM sales_order_draft) THEN RAISE EXCEPTION 'Channel policy and draft history must be preserved'; END IF; END $$;
        DROP TABLE sales_order_draft,sales_channel_policy;
        """);
}
#endif
