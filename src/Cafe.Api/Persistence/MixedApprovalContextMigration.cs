using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001600_MixedApprovalContext")]
public sealed class MixedApprovalContextMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE sales_mixed_approval_context(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,requester_id uuid NOT NULL,sale_id uuid NOT NULL,
 command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),
 PRIMARY KEY(branch_id,approval_id),FOREIGN KEY(branch_id,approval_id) REFERENCES erp_finance_approval,
 FOREIGN KEY(branch_id,requester_id) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order);
 CREATE TRIGGER sales_mixed_context_immutable BEFORE UPDATE OR DELETE ON sales_mixed_approval_context FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_mixed_context_no_truncate BEFORE TRUNCATE ON sales_mixed_approval_context FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
