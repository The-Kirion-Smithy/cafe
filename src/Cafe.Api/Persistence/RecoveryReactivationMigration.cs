using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261206000100_RecoveryReactivation")]
public sealed class RecoveryReactivationMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE platform_recovery_event(
  restore_id uuid PRIMARY KEY,
  backup_sha256 text NOT NULL CHECK(backup_sha256 ~ '^[0-9a-f]{64}$'),
  source_database text NOT NULL CHECK(length(trim(source_database)) BETWEEN 1 AND 128),
  target_database text NOT NULL CHECK(length(trim(target_database)) BETWEEN 1 AND 128 AND target_database <> source_database),
  restored_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  reconciliation_sha256 text NOT NULL CHECK(reconciliation_sha256 ~ '^[0-9a-f]{64}$'),
  reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500));
 CREATE TRIGGER platform_recovery_event_immutable BEFORE UPDATE OR DELETE ON platform_recovery_event FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_recovery_event_no_truncate BEFORE TRUNCATE ON platform_recovery_event FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

 CREATE TABLE platform_recovery_release(
  release_id uuid PRIMARY KEY,
  restore_id uuid NOT NULL UNIQUE REFERENCES platform_recovery_event(restore_id),
  backup_sha256 text NOT NULL CHECK(backup_sha256 ~ '^[0-9a-f]{64}$'),
  reconciliation_sha256 text NOT NULL CHECK(reconciliation_sha256 ~ '^[0-9a-f]{64}$'),
  approval_authority text NOT NULL CHECK(length(trim(approval_authority)) BETWEEN 1 AND 160),
  approval_reference text NOT NULL UNIQUE CHECK(length(trim(approval_reference)) BETWEEN 1 AND 200),
  approval_hmac_sha256 text NOT NULL CHECK(approval_hmac_sha256 ~ '^[0-9a-f]{64}$'),
  released_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500));
 CREATE TRIGGER platform_recovery_release_immutable BEFORE UPDATE OR DELETE ON platform_recovery_release FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_recovery_release_no_truncate BEFORE TRUNCATE ON platform_recovery_release FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

 CREATE FUNCTION platform_recovery_release_check() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE ev platform_recovery_event%ROWTYPE;
 BEGIN
  SELECT * INTO ev FROM platform_recovery_event WHERE restore_id = NEW.restore_id;
  IF NOT FOUND THEN
   RAISE EXCEPTION 'Recovery event not found';
  END IF;
  IF NEW.backup_sha256 <> ev.backup_sha256 OR NEW.reconciliation_sha256 <> ev.reconciliation_sha256 THEN
   RAISE EXCEPTION 'Recovery release digest mismatch';
  END IF;
  IF NEW.released_at < ev.restored_at THEN
   RAISE EXCEPTION 'Recovery release precedes restore timestamp';
  END IF;
  IF EXISTS(SELECT 1 FROM platform_recovery_event newer WHERE newer.restored_at > ev.restored_at OR (newer.restored_at = ev.restored_at AND newer.restore_id <> ev.restore_id)) THEN
   RAISE EXCEPTION 'Stale recovery release for superseded restore';
  END IF;
  IF EXISTS(SELECT 1 FROM erp_journal_line GROUP BY branch_id, journal_id HAVING sum(debit_centavos) <> sum(credit_centavos)) THEN
   RAISE EXCEPTION 'Unbalanced financial journals refuse recovery release';
  END IF;
  IF EXISTS(SELECT 1 FROM sessions WHERE NOT "Revoked" AND "ExpiresAt" > ev.restored_at) THEN
   RAISE EXCEPTION 'Active pre-restore sessions refuse recovery release';
  END IF;
  IF EXISTS(SELECT 1 FROM platform_device WHERE revoked_at IS NULL) THEN
   RAISE EXCEPTION 'Active pre-restore devices refuse recovery release';
  END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER platform_recovery_release_guard BEFORE INSERT ON platform_recovery_release FOR EACH ROW EXECUTE FUNCTION platform_recovery_release_check();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
