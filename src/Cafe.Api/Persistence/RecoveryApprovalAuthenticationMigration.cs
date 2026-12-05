using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Persistence;

[DbContext(typeof(CafeDbContext))]
[Migration("20261206000200_RecoveryApprovalAuthentication")]
public sealed class RecoveryApprovalAuthenticationMigration : Migration
{
 protected override void Up(MigrationBuilder migrationBuilder)
 {
  migrationBuilder.Sql("""
ALTER TABLE platform_recovery_release
 ADD COLUMN approval_key_sha256 text NOT NULL CHECK(approval_key_sha256 ~ '^[0-9a-f]{64}$'),
 ADD COLUMN approval_algorithm text NOT NULL DEFAULT 'ECDSA-P256-SHA256' CHECK(approval_algorithm = 'ECDSA-P256-SHA256'),
 ADD COLUMN approval_signature_b64 text NOT NULL CHECK(length(trim(approval_signature_b64)) BETWEEN 64 AND 256);

CREATE OR REPLACE FUNCTION platform_recovery_release_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE ev platform_recovery_event%ROWTYPE;
DECLARE sig_bytes bytea;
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
 sig_bytes := decode(NEW.approval_signature_b64, 'base64');
 IF NEW.approval_hmac_sha256 <> encode(sha256(sig_bytes), 'hex') THEN
  RAISE EXCEPTION 'Recovery release signature digest mismatch';
 END IF;
 RETURN NEW;
END$$;
""");
 }

 protected override void Down(MigrationBuilder migrationBuilder)
 {
  migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION platform_recovery_release_check() RETURNS trigger LANGUAGE plpgsql AS $$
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
END$$;

ALTER TABLE platform_recovery_release
 DROP COLUMN IF EXISTS approval_signature_b64,
 DROP COLUMN IF EXISTS approval_algorithm,
 DROP COLUMN IF EXISTS approval_key_sha256;
""");
 }
}
