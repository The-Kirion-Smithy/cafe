#!/usr/bin/env bash
# Synthetic CI only; backup contents never uploaded. Source has actual named HTTP business data.
set -euo pipefail
umask 077
[[ "${PGDATABASE:-}" == cafe_qualification ]] || exit 1
export PGHOST=127.0.0.1 PGUSER=cafe PGPASSWORD=synthetic_ci_only
evidence=${1:?evidence directory}
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
psql -X -v ON_ERROR_STOP=1 <<'SQL'
CREATE ROLE cafe_migrator LOGIN NOINHERIT PASSWORD 'synthetic_migrator_only';
CREATE ROLE cafe_runtime LOGIN NOINHERIT PASSWORD 'synthetic_runtime_only';
CREATE ROLE cafe_backup LOGIN NOINHERIT PASSWORD 'synthetic_backup_only';
GRANT USAGE ON SCHEMA public TO cafe_backup;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO cafe_backup;
CREATE DATABASE cafe_recovery_ci;
SQL
PGDATABASE=cafe_recovery_ci psql -X -v ON_ERROR_STOP=1 -f deploy/database-roles-prepare.sql
archive="$scratch/cafe.dump"
# Match server major using disposable client image; no production secrets.
client(){ docker run --rm --network host --user "$(id -u):$(id -g)" -e PGHOST -e PGDATABASE -e PGUSER -e PGPASSWORD -e CAFE_RESTORE_ACK -v "$scratch:$scratch" -v "$PWD/deploy:/scripts:ro" postgres:17 bash /scripts/database-recovery.sh "$@"; }
PGUSER=cafe_backup PGPASSWORD=synthetic_backup_only client backup "$archive"
cp "$archive.sha256" "$evidence/backup-sha256.txt"
# Negative: refuse source overwrite and tampered archive.
if PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$archive"; then exit 1; fi
cp "$archive" "$scratch/tampered.dump"
cp "$archive.sha256" "$scratch/tampered.dump.sha256"
cp "$archive.source" "$scratch/tampered.dump.source"
printf X >> "$scratch/tampered.dump"
if PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$scratch/tampered.dump"; then exit 1; fi
PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$archive"
PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only psql -X -v ON_ERROR_STOP=1 -f deploy/database-roles-grant.sql
# Hash deterministic row multisets; no customer/credential values in evidence.
python3 - "$evidence" <<'PY'
import hashlib,os,subprocess,sys
def query(db,sql):
    return subprocess.check_output(["psql","-XqAt","-v","ON_ERROR_STOP=1","-d",db,"-c",sql],env=os.environ)
