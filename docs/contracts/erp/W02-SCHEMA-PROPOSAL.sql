-- W02 proposed DDL, NOT a migration. W04 must review, register and add branch/item/location FKs
-- against its authoritative registry. No application startup schema creation.
CREATE TABLE erp_stock_balance (
 branch_id uuid NOT NULL, location_id uuid NOT NULL,item_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL CHECK(quantity>=0),reserved numeric(24,6) NOT NULL CHECK(reserved>=0),
 allocated numeric(24,6) NOT NULL CHECK(allocated>=0),value_centavos bigint NOT NULL CHECK(value_centavos>=0),
 version bigint NOT NULL CHECK(version>=0),
 PRIMARY KEY(branch_id,location_id,item_id),CHECK(quantity>=reserved+allocated),CHECK(quantity<>0 OR value_centavos=0)
);
CREATE TABLE erp_reservation_order (
 branch_id uuid NOT NULL,order_id uuid NOT NULL,snapshot_id uuid NOT NULL,confirmation_source uuid NOT NULL,
 state text NOT NULL CHECK(state IN ('reserved','consumed','released')),
 PRIMARY KEY(branch_id,order_id),UNIQUE(branch_id,confirmation_source)
);
CREATE TABLE erp_stock_reservation (
 branch_id uuid NOT NULL,order_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL CHECK(quantity>0),consumed numeric(24,6) NOT NULL CHECK(consumed>=0),
 released numeric(24,6) NOT NULL CHECK(released>=0),CHECK(consumed+released<=quantity),
 PRIMARY KEY(branch_id,order_id,location_id,item_id),
 FOREIGN KEY(branch_id,order_id) REFERENCES erp_reservation_order(branch_id,order_id),
 FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance(branch_id,location_id,item_id)
);
CREATE TABLE erp_operation_receipt (
 branch_id uuid NOT NULL,operation text NOT NULL,source_event_id uuid NOT NULL,digest text NOT NULL,
 result text NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,operation,source_event_id)
);
CREATE TABLE erp_account (
 branch_id uuid NOT NULL,account_id uuid NOT NULL,code text NOT NULL,active boolean NOT NULL,
 PRIMARY KEY(branch_id,account_id),UNIQUE(branch_id,code)
);
CREATE TABLE erp_posting_map (
 branch_id uuid NOT NULL,posting_type text NOT NULL,debit_account_id uuid NOT NULL,credit_account_id uuid NOT NULL,
 policy_approved boolean NOT NULL DEFAULT false,
 PRIMARY KEY(branch_id,posting_type),CHECK(debit_account_id<>credit_account_id),
 FOREIGN KEY(branch_id,debit_account_id) REFERENCES erp_account(branch_id,account_id),
 FOREIGN KEY(branch_id,credit_account_id) REFERENCES erp_account(branch_id,account_id)
);
CREATE TABLE erp_period (
 branch_id uuid NOT NULL,period_id uuid NOT NULL,start_date date NOT NULL,end_date date NOT NULL,
 locked boolean NOT NULL DEFAULT false,PRIMARY KEY(branch_id,period_id),CHECK(start_date<=end_date)
);
-- W04 must enforce nonoverlapping periods (exclusion constraint or serialized creation).
CREATE TABLE erp_journal (
 branch_id uuid NOT NULL,journal_id uuid NOT NULL,period_id uuid NOT NULL,source_event_id uuid NOT NULL,
 subject_id uuid NOT NULL,posting_type text NOT NULL,business_date date NOT NULL,actor uuid NOT NULL,
 created_at timestamptz NOT NULL,created_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),reversal_of uuid,approval_id uuid,approved_by uuid,reason text NOT NULL,
 PRIMARY KEY(branch_id,journal_id),UNIQUE(branch_id,source_event_id,posting_type),
 FOREIGN KEY(branch_id,period_id) REFERENCES erp_period(branch_id,period_id),
 FOREIGN KEY(branch_id,reversal_of) REFERENCES erp_journal(branch_id,journal_id),
 CHECK((approval_id IS NULL)=(approved_by IS NULL)),CHECK(approved_by IS NULL OR approved_by<>actor)
);
CREATE UNIQUE INDEX erp_single_reversal ON erp_journal(branch_id,reversal_of) WHERE reversal_of IS NOT NULL;
CREATE UNIQUE INDEX erp_single_journal_approval ON erp_journal(branch_id,approval_id) WHERE approval_id IS NOT NULL;
CREATE TABLE erp_journal_line (
 branch_id uuid NOT NULL,journal_id uuid NOT NULL,line_no integer NOT NULL CHECK(line_no>0),account_id uuid NOT NULL,
 debit_centavos bigint NOT NULL CHECK(debit_centavos>=0),credit_centavos bigint NOT NULL CHECK(credit_centavos>=0),
 PRIMARY KEY(branch_id,journal_id,line_no),CHECK((debit_centavos>0)<>(credit_centavos>0)),
 FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id),
 FOREIGN KEY(branch_id,account_id) REFERENCES erp_account(branch_id,account_id)
);
CREATE TABLE erp_stock_movement (
 branch_id uuid NOT NULL,movement_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
 event_source uuid NOT NULL,subject_id uuid NOT NULL,effect_kind text NOT NULL,
 quantity_delta numeric(24,6) NOT NULL,reserved_delta numeric(24,6) NOT NULL,value_delta_centavos bigint NOT NULL,
 resulting_version bigint NOT NULL CHECK(resulting_version>0),original_movement_id uuid,journal_id uuid,
 approval_id uuid,approved_by uuid,reason text NOT NULL,actor uuid NOT NULL,occurred_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,movement_id),UNIQUE(branch_id,event_source,effect_kind,location_id,item_id),
 UNIQUE(branch_id,location_id,item_id,resulting_version),
 FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance(branch_id,location_id,item_id),
 FOREIGN KEY(branch_id,original_movement_id) REFERENCES erp_stock_movement(branch_id,movement_id),
 FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id),
 CHECK(effect_kind IN ('receive','reserve','consume','release','return')),
 CHECK((effect_kind='return')=(original_movement_id IS NOT NULL)),
 CHECK((approval_id IS NULL)=(approved_by IS NULL)),CHECK(approved_by IS NULL OR approved_by<>actor)
);
CREATE UNIQUE INDEX erp_single_stock_return ON erp_stock_movement(branch_id,original_movement_id) WHERE effect_kind='return';
CREATE UNIQUE INDEX erp_single_return_approval ON erp_stock_movement(branch_id,approval_id) WHERE approval_id IS NOT NULL;
CREATE FUNCTION erp_deny_mutation() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'Immutable ERP history'; END; $$;
CREATE TRIGGER erp_immutable_receipt BEFORE UPDATE OR DELETE ON erp_operation_receipt FOR EACH ROW EXECUTE FUNCTION erp_deny_mutation();
CREATE TRIGGER erp_immutable_movement BEFORE UPDATE OR DELETE ON erp_stock_movement FOR EACH ROW EXECUTE FUNCTION erp_deny_mutation();
CREATE TRIGGER erp_immutable_journal BEFORE UPDATE OR DELETE ON erp_journal FOR EACH ROW EXECUTE FUNCTION erp_deny_mutation();
CREATE TRIGGER erp_immutable_journal_line BEFORE UPDATE OR DELETE ON erp_journal_line FOR EACH ROW EXECUTE FUNCTION erp_deny_mutation();
-- Deferred validation sees all lines at commit, including a header inserted without lines.
CREATE FUNCTION erp_check_journal_balance() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE n bigint; d numeric; c numeric;
BEGIN
 SELECT count(*),coalesce(sum(debit_centavos),0),coalesce(sum(credit_centavos),0) INTO n,d,c
 FROM erp_journal_line WHERE branch_id=NEW.branch_id AND journal_id=NEW.journal_id;
 IF n<2 OR d<=0 OR d<>c THEN RAISE EXCEPTION 'Unbalanced ERP journal'; END IF;
 RETURN NULL;
END; $$;
CREATE CONSTRAINT TRIGGER erp_check_header AFTER INSERT ON erp_journal DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_journal_balance();
CREATE CONSTRAINT TRIGGER erp_check_lines AFTER INSERT ON erp_journal_line DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_journal_balance();
-- Reject additions to a previously committed journal, not just updates/deletes.
CREATE FUNCTION erp_check_journal_insert() RETURNS trigger LANGUAGE plpgsql AS $
BEGIN
 IF NOT EXISTS (SELECT 1 FROM erp_journal WHERE branch_id=NEW.branch_id AND journal_id=NEW.journal_id AND created_xid=pg_current_xact_id()) THEN
  RAISE EXCEPTION 'Cannot append to committed journal';
 END IF;
 RETURN NEW;
END; $;
CREATE TRIGGER erp_journal_seal BEFORE INSERT ON erp_journal_line FOR EACH ROW EXECUTE FUNCTION erp_check_journal_insert();
