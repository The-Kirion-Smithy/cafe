using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001200_ApprovalDevice")]
public sealed class ApprovalDeviceMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE sales_approval_context(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,shift_version bigint NOT NULL CHECK(shift_version>=0),
 reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),operation_id uuid,kind text,amount_centavos bigint,
 PRIMARY KEY(branch_id,approval_id),FOREIGN KEY(branch_id,approval_id) REFERENCES sales_approval,
 CHECK((operation_id IS NULL AND kind IS NULL AND amount_centavos IS NULL) OR
 (operation_id IS NOT NULL AND kind IN ('CashIn','CashOut','Drop','Expense') AND amount_centavos>0)));
 CREATE TRIGGER sales_approval_context_immutable BEFORE UPDATE OR DELETE ON sales_approval_context FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_approval_context_no_truncate BEFORE TRUNCATE ON sales_approval_context FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE platform_device(
 branch_id uuid NOT NULL,device_id uuid NOT NULL,terminal_id uuid NOT NULL,actor_id uuid NOT NULL,
 label text NOT NULL CHECK(length(trim(label)) BETWEEN 1 AND 100),credential_digest text NOT NULL CHECK(credential_digest ~ '^[0-9A-F]{64}$'),
 issued_by uuid NOT NULL,issued_at timestamptz NOT NULL,pair_expires_at timestamptz NOT NULL,
 paired_at timestamptz,paired_session_id uuid,revoked_at timestamptz,revoked_by uuid,
 PRIMARY KEY(branch_id,device_id),UNIQUE(credential_digest),
 FOREIGN KEY(branch_id,terminal_id) REFERENCES sales_register(branch_id,terminal_id),
 FOREIGN KEY(branch_id,actor_id) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,issued_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,revoked_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(paired_session_id,actor_id) REFERENCES sessions("Id","ActorId"),
 CHECK(pair_expires_at>issued_at),CHECK((paired_at IS NULL)=(paired_session_id IS NULL)),
 CHECK(paired_at IS NULL OR paired_at BETWEEN issued_at AND pair_expires_at),
 CHECK((revoked_at IS NULL)=(revoked_by IS NULL)));
 CREATE UNIQUE INDEX platform_one_active_terminal_device ON platform_device(branch_id,terminal_id) WHERE revoked_at IS NULL;
 CREATE FUNCTION platform_guard_device() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Device history immutable'; END IF;
 IF OLD.revoked_at IS NOT NULL THEN RAISE EXCEPTION 'Revoked device immutable'; END IF;
 IF NEW.revoked_at IS NOT NULL THEN
  IF (to_jsonb(NEW)-ARRAY['revoked_at','revoked_by'])<>(to_jsonb(OLD)-ARRAY['revoked_at','revoked_by']) THEN RAISE EXCEPTION 'Revocation cannot change custody'; END IF;
 ELSIF OLD.paired_at IS NOT NULL OR NEW.paired_at IS NULL OR NEW.credential_digest=OLD.credential_digest OR
 (to_jsonb(NEW)-ARRAY['credential_digest','paired_at','paired_session_id'])<>(to_jsonb(OLD)-ARRAY['credential_digest','paired_at','paired_session_id']) THEN
  RAISE EXCEPTION 'Device may be paired once without changing custody';
 END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER platform_device_guard BEFORE UPDATE OR DELETE ON platform_device FOR EACH ROW EXECUTE FUNCTION platform_guard_device();
 CREATE TRIGGER platform_device_no_truncate BEFORE TRUNCATE ON platform_device FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
