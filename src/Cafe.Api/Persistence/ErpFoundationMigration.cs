using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000300_ErpFoundation")]
public sealed class ErpFoundationMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 CREATE TABLE erp_stock_balance (
 branch_id uuid NOT NULL REFERENCES branches("Id"), location_id uuid NOT NULL, item_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL, reserved numeric(24,6) NOT NULL, allocated numeric(24,6) NOT NULL,
 value_centavos bigint NOT NULL, version bigint NOT NULL, PRIMARY KEY(branch_id,location_id,item_id),
 CHECK(quantity>=0 AND reserved>=0 AND allocated>=0 AND quantity>=reserved+allocated AND value_centavos>=0 AND version>=0),
 CHECK(quantity<>0 OR value_centavos=0));
 CREATE TABLE erp_stock_reservation (
 branch_id uuid NOT NULL, order_id uuid NOT NULL, location_id uuid NOT NULL, item_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL, consumed numeric(24,6) NOT NULL DEFAULT 0, released numeric(24,6) NOT NULL DEFAULT 0,
 recipe_snapshot text NOT NULL, PRIMARY KEY(branch_id,order_id,location_id,item_id),
 FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
 CHECK(quantity>0 AND consumed>=0 AND released>=0 AND consumed+released<=quantity));
 CREATE TABLE erp_stock_movement (
 branch_id uuid NOT NULL, movement_id uuid NOT NULL, location_id uuid NOT NULL, item_id uuid NOT NULL,
 event_source uuid NOT NULL, effect_kind text NOT NULL, quantity_delta numeric(24,6) NOT NULL,
 reserved_delta numeric(24,6) NOT NULL, value_delta_centavos bigint NOT NULL, resulting_version bigint NOT NULL CHECK(resulting_version>0),
 original_movement_id uuid NULL, actor uuid NOT NULL, occurred_at timestamptz NOT NULL, reason text NOT NULL,
 PRIMARY KEY(branch_id,movement_id), FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
 FOREIGN KEY(branch_id,original_movement_id) REFERENCES erp_stock_movement(branch_id,movement_id),
 UNIQUE(branch_id,event_source,effect_kind,location_id,item_id), UNIQUE(branch_id,location_id,item_id,resulting_version));
 CREATE TRIGGER erp_stock_immutable BEFORE UPDATE OR DELETE ON erp_stock_movement FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_stock_no_truncate BEFORE TRUNCATE ON erp_stock_movement FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE erp_operation_receipt (
 branch_id uuid NOT NULL REFERENCES branches("Id"), operation text NOT NULL, source_event_id uuid NOT NULL,
 digest text NOT NULL CHECK(length(digest)=64), result text NOT NULL, actor uuid NOT NULL, created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,operation,source_event_id));
 CREATE TRIGGER erp_receipt_immutable BEFORE UPDATE OR DELETE ON erp_operation_receipt FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE erp_account (
 branch_id uuid NOT NULL REFERENCES branches("Id"), account_id uuid NOT NULL, code text NOT NULL,
 active boolean NOT NULL, classification text NOT NULL, control_mapping text NULL,
 PRIMARY KEY(branch_id,account_id), UNIQUE(branch_id,code));
 CREATE TABLE erp_period (
 branch_id uuid NOT NULL REFERENCES branches("Id"), period_id uuid NOT NULL, start_date date NOT NULL,
 end_date date NOT NULL, locked boolean NOT NULL, version bigint NOT NULL CHECK(version>=0),
 PRIMARY KEY(branch_id,period_id), CHECK(start_date<=end_date));
 CREATE EXTENSION IF NOT EXISTS btree_gist;
 ALTER TABLE erp_period ADD CONSTRAINT erp_period_no_overlap EXCLUDE USING gist (branch_id WITH =, daterange(start_date,end_date,'[]') WITH &&);
 CREATE TABLE erp_journal (
 branch_id uuid NOT NULL, journal_id uuid NOT NULL, period_id uuid NOT NULL, source_event_id uuid NOT NULL,
 posting_type text NOT NULL, business_date date NOT NULL, actor uuid NOT NULL, created_at timestamptz NOT NULL,
 reversal_of uuid NULL, created_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
 PRIMARY KEY(branch_id,journal_id), FOREIGN KEY(branch_id,period_id) REFERENCES erp_period,
 FOREIGN KEY(branch_id,reversal_of) REFERENCES erp_journal(branch_id,journal_id),
 UNIQUE(branch_id,source_event_id,posting_type), CHECK(reversal_of IS NULL OR reversal_of<>journal_id));
 CREATE UNIQUE INDEX erp_one_full_reversal ON erp_journal(branch_id,reversal_of) WHERE reversal_of IS NOT NULL;
 CREATE TABLE erp_journal_line (
 branch_id uuid NOT NULL, journal_id uuid NOT NULL, line_no integer NOT NULL CHECK(line_no>0), account_id uuid NOT NULL,
 debit_centavos bigint NOT NULL, credit_centavos bigint NOT NULL,
 PRIMARY KEY(branch_id,journal_id,line_no), FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
 FOREIGN KEY(branch_id,account_id) REFERENCES erp_account,
 CHECK((debit_centavos>0 AND credit_centavos=0) OR (credit_centavos>0 AND debit_centavos=0)));
 CREATE FUNCTION erp_guard_post() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 PERFORM 1 FROM erp_period WHERE branch_id=NEW.branch_id AND period_id=NEW.period_id AND NOT locked AND NEW.business_date BETWEEN start_date AND end_date FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Missing, locked or wrong accounting period'; END IF;
 IF NEW.created_xid<>pg_current_xact_id() THEN RAISE EXCEPTION 'Invalid journal transaction'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_guard_post BEFORE INSERT ON erp_journal FOR EACH ROW EXECUTE FUNCTION erp_guard_post();
 CREATE FUNCTION erp_guard_line() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 PERFORM 1 FROM erp_journal WHERE branch_id=NEW.branch_id AND journal_id=NEW.journal_id AND created_xid=pg_current_xact_id();
 IF NOT FOUND THEN RAISE EXCEPTION 'Posted journal is sealed'; END IF;
 PERFORM 1 FROM erp_account WHERE branch_id=NEW.branch_id AND account_id=NEW.account_id AND active FOR SHARE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Missing or inactive account'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_guard_line BEFORE INSERT ON erp_journal_line FOR EACH ROW EXECUTE FUNCTION erp_guard_line();
 CREATE FUNCTION erp_require_balanced() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE d numeric; c numeric;
 BEGIN
 SELECT coalesce(sum(debit_centavos),0),coalesce(sum(credit_centavos),0) INTO d,c FROM erp_journal_line WHERE branch_id=NEW.branch_id AND journal_id=NEW.journal_id;
 IF d=0 OR d<>c THEN RAISE EXCEPTION 'Journal must be nonzero and balanced'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER erp_require_balanced AFTER INSERT ON erp_journal DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_require_balanced();
 CREATE TRIGGER erp_journal_immutable BEFORE UPDATE OR DELETE ON erp_journal FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_line_immutable BEFORE UPDATE OR DELETE ON erp_journal_line FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_journal_no_truncate BEFORE TRUNCATE ON erp_journal FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_line_no_truncate BEFORE TRUNCATE ON erp_journal_line FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified backup.");
}
