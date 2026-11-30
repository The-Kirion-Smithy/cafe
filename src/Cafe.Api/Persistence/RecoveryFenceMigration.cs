using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001500_RecoveryFence")]
public sealed class RecoveryFenceMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE platform_recovery_hold(
 singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),
 backup_sha256 text NOT NULL CHECK(backup_sha256 ~ '^[0-9a-f]{64}$'),
 restored_at timestamptz NOT NULL, reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500));
 CREATE TRIGGER platform_recovery_hold_immutable BEFORE UPDATE OR DELETE ON platform_recovery_hold FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_recovery_hold_no_truncate BEFORE TRUNCATE ON platform_recovery_hold FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_branch_identity_immutable BEFORE UPDATE OR DELETE ON branches FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
