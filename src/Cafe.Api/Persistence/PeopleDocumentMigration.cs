using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002100_PeopleDocument")]
public sealed class PeopleDocumentMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
CREATE TABLE platform_employee(
 branch_id uuid NOT NULL REFERENCES branches("Id"),employee_id uuid NOT NULL,actor_id uuid NOT NULL,employee_code text NOT NULL CHECK(length(trim(employee_code)) BETWEEN 1 AND 40),display_name text NOT NULL CHECK(length(trim(display_name)) BETWEEN 1 AND 120),active boolean NOT NULL,version bigint NOT NULL CHECK(version>=0),
 PRIMARY KEY(branch_id,employee_id),UNIQUE(branch_id,actor_id),UNIQUE(branch_id,employee_code),FOREIGN KEY(branch_id,actor_id) REFERENCES branch_members("BranchId","ActorId"),FOREIGN KEY(actor_id) REFERENCES named_users("Id"));
CREATE TABLE platform_roster(
 branch_id uuid NOT NULL,roster_id uuid NOT NULL,employee_id uuid NOT NULL,starts_at timestamptz NOT NULL,ends_at timestamptz NOT NULL,cancelled boolean NOT NULL DEFAULT false,version bigint NOT NULL CHECK(version>=0),
 PRIMARY KEY(branch_id,roster_id),FOREIGN KEY(branch_id,employee_id) REFERENCES platform_employee,CHECK(ends_at>starts_at AND ends_at-starts_at<=interval '24 hours'),
 EXCLUDE USING gist(branch_id WITH =,employee_id WITH =,tstzrange(starts_at,ends_at,'[)') WITH &&) WHERE(NOT cancelled));
CREATE TABLE platform_attendance(
 branch_id uuid NOT NULL,attendance_id uuid NOT NULL,employee_id uuid NOT NULL,clock_in timestamptz NOT NULL,clock_out timestamptz,version bigint NOT NULL CHECK(version IN (0,1)),PRIMARY KEY(branch_id,attendance_id),
 FOREIGN KEY(branch_id,employee_id) REFERENCES platform_employee,CHECK((clock_out IS NULL)=(version=0)),CHECK(clock_out IS NULL OR clock_out>clock_in));
CREATE UNIQUE INDEX platform_one_open_attendance ON platform_attendance(branch_id,employee_id) WHERE clock_out IS NULL;
CREATE TABLE platform_attendance_correction(
 branch_id uuid NOT NULL,correction_id uuid NOT NULL,attendance_id uuid NOT NULL,requested_by uuid NOT NULL,proposed_in timestamptz NOT NULL,proposed_out timestamptz NOT NULL,reason text NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,correction_id),FOREIGN KEY(branch_id,attendance_id) REFERENCES platform_attendance,FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"),CHECK(proposed_out>proposed_in AND length(trim(reason)) BETWEEN 1 AND 500));
CREATE TABLE platform_attendance_decision(
 branch_id uuid NOT NULL,correction_id uuid NOT NULL,attendance_id uuid NOT NULL,approved_by uuid NOT NULL,approved boolean NOT NULL,reason text NOT NULL,decided_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,correction_id),FOREIGN KEY(branch_id,correction_id) REFERENCES platform_attendance_correction,FOREIGN KEY(branch_id,attendance_id) REFERENCES platform_attendance,FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"),CHECK(length(trim(reason)) BETWEEN 1 AND 500));
CREATE UNIQUE INDEX platform_one_approved_correction ON platform_attendance_decision(branch_id,attendance_id) WHERE approved;
CREATE TABLE platform_incident(
 branch_id uuid NOT NULL,incident_id uuid NOT NULL,employee_id uuid NOT NULL,reported_by uuid NOT NULL,category text NOT NULL,description text NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,incident_id),FOREIGN KEY(branch_id,employee_id) REFERENCES platform_employee,FOREIGN KEY(branch_id,reported_by) REFERENCES branch_members("BranchId","ActorId"),CHECK(length(trim(category)) BETWEEN 1 AND 80 AND length(trim(description)) BETWEEN 1 AND 1000));
