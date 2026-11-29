using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000900_CatalogMaster")]
public sealed class CatalogMasterMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE erp_location (
 branch_id uuid NOT NULL REFERENCES branches("Id"),location_id uuid NOT NULL,name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 160),
 active boolean NOT NULL,version bigint NOT NULL CHECK(version>=0),PRIMARY KEY(branch_id,location_id));
 CREATE TABLE erp_item (
 branch_id uuid NOT NULL REFERENCES branches("Id"),item_id uuid NOT NULL,name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 160),
 base_unit text NOT NULL CHECK(base_unit IN ('g','ml','each')),active boolean NOT NULL,version bigint NOT NULL CHECK(version>=0),PRIMARY KEY(branch_id,item_id));
 CREATE TABLE erp_recipe_version (
 branch_id uuid NOT NULL REFERENCES branches("Id"),recipe_id uuid NOT NULL,version_id uuid NOT NULL,
 description text NOT NULL CHECK(length(trim(description)) BETWEEN 1 AND 160),
 min_sale_increment numeric(24,6) NOT NULL CHECK(min_sale_increment>0),yield_qty numeric(24,6) NOT NULL CHECK(yield_qty>0),
 lines_json text NOT NULL CHECK(jsonb_typeof(lines_json::jsonb)='array' AND jsonb_array_length(lines_json::jsonb) BETWEEN 1 AND 100),
 source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,version_id),UNIQUE(branch_id,source_id),CHECK(source_id=version_id),
 FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"));
 CREATE TRIGGER erp_recipe_immutable BEFORE UPDATE OR DELETE ON erp_recipe_version FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_recipe_no_truncate BEFORE TRUNCATE ON erp_recipe_version FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