src,dst="cafe_qualification","cafe_recovery_ci"
tables=query(src,"SELECT tablename FROM pg_tables WHERE schemaname='public' ORDER BY tablename").decode().splitlines()
assert tables==query(dst,"SELECT tablename FROM pg_tables WHERE schemaname='public' ORDER BY tablename").decode().splitlines()
with open(sys.argv[1]+"/restore-row-hashes.txt","w") as f:
    for table in tables:
        if table in {"sessions","platform_device","platform_recovery_hold"}:continue
        ident='"'+table.replace('"','""')+'"'
        sql=f"SELECT row_to_json(t)::text FROM public.{ident} t ORDER BY row_to_json(t)::text COLLATE \"C\""
        a,b=query(src,sql),query(dst,sql)
        assert a==b,table
        f.write(f"{table}: {hashlib.sha256(a).hexdigest()}\n")
    for table in ("erp_journal","erp_journal_line","sales_cash_movement","erp_open_document","sales_order","sales_booking","sales_delivery","sales_tender_reversal_evidence","mutation_receipts","erp_stock_command","erp_stock_command_result","erp_supplier_return","erp_procurement_batch","erp_procurement_batch_line","platform_employee","platform_roster","platform_attendance","platform_attendance_correction","platform_attendance_decision","platform_incident","platform_document","platform_document_print","platform_document_void"):
        count=int(query(dst,f"SELECT count(*) FROM {table}"))
        assert count>0,table
        f.write(f"{table}: {count} restored rows\n")
    assert int(query(dst,"SELECT count(*) FROM erp_stock_command_result r JOIN erp_stock_command c USING(branch_id,request_id) JOIN erp_journal j ON j.branch_id=r.branch_id AND j.journal_id=r.journal_id WHERE j.actor=c.requester_id AND j.source_event_id=r.source_id"))>0
    assert int(query(dst,"SELECT count(*) FROM platform_document d JOIN platform_document_print p USING(branch_id,document_id) JOIN platform_document_void v USING(branch_id,document_id) WHERE d.kind IN ('PR','PO','RR')"))>0
    assert int(query(dst,"SELECT count(*) FROM platform_attendance_decision d JOIN platform_attendance_correction c USING(branch_id,correction_id) WHERE d.approved AND d.approved_by<>c.requested_by"))>0
    assert int(query(dst,"SELECT count(*) FROM erp_supplier_return r JOIN erp_stock_movement m ON m.branch_id=r.branch_id AND m.movement_id=r.movement_id WHERE r.actor=m.actor AND r.source_id=m.event_source AND r.journal_id IS NOT DISTINCT FROM m.journal_id"))>0
    assert int(query(dst,"SELECT count(DISTINCT kind) FROM erp_procurement_batch"))==3
    for table in ("sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","sales_drawer_recovery_review","platform_recovery_proof"):
        count=int(query(dst,f"SELECT count(*) FROM {table}"))
        assert count>0,table
        f.write(f"{table}: {count} restored rows\n")
    assert int(query(dst,"SELECT count(*) FROM sales_delivery_recovery_resolution r JOIN sales_delivery_recovery_approval a USING(branch_id,approval_id) JOIN sales_delivery_recovery_review e ON e.branch_id=r.branch_id AND e.review_id=r.review_id WHERE a.consumed_at IS NOT NULL AND a.executor_id=r.executor_id AND e.observer_id<>a.approver_id AND e.observer_id<>r.executor_id"))>0
    assert int(query(dst,"SELECT count(*) FROM sales_drawer_recovery_review r JOIN sales_drawer_operation d USING(branch_id,operation_id) WHERE d.state='Pending' AND NOT EXISTS(SELECT 1 FROM sales_cash_movement m WHERE m.branch_id=r.branch_id AND m.source_id=r.operation_id) AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=r.branch_id AND j.source_event_id=r.operation_id)"))>0
    assert int(query(src,'SELECT count(*) FROM sessions WHERE NOT "Revoked"'))>0
    assert int(query(src,"SELECT count(*) FROM platform_device WHERE revoked_at IS NULL AND paired_at IS NOT NULL"))>0
    assert int(query(dst,'SELECT count(*) FROM sessions WHERE NOT "Revoked"'))==0
    assert int(query(dst,"SELECT count(*) FROM platform_device WHERE revoked_at IS NULL"))==0
    assert int(query(dst,"SELECT count(*) FROM platform_recovery_hold"))==1
    assert query(src,'SELECT count(*) FROM sessions')==query(dst,'SELECT count(*) FROM sessions')
    assert query(src,'SELECT count(*) FROM platform_device')==query(dst,'SELECT count(*) FROM platform_device')
    proofs=int(query(dst,"SELECT count(*) FROM platform_recovery_proof"))
    linked=int(query(dst,"""SELECT count(*) FROM platform_recovery_proof p JOIN mutation_receipts m ON m."BranchId"=p.branch_id AND m."SourceId"=p.source_id AND m."ActorId"=p.actor_id AND m."Operation"='sales.'||p.action||'.'||p.action AND m."Digest"=p.command_digest AND m."Result"=p.result_json AND m.recovery_xid=p.created_xid WHERE rf01_hash(p.command_json)=p.command_digest"""))
    assert proofs==linked and proofs>=4
    f.write(f"Canonical proofs/linked receipts: {proofs}/{linked}\n")
    for name,sql in [("source active sessions",'SELECT count(*) FROM sessions WHERE NOT "Revoked"'),("restored active sessions",'SELECT count(*) FROM sessions WHERE NOT "Revoked"'),("source active devices","SELECT count(*) FROM platform_device WHERE revoked_at IS NULL AND paired_at IS NOT NULL"),("restored active devices","SELECT count(*) FROM platform_device WHERE revoked_at IS NULL"),("restored recovery hold","SELECT count(*) FROM platform_recovery_hold")]:
        f.write(f"{name}: {int(query(src if name.startswith('source') else dst,sql))}\n")
    f.write("All restored credentials revoked; recovery hold active.\n")
print("Populated PostgreSQL backup/restore exact row hashes, tamper/source refusal and recovery fence PASS")
PY

# Only synthetic counts and deterministic hashes, no row values.
cat "$evidence/restore-row-hashes.txt"