CREATE TABLE platform_document(
 branch_id uuid NOT NULL REFERENCES branches("Id"),document_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('PR','PO','RR','AP','AR','Allocation','Expense','StockCount')),source_id uuid NOT NULL,series text NOT NULL CHECK(length(trim(series)) BETWEEN 1 AND 20),number bigint NOT NULL CHECK(number>0),snapshot_json text NOT NULL CHECK(jsonb_typeof(snapshot_json::jsonb)='object'),issued_by uuid NOT NULL,issued_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,document_id),UNIQUE(branch_id,kind,source_id),UNIQUE(branch_id,series,number),FOREIGN KEY(branch_id,issued_by) REFERENCES branch_members("BranchId","ActorId"));
CREATE TABLE platform_document_void(
 branch_id uuid NOT NULL,document_id uuid NOT NULL,actor uuid NOT NULL,reason text NOT NULL,created_at timestamptz NOT NULL,PRIMARY KEY(branch_id,document_id),
 FOREIGN KEY(branch_id,document_id) REFERENCES platform_document,FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),CHECK(length(trim(reason)) BETWEEN 1 AND 500));
CREATE TABLE platform_document_print(
 branch_id uuid NOT NULL,print_id uuid NOT NULL,document_id uuid NOT NULL,actor uuid NOT NULL,reason text NOT NULL,sha256 text NOT NULL CHECK(sha256 ~ '^[A-F0-9]{64}$'),created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,print_id),FOREIGN KEY(branch_id,document_id) REFERENCES platform_document,FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),CHECK(length(trim(reason)) BETWEEN 1 AND 500));
CREATE FUNCTION platform_guard_attendance() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Attendance history immutable'; END IF;
 IF OLD.clock_out IS NOT NULL OR NEW.clock_out IS NULL OR NEW.version<>OLD.version+1 OR (to_jsonb(NEW)-ARRAY['clock_out','version'])<>(to_jsonb(OLD)-ARRAY['clock_out','version']) THEN RAISE EXCEPTION 'Invalid attendance close'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER platform_attendance_guard BEFORE UPDATE OR DELETE ON platform_attendance FOR EACH ROW EXECUTE FUNCTION platform_guard_attendance();
CREATE FUNCTION platform_guard_correction_decision() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM platform_attendance_correction c JOIN platform_attendance a USING(branch_id,attendance_id) JOIN platform_employee e USING(branch_id,employee_id)
 WHERE c.branch_id=NEW.branch_id AND c.correction_id=NEW.correction_id AND c.attendance_id=NEW.attendance_id AND c.requested_by<>NEW.approved_by AND e.actor_id<>NEW.approved_by AND a.clock_out IS NOT NULL)
 THEN RAISE EXCEPTION 'Independent closed attendance correction required'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER platform_correction_decision_guard BEFORE INSERT ON platform_attendance_decision FOR EACH ROW EXECUTE FUNCTION platform_guard_correction_decision();
CREATE TRIGGER platform_attendance_correction_immutable BEFORE UPDATE OR DELETE ON platform_attendance_correction FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_attendance_decision_immutable BEFORE UPDATE OR DELETE ON platform_attendance_decision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_incident_immutable BEFORE UPDATE OR DELETE ON platform_incident FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_immutable BEFORE UPDATE OR DELETE ON platform_document FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_void_immutable BEFORE UPDATE OR DELETE ON platform_document_void FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_print_immutable BEFORE UPDATE OR DELETE ON platform_document_print FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_employee_no_truncate BEFORE TRUNCATE ON platform_employee FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_roster_no_truncate BEFORE TRUNCATE ON platform_roster FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_attendance_no_truncate BEFORE TRUNCATE ON platform_attendance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_attendance_correction_no_truncate BEFORE TRUNCATE ON platform_attendance_correction FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_attendance_decision_no_truncate BEFORE TRUNCATE ON platform_attendance_decision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_incident_no_truncate BEFORE TRUNCATE ON platform_incident FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_no_truncate BEFORE TRUNCATE ON platform_document FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_void_no_truncate BEFORE TRUNCATE ON platform_document_void FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER platform_document_print_no_truncate BEFORE TRUNCATE ON platform_document_print FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
