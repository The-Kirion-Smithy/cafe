-- 20261130002600 HistoricalDrawerAccounting, review candidate.
-- DO NOT execute until W01/W02/R01 exact concurrence and adapter integration.
-- This packet is deliberately not registered in EF or sourced by any workflow.
-- All existing migration files remain immutable.
CREATE TABLE public.platform_historical_fence(
 singleton boolean PRIMARY KEY CHECK(singleton),
 version bigint NOT NULL CHECK(version>=0));
INSERT INTO public.platform_historical_fence VALUES(true,0);
REVOKE ALL ON public.platform_historical_fence FROM PUBLIC;

-- Write rather than merely lock the singleton: a stale SERIALIZABLE waiter
-- fails with 40001 rather than proceeding on an obsolete MVCC snapshot.
CREATE FUNCTION public.historical_fence_begin() RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 UPDATE public.platform_historical_fence SET version=version+1 WHERE singleton;
 IF NOT FOUND THEN RAISE EXCEPTION 'Historical authority fence absent'; END IF;
END $$;
REVOKE ALL ON FUNCTION public.historical_fence_begin() FROM PUBLIC;
DO $$ BEGIN IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_runtime') THEN GRANT EXECUTE ON FUNCTION public.historical_fence_begin() TO cafe_runtime; END IF; END $$;

CREATE FUNCTION public.historical_fence_change() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 PERFORM public.historical_fence_begin();
 RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION public.historical_fence_change() FROM PUBLIC;
DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['sessions','named_users','branch_members','branch_roles',
  'role_assignments','role_permissions','branch_features','platform_device',
  'erp_posting_map','erp_period','erp_account','platform_recovery_hold',
  'sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_register','sales_drawer_recovery_review']
 LOOP
  EXECUTE format('CREATE TRIGGER aa_historical_authority_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON public.%I FOR EACH STATEMENT EXECUTE FUNCTION public.historical_fence_change()',t);
 END LOOP;
END $$;

CREATE FUNCTION public.historical_named_grant(b uuid,a uuid,act text) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,public AS $$
 SELECT EXISTS(SELECT 1 FROM public.named_users u JOIN public.branch_members m ON m."ActorId"=u."Id"
 JOIN public.role_assignments r ON r."ActorId"=u."Id" AND r."BranchId"=m."BranchId"
 JOIN public.role_permissions p ON p."BranchId"=r."BranchId" AND p."RoleId"=r."RoleId"
 JOIN public.branch_features f ON f."BranchId"=m."BranchId" AND f."Feature"='sales'
 WHERE u."Id"=a AND m."BranchId"=b AND m."Enabled" AND f."Enabled"
 AND p."Feature"='sales' AND p."Action"=act)
 AND NOT EXISTS(SELECT 1 FROM public.platform_recovery_hold);
$$;
REVOKE ALL ON FUNCTION public.historical_named_grant(uuid,uuid,text) FROM PUBLIC;
CREATE FUNCTION public.historical_device_authorized(b uuid,a uuid,terminal uuid,at_time timestamptz) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,public AS $$
 SELECT CASE WHEN terminal IS NULL AND NOT EXISTS(SELECT 1 FROM public.platform_device d WHERE d.branch_id=b AND d.actor_id=a) THEN true
 ELSE EXISTS(SELECT 1 FROM public.platform_device d JOIN public.sales_register r USING(branch_id,terminal_id)
 JOIN public.role_assignments x ON x."BranchId"=d.branch_id AND x."ActorId"=d.actor_id
 JOIN public.role_permissions p ON p."BranchId"=x."BranchId" AND p."RoleId"=x."RoleId"
 JOIN public.branch_features f ON f."BranchId"=d.branch_id AND f."Feature"='platform'
 WHERE d.branch_id=b AND d.actor_id=a AND (terminal IS NULL OR d.terminal_id=terminal)
 AND d.paired_at IS NOT NULL AND d.paired_at<=at_time AND d.paired_at>at_time-interval '30 days'
 AND d.revoked_at IS NULL AND r.enabled AND f."Enabled" AND p."Feature"='platform' AND p."Action"='device.pair') END;
$$;
REVOKE ALL ON FUNCTION public.historical_device_authorized(uuid,uuid,uuid,timestamptz) FROM PUBLIC;

CREATE FUNCTION public.historical_named_session(b uuid,a uuid,s uuid,act text,at_time timestamptz) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,public AS $$
 SELECT public.historical_named_grant(b,a,act)
 AND EXISTS(SELECT 1 FROM public.sessions x WHERE x."Id"=s AND x."ActorId"=a
 AND NOT x."Revoked" AND x."ExpiresAt">at_time)
 AND public.historical_device_authorized(b,a,NULL,at_time);
$$;
REVOKE ALL ON FUNCTION public.historical_named_session(uuid,uuid,uuid,text,timestamptz) FROM PUBLIC;

-- Internal framing primitive. Domain-specific typed callers below fix field order.
CREATE FUNCTION public.historical_frame(domain_name text,fields text[]) RETURNS bytea
LANGUAGE plpgsql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
DECLARE field text; encoded bytea; result bytea;
BEGIN
 IF domain_name NOT IN ('cafe.drawer.mapping.v1','cafe.drawer.plan.v1','cafe.drawer.command.v1','cafe.drawer.attestation.v1','cafe.drawer.vector.v1')
 THEN RAISE EXCEPTION 'Unknown canonical domain'; END IF;
 result:=convert_to(domain_name||chr(10),'UTF8');
 FOREACH field IN ARRAY fields LOOP
  IF field IS NULL THEN result:=result||convert_to('-1:','UTF8');
  ELSE encoded:=convert_to(field,'UTF8');
   result:=result||convert_to(octet_length(encoded)::text||':','UTF8')||encoded;
  END IF;
 END LOOP;
 RETURN result;
END $$;
REVOKE ALL ON FUNCTION public.historical_frame(text,text[]) FROM PUBLIC;
CREATE FUNCTION public.historical_hash(bytes bytea) RETURNS text
LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT upper(encode(sha256(bytes),'hex'));
$$;
REVOKE ALL ON FUNCTION public.historical_hash(bytea) FROM PUBLIC;

-- Nullable tags, no historical backfill. Assignment is trigger-owned.
ALTER TABLE public.sales_approval ADD COLUMN historical_consumed_xid xid8;
ALTER TABLE public.sales_drawer_operation ADD COLUMN historical_intent_xid xid8,
 ADD COLUMN historical_applied_xid xid8;
ALTER TABLE public.sales_cash_movement ADD COLUMN historical_effect_xid xid8;

CREATE TABLE public.erp_drawer_mapping_evidence(
 branch_id uuid NOT NULL, mapping_evidence_id uuid NOT NULL, operation_id uuid NOT NULL,
 original_approval_id uuid NOT NULL, original_approval_digest text NOT NULL CHECK(original_approval_digest~'^[A-F0-9]{64}$'),
 original_approval_preimage text NOT NULL CHECK(jsonb_typeof(original_approval_preimage::jsonb)='object'),
 pending_intent_digest text NOT NULL CHECK(pending_intent_digest~'^[A-F0-9]{64}$'),
 pending_intent_preimage text NOT NULL CHECK(jsonb_typeof(pending_intent_preimage::jsonb)='object'),
 shift_id uuid NOT NULL,drawer_id uuid NOT NULL,terminal_id uuid NOT NULL,original_actor_id uuid NOT NULL,
 initiating_session_id uuid NOT NULL, original_approver_id uuid NOT NULL, original_approver_session_id uuid NOT NULL,
 custody_epoch bigint NOT NULL CHECK(custody_epoch>0),
 v0 bigint NOT NULL CHECK(v0>=1 AND v0<9223372036854775807), v1 bigint NOT NULL CHECK(v1=v0+1),
 original_business_date date NOT NULL,kind text NOT NULL CHECK(kind IN ('CashIn','CashOut','Drop','Expense')),
 amount_centavos bigint NOT NULL CHECK(amount_centavos>0),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
 posting_type text NOT NULL CHECK(posting_type=CASE kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END),
 debit_account_id uuid NOT NULL,credit_account_id uuid NOT NULL,drawer_control_id uuid NOT NULL,
 issuer_code text NOT NULL CHECK(issuer_code='cafe.central.drawer-mapping.v1'),
 proof_kind text NOT NULL CHECK(proof_kind='ContemporaneousSnapshot'),
 proof_reference text NOT NULL CHECK(proof_reference='intent:'||operation_id::text),
 proof_content_sha256 text NOT NULL CHECK(proof_content_sha256~'^[A-F0-9]{64}$'),
 mapping_digest text NOT NULL CHECK(mapping_digest~'^[A-F0-9]{64}$'),
 verified_by uuid CHECK(verified_by IS NULL),attested_at timestamptz NOT NULL,
 canonical_version integer NOT NULL CHECK(canonical_version=1),created_xid xid8 NOT NULL,
 PRIMARY KEY(branch_id,mapping_evidence_id),UNIQUE(branch_id,operation_id),UNIQUE(branch_id,original_approval_id),
 UNIQUE(branch_id,operation_id,mapping_evidence_id),
 FOREIGN KEY(branch_id,operation_id) REFERENCES public.sales_drawer_operation,
 FOREIGN KEY(branch_id,original_approval_id) REFERENCES public.sales_approval,
 FOREIGN KEY(branch_id,shift_id,custody_epoch,original_actor_id,terminal_id) REFERENCES public.sales_shift(branch_id,shift_id,custody_epoch,cashier_id,terminal_id),
 FOREIGN KEY(initiating_session_id,original_actor_id) REFERENCES public.sessions("Id","ActorId"),
 FOREIGN KEY(original_approver_session_id,original_approver_id) REFERENCES public.sessions("Id","ActorId"),
 FOREIGN KEY(branch_id,debit_account_id) REFERENCES public.erp_account,
 FOREIGN KEY(branch_id,credit_account_id) REFERENCES public.erp_account,
 FOREIGN KEY(branch_id,drawer_control_id) REFERENCES public.erp_account,
 CHECK(original_actor_id<>original_approver_id AND initiating_session_id<>original_approver_session_id),
 CHECK(debit_account_id<>credit_account_id AND drawer_control_id=CASE WHEN kind='CashIn' THEN debit_account_id ELSE credit_account_id END));
CREATE TRIGGER historical_mapping_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON public.erp_drawer_mapping_evidence FOR EACH STATEMENT EXECUTE FUNCTION public.prevent_audit_mutation();
REVOKE ALL ON public.erp_drawer_mapping_evidence FROM PUBLIC;

CREATE FUNCTION public.historical_attestation(m public.erp_drawer_mapping_evidence) RETURNS bytea
LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT public.historical_frame('cafe.drawer.attestation.v1',ARRAY[
 m.branch_id::text,m.mapping_evidence_id::text,m.operation_id::text,m.original_approval_id::text,
 m.original_approval_digest,m.pending_intent_digest,m.shift_id::text,m.drawer_id::text,m.terminal_id::text,
 m.original_actor_id::text,m.initiating_session_id::text,m.original_approver_id::text,m.original_approver_session_id::text,
 m.custody_epoch::text,m.v0::text,m.v1::text,to_char(m.original_business_date,'YYYY-MM-DD'),m.kind,m.amount_centavos::text,m.reason,
 m.posting_type,m.debit_account_id::text,m.credit_account_id::text,m.drawer_control_id::text,
 m.mapping_evidence_id::text,m.issuer_code,to_char(m.attested_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')]);
$$;
CREATE FUNCTION public.historical_mapping(m public.erp_drawer_mapping_evidence) RETURNS bytea
LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT public.historical_frame('cafe.drawer.mapping.v1',ARRAY[
 m.branch_id::text,m.mapping_evidence_id::text,m.operation_id::text,m.original_approval_id::text,
 m.original_approval_digest,m.posting_type,to_char(m.original_business_date,'YYYY-MM-DD'),m.mapping_evidence_id::text,
 m.debit_account_id::text,m.credit_account_id::text,m.drawer_control_id::text,m.proof_kind,m.proof_reference,
 m.proof_content_sha256,m.original_actor_id::text,m.issuer_code,NULL::text,
 to_char(m.attested_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')]);
$$;
REVOKE ALL ON FUNCTION public.historical_attestation(public.erp_drawer_mapping_evidence),public.historical_mapping(public.erp_drawer_mapping_evidence) FROM PUBLIC;

-- Existing approval guard compares the entire row except consumed_at. The new
-- tag is assigned by a separately ordered AFTER guard? BEFORE order matters:
-- sales_approval_guard runs first (s < zz), then the DB assigns the tag.
CREATE FUNCTION public.historical_original_tag() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 IF TG_TABLE_NAME='sales_approval' THEN
  IF TG_OP='INSERT' THEN NEW.historical_consumed_xid:=NULL;
  ELSE NEW.historical_consumed_xid:=CASE WHEN NEW.action='cash-operation' AND OLD.consumed_at IS NULL AND NEW.consumed_at IS NOT NULL THEN pg_current_xact_id() ELSE OLD.historical_consumed_xid END; END IF;
 ELSE
  IF TG_OP='INSERT' THEN
   NEW.historical_intent_xid:=CASE WHEN NEW.finance_required THEN pg_current_xact_id() ELSE NULL END;
   NEW.historical_applied_xid:=NULL;
  ELSE
   NEW.historical_intent_xid:=OLD.historical_intent_xid;
   NEW.historical_applied_xid:=CASE WHEN OLD.state='Pending' AND NEW.state='Applied' AND OLD.historical_intent_xid IS NOT NULL AND EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval a WHERE a.branch_id=OLD.branch_id AND a.operation_id=OLD.operation_id AND a.consumed_xid=pg_current_xact_id()) THEN pg_current_xact_id() ELSE OLD.historical_applied_xid END;
  END IF;
 END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_original_tag() FROM PUBLIC;
CREATE TRIGGER zz_historical_original_tag BEFORE INSERT OR UPDATE ON public.sales_approval FOR EACH ROW EXECUTE FUNCTION public.historical_original_tag();
CREATE TRIGGER zz_historical_original_tag BEFORE INSERT OR UPDATE ON public.sales_drawer_operation FOR EACH ROW EXECUTE FUNCTION public.historical_original_tag();


CREATE FUNCTION public.historical_preflight_capture(b uuid,a uuid,s uuid,shift uuid,context_version bigint,operation_kind text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE sh public.sales_shift%ROWTYPE; map public.erp_posting_map%ROWTYPE; drawer public.erp_posting_map%ROWTYPE; posting text; n integer; t timestamptz;
BEGIN
 IF b IS NULL OR a IS NULL OR s IS NULL OR shift IS NULL OR context_version IS NULL OR operation_kind IS NULL OR context_version<1 OR context_version=9223372036854775807 THEN RAISE EXCEPTION 'Invalid historical preflight'; END IF;
 PERFORM public.historical_fence_begin();
 PERFORM 1 FROM public.branches WHERE "Id"=b FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Branch absent'; END IF;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=shift FOR UPDATE;
 t:=clock_timestamp();
 IF sh.state<>'Open' OR sh.version<>context_version OR sh.cashier_id<>a
 OR EXISTS(SELECT 1 FROM public.platform_recovery_hold)
 OR NOT EXISTS(SELECT 1 FROM public.named_users u JOIN public.sessions x ON x."ActorId"=u."Id" WHERE u."Id"=a AND x."Id"=s AND NOT x."Revoked" AND x."ExpiresAt">t)
 OR NOT public.platform_recovery_grant(b,a,'drawer-operation-intent')
 OR NOT public.historical_device_authorized(b,a,sh.terminal_id,t)
 THEN RAISE EXCEPTION 'Historical preflight authority invalid'; END IF;
 posting:=CASE operation_kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END;
 IF posting IS NULL THEN RAISE EXCEPTION 'Invalid drawer kind'; END IF;
 PERFORM 1 FROM public.erp_period x WHERE x.branch_id=b AND NOT x.locked AND sh.business_date BETWEEN x.start_date AND x.end_date FOR SHARE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Original intent requires open period'; END IF;
 PERFORM 1 FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type IN (posting,'tender_cash') ORDER BY x.posting_type FOR SHARE;
 SELECT * INTO STRICT map FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type=posting AND x.policy_approved;
 SELECT * INTO STRICT drawer FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type='tender_cash' AND x.policy_approved;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(map.debit_account_id,map.credit_account_id,drawer.debit_account_id,drawer.credit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 IF map.debit_account_id=map.credit_account_id OR drawer.debit_account_id=drawer.credit_account_id
 OR drawer.debit_account_id<>(CASE WHEN operation_kind='CashIn' THEN map.debit_account_id ELSE map.credit_account_id END)
 OR NOT EXISTS(SELECT 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id=map.debit_account_id AND x.active)
 OR NOT EXISTS(SELECT 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id=map.credit_account_id AND x.active)
 OR NOT EXISTS(SELECT 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id=drawer.credit_account_id AND x.active)
 THEN RAISE EXCEPTION 'Historical preflight map invalid'; END IF;
END $$;
REVOKE ALL ON FUNCTION public.historical_preflight_capture(uuid,uuid,uuid,uuid,bigint,text) FROM PUBLIC;

-- No caller-provided account, mapping UUID, issuer, time or xid.
-- Raw approval preimage is an explicit proposed DTO addition: its exact bytes
-- must match the legacy approval digest as well as the persisted typed fields.
CREATE FUNCTION public.historical_capture(b uuid,a uuid,s uuid,op uuid,approval uuid,context_version bigint,
 approval_digest text,intent_digest text,intent_preimage text,approval_preimage text)
RETURNS TABLE(mapping_evidence_id uuid,mapping_digest text,canonical_version integer)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE; ap public.sales_approval%ROWTYPE;
 ctx public.sales_approval_context%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE; map public.erp_posting_map%ROWTYPE;
 drawer public.erp_posting_map%ROWTYPE; t timestamptz; account_count integer; approval_prefix text; reason_token text; pending_expected text;
BEGIN
 IF b IS NULL OR a IS NULL OR s IS NULL OR op IS NULL OR approval IS NULL OR context_version IS NULL OR approval_digest IS NULL OR intent_digest IS NULL OR intent_preimage IS NULL OR approval_preimage IS NULL THEN RAISE EXCEPTION 'Null capture argument'; END IF;
 PERFORM public.historical_fence_begin();
 PERFORM 1 FROM public.branches WHERE "Id"=b FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Branch absent'; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=d.shift_id FOR UPDATE;
 SELECT * INTO STRICT ap FROM public.sales_approval x WHERE x.branch_id=b AND x.approval_id=approval FOR UPDATE;
 SELECT * INTO STRICT ctx FROM public.sales_approval_context x WHERE x.branch_id=b AND x.approval_id=approval;
 IF d.historical_intent_xid IS DISTINCT FROM pg_current_xact_id() OR ap.historical_consumed_xid IS DISTINCT FROM pg_current_xact_id()
 OR d.state<>'Pending' OR NOT d.finance_required OR d.actor_id<>a OR d.approval_id<>approval
 OR context_version<1 OR sh.state<>'Open' OR sh.version<>context_version OR sh.cashier_id<>a
 OR ap.action<>'cash-operation' OR ap.sale_id IS NOT NULL OR ap.shift_id<>d.shift_id OR ap.requested_by<>a
 OR ap.approved_by=a OR ap.consumed_at IS NULL OR ap.consumed_at>ap.expires_at
 OR ctx.shift_version<>context_version OR ctx.operation_id IS DISTINCT FROM op OR ctx.kind IS DISTINCT FROM d.kind
 OR ctx.amount_centavos IS DISTINCT FROM d.amount_centavos OR ctx.reason<>d.reason
 OR ap.request_digest<>approval_digest OR public.rf01_hash(approval_preimage)<>approval_digest
 OR approval_preimage::jsonb IS DISTINCT FROM jsonb_build_object('action','cash-operation','id',sh.shift_id,'epoch',sh.custody_epoch,'version',context_version,'cashier',a,'terminal',d.terminal_id,'operation',op,'kind',d.kind,'amount',d.amount_centavos,'reason',d.reason)
 OR public.rf01_hash(intent_preimage)<>intent_digest
 OR intent_preimage::jsonb IS DISTINCT FROM jsonb_build_object('id',op,'shift',d.shift_id,'epoch',d.custody_epoch,'actor',a,'terminal',d.terminal_id,'kind',d.kind,'amount',d.amount_centavos,'reason',d.reason,'approval',approval,'state','Pending')
 THEN RAISE EXCEPTION 'Capture requires exact original authorized pending transaction'; END IF;

 -- The persisted original approval digest is authoritative. Derive the exact
 -- Pending bytes from its raw reason string token and the locked typed row.
 -- This avoids any PostgreSQL/.NET JSON escaping or key-order assumptions for
 -- free text. Semantic JSON equivalence is insufficient for Pending.
 approval_prefix:=format('{"action":"cash-operation","id":"%s","epoch":%s,"version":%s,"cashier":"%s","terminal":"%s","operation":"%s","kind":"%s","amount":%s,"reason":',sh.shift_id,sh.custody_epoch,context_version,a,d.terminal_id,op,d.kind,d.amount_centavos);
 IF left(approval_preimage,length(approval_prefix))<>approval_prefix OR right(approval_preimage,1)<>'}' THEN RAISE EXCEPTION 'Original approval encoding differs'; END IF;
 reason_token:=substring(approval_preimage from length(approval_prefix)+1 for length(approval_preimage)-length(approval_prefix)-1);
 IF left(reason_token,1)<>'"' OR right(reason_token,1)<>'"' OR reason_token::jsonb IS DISTINCT FROM to_jsonb(d.reason) THEN RAISE EXCEPTION 'Original approval reason encoding differs'; END IF;
 pending_expected:=format('{"id":"%s","shift":"%s","epoch":%s,"actor":"%s","terminal":"%s","kind":"%s","amount":%s,"reason":%s,"approval":"%s","state":"Pending"}',op,d.shift_id,d.custody_epoch,a,d.terminal_id,d.kind,d.amount_centavos,reason_token,approval);
 IF intent_preimage IS DISTINCT FROM pending_expected THEN RAISE EXCEPTION 'Exact original Pending bytes required'; END IF;
 -- Original action uses ordinary named policy, not the new strict recovery grant.
 t:=clock_timestamp();
 IF EXISTS(SELECT 1 FROM public.platform_recovery_hold)
 OR NOT EXISTS(SELECT 1 FROM public.named_users WHERE "Id"=a)
 OR NOT EXISTS(SELECT 1 FROM public.named_users WHERE "Id"=ap.approved_by)
 OR NOT EXISTS(SELECT 1 FROM public.sessions WHERE "Id"=s AND "ActorId"=a AND NOT "Revoked" AND "ExpiresAt">t)
 OR NOT EXISTS(SELECT 1 FROM public.sessions WHERE "Id"=ap.approved_session_id AND "ActorId"=ap.approved_by AND NOT "Revoked" AND "ExpiresAt">t)
 OR NOT public.historical_device_authorized(b,a,d.terminal_id,t)
 OR NOT public.historical_device_authorized(b,ap.approved_by,NULL,t)
 OR NOT public.platform_recovery_grant(b,a,'drawer-operation-intent')
 OR NOT public.platform_recovery_grant(b,ap.approved_by,'approve-cash-operation')
 THEN RAISE EXCEPTION 'Original named authority invalid'; END IF;
 PERFORM public.historical_preflight_capture(b,a,s,sh.shift_id,context_version,d.kind);
 m.posting_type:=CASE d.kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END;
 PERFORM 1 FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type IN (m.posting_type,'tender_cash') ORDER BY x.posting_type FOR UPDATE;
 SELECT * INTO STRICT map FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type=m.posting_type AND x.policy_approved;
 SELECT * INTO STRICT drawer FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type='tender_cash' AND x.policy_approved;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(map.debit_account_id,map.credit_account_id,drawer.debit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS account_count=ROW_COUNT;
 IF account_count<>2 OR map.debit_account_id=map.credit_account_id OR drawer.debit_account_id<>(CASE WHEN d.kind='CashIn' THEN map.debit_account_id ELSE map.credit_account_id END) THEN RAISE EXCEPTION 'Drawer mapping invalid'; END IF;
 m.branch_id:=b;m.mapping_evidence_id:=gen_random_uuid();m.operation_id:=op;m.original_approval_id:=approval;
 m.original_approval_digest:=approval_digest;m.original_approval_preimage:=approval_preimage;m.pending_intent_digest:=intent_digest;m.pending_intent_preimage:=intent_preimage;
 m.shift_id:=d.shift_id;m.drawer_id:=sh.drawer_id;m.terminal_id:=d.terminal_id;m.original_actor_id:=a;m.initiating_session_id:=s;
 m.original_approver_id:=ap.approved_by;m.original_approver_session_id:=ap.approved_session_id;
 m.custody_epoch:=d.custody_epoch;m.v0:=context_version;m.v1:=context_version+1;m.original_business_date:=sh.business_date;
 m.kind:=d.kind;m.amount_centavos:=d.amount_centavos;m.reason:=d.reason;
 m.debit_account_id:=map.debit_account_id;m.credit_account_id:=map.credit_account_id;m.drawer_control_id:=drawer.debit_account_id;
 m.issuer_code:='cafe.central.drawer-mapping.v1';m.proof_kind:='ContemporaneousSnapshot';m.proof_reference:='intent:'||op::text;
 m.attested_at:=clock_timestamp();m.canonical_version:=1;m.created_xid:=pg_current_xact_id();
 m.proof_content_sha256:=public.historical_hash(public.historical_attestation(m));m.mapping_digest:=public.historical_hash(public.historical_mapping(m));
 INSERT INTO public.erp_drawer_mapping_evidence SELECT (m).*;
 RETURN QUERY SELECT m.mapping_evidence_id,m.mapping_digest,m.canonical_version;
END $$;
REVOKE ALL ON FUNCTION public.historical_capture(uuid,uuid,uuid,uuid,uuid,bigint,text,text,text,text) FROM PUBLIC;

CREATE TABLE public.sales_drawer_recovery_approval(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,operation_id uuid NOT NULL,mapping_evidence_id uuid NOT NULL,
 review_id uuid NOT NULL,resolution_id uuid NOT NULL,executor_id uuid NOT NULL,approver_id uuid NOT NULL,
 approver_session_id uuid NOT NULL,expected_shift_version bigint NOT NULL CHECK(expected_shift_version>=2 AND expected_shift_version<9223372036854775807),
 period_id uuid NOT NULL,period_version bigint NOT NULL CHECK(period_version>=0),
 plan_digest text NOT NULL CHECK(plan_digest~'^[A-F0-9]{64}$'),command_digest text NOT NULL CHECK(command_digest~'^[A-F0-9]{64}$'),
 created_at timestamptz NOT NULL,expires_at timestamptz NOT NULL,created_xid xid8 NOT NULL,
 consumed_at timestamptz,consumed_xid xid8,consumed_session_id uuid,
 PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,resolution_id),
 UNIQUE(branch_id,operation_id,approval_id,resolution_id),
 FOREIGN KEY(branch_id,operation_id,mapping_evidence_id) REFERENCES public.erp_drawer_mapping_evidence(branch_id,operation_id,mapping_evidence_id),
 FOREIGN KEY(branch_id,review_id) REFERENCES public.sales_drawer_recovery_review,
 FOREIGN KEY(branch_id,executor_id) REFERENCES public.branch_members,
 FOREIGN KEY(branch_id,approver_id) REFERENCES public.branch_members,
 FOREIGN KEY(approver_session_id,approver_id) REFERENCES public.sessions("Id","ActorId"),
 FOREIGN KEY(consumed_session_id,executor_id) REFERENCES public.sessions("Id","ActorId"),
 FOREIGN KEY(branch_id,period_id) REFERENCES public.erp_period,
 CHECK(executor_id<>approver_id),CHECK(expires_at=created_at+interval '600 seconds'),
 CHECK((consumed_at IS NULL)=(consumed_xid IS NULL)),CHECK((consumed_at IS NULL)=(consumed_session_id IS NULL)),CHECK(consumed_at IS NULL OR (created_at<=consumed_at AND consumed_at<expires_at)));
REVOKE ALL ON public.sales_drawer_recovery_approval FROM PUBLIC;

CREATE TABLE public.sales_drawer_recovery_resolution(
 branch_id uuid NOT NULL,resolution_id uuid NOT NULL,operation_id uuid NOT NULL,approval_id uuid NOT NULL,
 movement_id uuid NOT NULL,journal_id uuid NOT NULL,executor_session_id uuid NOT NULL,executor_id uuid NOT NULL,
 resulting_shift_version bigint NOT NULL CHECK(resulting_shift_version>0),created_at timestamptz NOT NULL,created_xid xid8 NOT NULL,
 PRIMARY KEY(branch_id,resolution_id),UNIQUE(branch_id,operation_id),UNIQUE(branch_id,approval_id),
 UNIQUE(branch_id,movement_id),UNIQUE(branch_id,journal_id),
 FOREIGN KEY(branch_id,operation_id,approval_id,resolution_id) REFERENCES public.sales_drawer_recovery_approval(branch_id,operation_id,approval_id,resolution_id),
 FOREIGN KEY(branch_id,movement_id) REFERENCES public.sales_cash_movement,
 FOREIGN KEY(branch_id,journal_id) REFERENCES public.erp_journal,
 FOREIGN KEY(executor_session_id,executor_id) REFERENCES public.sessions("Id","ActorId"));
CREATE TRIGGER historical_resolution_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON public.sales_drawer_recovery_resolution FOR EACH STATEMENT EXECUTE FUNCTION public.prevent_audit_mutation();
REVOKE ALL ON public.sales_drawer_recovery_resolution FROM PUBLIC;

CREATE FUNCTION public.historical_plan(m public.erp_drawer_mapping_evidence,r public.sales_drawer_recovery_review,a public.sales_drawer_recovery_approval) RETURNS bytea
LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT public.historical_frame('cafe.drawer.plan.v1',ARRAY[
 m.branch_id::text,a.resolution_id::text,m.operation_id::text,m.original_approval_id::text,m.original_approval_digest,m.pending_intent_digest,
 m.shift_id::text,m.drawer_id::text,m.terminal_id::text,m.original_actor_id::text,m.custody_epoch::text,a.expected_shift_version::text,
 r.review_id::text,r.evidence_digest,m.mapping_evidence_id::text,m.mapping_digest,to_char(m.original_business_date,'YYYY-MM-DD'),
 m.kind,m.reason,'PHP',m.amount_centavos::text,CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END,
 a.period_id::text,a.period_version::text,m.debit_account_id::text,m.credit_account_id::text,m.drawer_control_id::text,a.executor_id::text]);
$$;
CREATE FUNCTION public.historical_command(a public.sales_drawer_recovery_approval) RETURNS bytea
LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT public.historical_frame('cafe.drawer.command.v1',ARRAY[a.branch_id::text,a.resolution_id::text,a.operation_id::text,a.review_id::text,a.approval_id::text,a.executor_id::text,a.plan_digest]);
$$;
REVOKE ALL ON FUNCTION public.historical_plan(public.erp_drawer_mapping_evidence,public.sales_drawer_recovery_review,public.sales_drawer_recovery_approval),public.historical_command(public.sales_drawer_recovery_approval) FROM PUBLIC;

-- Approval consumption is one guarded transition; only the server-side caller
-- receives this function capability, never the ordinary cafe_runtime role.
CREATE FUNCTION public.historical_validate(b uuid,ap_id uuid,op uuid,review uuid,resolution uuid,executor uuid,session_id uuid,expected_r bigint,plan text,command text)
RETURNS timestamptz
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE a public.sales_drawer_recovery_approval%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE;
 r public.sales_drawer_recovery_review%ROWTYPE; d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE;
 observer_session uuid; t timestamptz; n integer;
BEGIN
 PERFORM public.historical_fence_begin();
 PERFORM 1 FROM public.branches WHERE "Id"=b FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Branch absent'; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=d.shift_id FOR UPDATE;
 SELECT * INTO STRICT r FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.review_id=review FOR SHARE;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op FOR SHARE;
 SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=ap_id FOR UPDATE;
 SELECT p.session_id INTO STRICT observer_session FROM public.platform_recovery_proof p WHERE p.branch_id=b AND p.action='drawer-recovery-review' AND p.source_id=review AND p.actor_id=r.observer_id AND p.resource=op::text;
 PERFORM 1 FROM public.erp_period x WHERE x.branch_id=b AND x.period_id=a.period_id AND x.version=a.period_version AND NOT x.locked AND m.original_business_date BETWEEN x.start_date AND x.end_date FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Original accounting period invalid'; END IF;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(m.debit_account_id,m.credit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS n=ROW_COUNT;
 IF n<>2 THEN RAISE EXCEPTION 'Historical accounts inactive'; END IF;
 t:=clock_timestamp();
 IF b IS NULL OR ap_id IS NULL OR op IS NULL OR review IS NULL OR resolution IS NULL OR executor IS NULL OR session_id IS NULL OR expected_r IS NULL OR plan IS NULL OR command IS NULL OR a.operation_id<>op OR a.review_id<>review OR a.resolution_id<>resolution OR a.executor_id<>executor OR a.expected_shift_version<>expected_r
 OR a.mapping_evidence_id<>m.mapping_evidence_id OR a.consumed_at IS NOT NULL OR t>=a.expires_at OR t<a.created_at
 OR a.plan_digest<>plan OR a.command_digest<>command OR public.historical_hash(public.historical_plan(m,r,a))<>plan OR public.historical_hash(public.historical_command(a))<>command
 OR d.state<>'Pending' OR sh.state<>'Open' OR sh.version<>expected_r OR expected_r<m.v1
 OR d.approval_id<>m.original_approval_id OR d.actor_id<>m.original_actor_id OR d.terminal_id<>m.terminal_id OR d.shift_id<>m.shift_id OR d.custody_epoch<>m.custody_epoch OR d.kind<>m.kind OR d.amount_centavos<>m.amount_centavos OR d.reason<>m.reason
 OR sh.drawer_id<>m.drawer_id OR sh.terminal_id<>m.terminal_id OR sh.cashier_id<>m.original_actor_id OR sh.custody_epoch<>m.custody_epoch OR sh.business_date<>m.original_business_date
 OR r.operation_id<>op OR r.shift_version<>expected_r OR r.shift_id<>m.shift_id OR r.drawer_id<>m.drawer_id OR r.terminal_id<>m.terminal_id OR r.custody_epoch<>m.custody_epoch
 OR r.original_actor_id<>m.original_actor_id OR r.original_business_date<>m.original_business_date OR r.intent_digest<>m.pending_intent_digest
 OR r.observation<>'Applied' OR r.observed_centavos IS DISTINCT FROM m.amount_centavos OR r.observed_direction IS DISTINCT FROM (CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END) OR r.observed_effect_at IS NULL OR r.observed_effect_at<d.created_at OR r.observed_effect_at>r.created_at OR r.observed_effect_at>t
 OR m.original_actor_id IN(r.observer_id,a.approver_id,executor) OR r.observer_id IN(a.approver_id,executor) OR a.approver_id=executor
 OR NOT public.historical_named_session(b,r.observer_id,observer_session,'drawer-recovery-review',t)
 OR NOT public.historical_named_session(b,a.approver_id,a.approver_session_id,'drawer-recovery-approve',t)
 OR NOT public.historical_named_session(b,executor,session_id,'drawer-recovery-resolve',t)
 OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.operation_id=op AND x.review_id<>review AND (x.observation='Discrepancy' OR (x.created_at>=r.created_at)))
 OR EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.source_id=op)
 OR EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND (x.source_event_id=op OR x.subject_id=op))
 THEN RAISE EXCEPTION 'Historical recovery consume refused'; END IF;
 RETURN t;
END $$;
REVOKE ALL ON FUNCTION public.historical_validate(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text) FROM PUBLIC;
CREATE FUNCTION public.historical_consume(b uuid,ap_id uuid,op uuid,review uuid,resolution uuid,executor uuid,session_id uuid,expected_r bigint,plan text,command text)
RETURNS TABLE(consumed_at timestamptz,consumed_xid xid8)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE t timestamptz;
BEGIN
 t:=public.historical_validate(b,ap_id,op,review,resolution,executor,session_id,expected_r,plan,command);
 UPDATE public.sales_drawer_recovery_approval x SET consumed_at=t,consumed_xid=pg_current_xact_id(),consumed_session_id=session_id WHERE x.branch_id=b AND x.approval_id=ap_id AND x.consumed_at IS NULL;
 IF NOT FOUND THEN RAISE EXCEPTION 'Approval already consumed'; END IF;
 RETURN QUERY SELECT t,pg_current_xact_id();
END $$;
REVOKE ALL ON FUNCTION public.historical_consume(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text) FROM PUBLIC;

-- Review-stage fail-closed deferred anchors: no commit of a newly tagged
-- original intent without its exact snapshot, and no consumed recovery
-- approval without its exact terminal resolution. Full receipt, journal,
-- ordinary-guard disjointness and reverse-effect anchors still require
-- implementation/review; do not register this migration in EF yet.
CREATE FUNCTION public.historical_capture_anchor() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE m public.erp_drawer_mapping_evidence%ROWTYPE; d public.sales_drawer_operation%ROWTYPE;
 sh public.sales_shift%ROWTYPE; ap public.sales_approval%ROWTYPE; ctx public.sales_approval_context%ROWTYPE; prefix text; reason_token text; expected_pending text;
BEGIN
 IF TG_TABLE_NAME='sales_drawer_operation' THEN
  IF NEW.historical_intent_xid IS NULL THEN RETURN NULL; END IF;
  SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=NEW.branch_id AND x.operation_id=NEW.operation_id;
 ELSIF TG_TABLE_NAME='sales_approval' THEN
  IF NEW.historical_consumed_xid IS DISTINCT FROM pg_current_xact_id() THEN RETURN NULL; END IF;
  SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=NEW.branch_id AND x.original_approval_id=NEW.approval_id;
 ELSE m:=NEW; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=m.branch_id AND x.operation_id=m.operation_id;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=m.branch_id AND x.shift_id=m.shift_id;
 SELECT * INTO STRICT ap FROM public.sales_approval x WHERE x.branch_id=m.branch_id AND x.approval_id=m.original_approval_id;
 SELECT * INTO STRICT ctx FROM public.sales_approval_context x WHERE x.branch_id=m.branch_id AND x.approval_id=m.original_approval_id;
 prefix:=format('{"action":"cash-operation","id":"%s","epoch":%s,"version":%s,"cashier":"%s","terminal":"%s","operation":"%s","kind":"%s","amount":%s,"reason":',m.shift_id,m.custody_epoch,m.v0,m.original_actor_id,m.terminal_id,m.operation_id,m.kind,m.amount_centavos);
 IF left(m.original_approval_preimage,length(prefix))<>prefix OR right(m.original_approval_preimage,1)<>'}' THEN RAISE EXCEPTION 'Capture anchor original approval encoding mismatch'; END IF;
 reason_token:=substring(m.original_approval_preimage from length(prefix)+1 for length(m.original_approval_preimage)-length(prefix)-1);
 IF left(reason_token,1)<>'"' OR right(reason_token,1)<>'"' OR reason_token::jsonb IS DISTINCT FROM to_jsonb(m.reason) THEN RAISE EXCEPTION 'Capture anchor original reason mismatch'; END IF;
 expected_pending:=format('{"id":"%s","shift":"%s","epoch":%s,"actor":"%s","terminal":"%s","kind":"%s","amount":%s,"reason":%s,"approval":"%s","state":"Pending"}',m.operation_id,m.shift_id,m.custody_epoch,m.original_actor_id,m.terminal_id,m.kind,m.amount_centavos,reason_token,m.original_approval_id);
 IF m.original_approval_digest IS DISTINCT FROM ap.request_digest OR public.rf01_hash(m.original_approval_preimage) IS DISTINCT FROM ap.request_digest
 OR m.pending_intent_preimage IS DISTINCT FROM expected_pending OR public.rf01_hash(expected_pending) IS DISTINCT FROM m.pending_intent_digest
 OR ap.historical_consumed_xid IS DISTINCT FROM pg_current_xact_id() OR ap.action<>'cash-operation' OR ap.sale_id IS NOT NULL OR ap.shift_id<>m.shift_id
 OR ap.requested_by<>m.original_actor_id OR ap.approved_by<>m.original_approver_id OR ap.approved_session_id<>m.original_approver_session_id
 OR ap.consumed_at IS NULL OR ap.consumed_at>ap.expires_at OR ap.consumed_at>m.attested_at
 OR ctx.shift_version<>m.v0 OR ctx.operation_id IS DISTINCT FROM m.operation_id OR ctx.kind IS DISTINCT FROM m.kind OR ctx.amount_centavos IS DISTINCT FROM m.amount_centavos OR ctx.reason<>m.reason
 OR NOT d.finance_required OR d.shift_id<>m.shift_id OR d.approval_id<>m.original_approval_id OR d.actor_id<>m.original_actor_id OR d.terminal_id<>m.terminal_id OR d.custody_epoch<>m.custody_epoch OR d.kind<>m.kind OR d.amount_centavos<>m.amount_centavos OR d.reason<>m.reason
 OR sh.state<>'Open' OR sh.version<>m.v1 OR sh.drawer_id<>m.drawer_id OR sh.cashier_id<>m.original_actor_id OR sh.terminal_id<>m.terminal_id OR sh.custody_epoch<>m.custody_epoch OR sh.business_date<>m.original_business_date
 OR m.attested_at<d.created_at OR m.attested_at>clock_timestamp()
 OR EXISTS(SELECT 1 FROM public.platform_recovery_hold)
 OR NOT EXISTS(SELECT 1 FROM public.sessions x JOIN public.named_users u ON u."Id"=x."ActorId" WHERE x."Id"=m.initiating_session_id AND x."ActorId"=m.original_actor_id AND NOT x."Revoked" AND x."ExpiresAt">clock_timestamp())
 OR NOT EXISTS(SELECT 1 FROM public.sessions x JOIN public.named_users u ON u."Id"=x."ActorId" WHERE x."Id"=m.original_approver_session_id AND x."ActorId"=m.original_approver_id AND NOT x."Revoked" AND x."ExpiresAt">clock_timestamp())
 OR NOT public.platform_recovery_grant(m.branch_id,m.original_actor_id,'drawer-operation-intent')
 OR NOT public.platform_recovery_grant(m.branch_id,m.original_approver_id,'approve-cash-operation')
 OR NOT public.historical_device_authorized(m.branch_id,m.original_actor_id,m.terminal_id,clock_timestamp())
 OR NOT public.historical_device_authorized(m.branch_id,m.original_approver_id,NULL,clock_timestamp())
 OR NOT EXISTS(SELECT 1 FROM public.erp_period x WHERE x.branch_id=m.branch_id AND NOT x.locked AND m.original_business_date BETWEEN x.start_date AND x.end_date)
 OR NOT EXISTS(SELECT 1 FROM public.erp_posting_map x WHERE x.branch_id=m.branch_id AND x.posting_type=m.posting_type AND x.policy_approved AND x.debit_account_id=m.debit_account_id AND x.credit_account_id=m.credit_account_id)
 OR NOT EXISTS(SELECT 1 FROM public.erp_posting_map x WHERE x.branch_id=m.branch_id AND x.posting_type='tender_cash' AND x.policy_approved AND x.debit_account_id=m.drawer_control_id)
 OR (SELECT count(*) FROM public.erp_account x WHERE x.branch_id=m.branch_id AND x.account_id IN(m.debit_account_id,m.credit_account_id) AND x.active)<>2
 OR m.created_xid IS DISTINCT FROM pg_current_xact_id() OR d.historical_intent_xid IS DISTINCT FROM m.created_xid
 OR d.state<>'Pending' OR NOT EXISTS(SELECT 1 FROM public.sales_shift sh WHERE sh.branch_id=m.branch_id AND sh.shift_id=m.shift_id AND sh.version=m.v1)
 OR public.historical_hash(public.historical_attestation(m))<>m.proof_content_sha256 OR public.historical_hash(public.historical_mapping(m))<>m.mapping_digest
 THEN RAISE EXCEPTION 'Original mapping capture orphan or inconsistent'; END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER historical_capture_anchor AFTER INSERT ON public.sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_capture_anchor();
CREATE CONSTRAINT TRIGGER historical_capture_anchor AFTER INSERT ON public.erp_drawer_mapping_evidence DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_capture_anchor();
CREATE CONSTRAINT TRIGGER historical_capture_anchor AFTER UPDATE ON public.sales_approval DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.historical_consumed_xid IS NOT NULL AND OLD.historical_consumed_xid IS NULL) EXECUTE FUNCTION public.historical_capture_anchor();
CREATE FUNCTION public.historical_consumption_anchor() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 IF NEW.consumed_xid IS NOT NULL AND NOT EXISTS(SELECT 1 FROM public.sales_drawer_recovery_resolution z WHERE z.branch_id=NEW.branch_id AND z.approval_id=NEW.approval_id AND z.operation_id=NEW.operation_id AND z.resolution_id=NEW.resolution_id AND z.created_xid=NEW.consumed_xid AND z.executor_id=NEW.executor_id AND z.executor_session_id=NEW.consumed_session_id AND z.resulting_shift_version=NEW.expected_shift_version+1)
 THEN RAISE EXCEPTION 'Historical approval consumption without terminal resolution'; END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER historical_consumption_anchor AFTER UPDATE ON public.sales_drawer_recovery_approval DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_consumption_anchor();
REVOKE ALL ON FUNCTION public.historical_original_tag(),public.historical_capture_anchor(),public.historical_consumption_anchor() FROM PUBLIC;

-- Strict prospective review admission independently of the legacy RF01 fixture
-- grant path. Existing pre-02600 evidence-only review is left unchanged.
CREATE FUNCTION public.historical_review_admission() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE p public.platform_recovery_proof%ROWTYPE;
BEGIN
 IF NOT EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence m WHERE m.branch_id=NEW.branch_id AND m.operation_id=NEW.operation_id) THEN RETURN NULL; END IF;
 SELECT * INTO STRICT p FROM public.platform_recovery_proof x WHERE x.branch_id=NEW.branch_id AND x.action='drawer-recovery-review' AND x.source_id=NEW.review_id AND x.actor_id=NEW.observer_id AND x.created_xid=pg_current_xact_id();
 IF NOT public.historical_named_session(NEW.branch_id,NEW.observer_id,p.session_id,'drawer-recovery-review',clock_timestamp()) THEN RAISE EXCEPTION 'Prospective review requires explicit named grant'; END IF;
 RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION public.historical_review_admission() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER historical_review_admission AFTER INSERT ON public.sales_drawer_recovery_review DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_review_admission();

-- Same family ID cannot be inserted in another approval namespace in either
-- ordering. Statement-level authority fence precedes row admission.
CREATE FUNCTION public.historical_approval_collision() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 IF TG_TABLE_NAME='sales_drawer_recovery_approval' THEN
 IF EXISTS(SELECT 1 FROM public.sales_approval x WHERE x.branch_id=NEW.branch_id AND x.approval_id=NEW.approval_id)
 OR EXISTS(SELECT 1 FROM public.erp_finance_approval x WHERE x.branch_id=NEW.branch_id AND x.approval_id=NEW.approval_id)
 OR EXISTS(SELECT 1 FROM public.sales_delivery_recovery_approval x WHERE x.branch_id=NEW.branch_id AND x.approval_id=NEW.approval_id) THEN RAISE EXCEPTION 'Cross-family approval identity'; END IF;
 ELSE
 IF EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=NEW.branch_id AND x.approval_id=NEW.approval_id) THEN RAISE EXCEPTION 'Cross-family approval identity'; END IF;
 END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_approval_collision() FROM PUBLIC;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_drawer_recovery_approval'] LOOP
 EXECUTE format('CREATE TRIGGER historical_approval_collision BEFORE INSERT ON public.%I FOR EACH ROW EXECUTE FUNCTION public.historical_approval_collision()',t);
 END LOOP;
END $$;
CREATE TRIGGER aa_historical_authority_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON public.sales_drawer_recovery_approval FOR EACH STATEMENT EXECUTE FUNCTION public.historical_fence_change();

CREATE FUNCTION public.historical_approval_immutable() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Dedicated approval immutable'; END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.consumed_at IS NOT NULL OR NEW.consumed_xid IS NOT NULL OR NEW.consumed_session_id IS NOT NULL OR NEW.created_xid IS DISTINCT FROM pg_current_xact_id() THEN RAISE EXCEPTION 'Invalid dedicated approval creation'; END IF;
  RETURN NEW;
 END IF;
 IF OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR NEW.consumed_xid IS DISTINCT FROM pg_current_xact_id() OR NEW.consumed_session_id IS NULL
 OR (to_jsonb(NEW)-ARRAY['consumed_at','consumed_xid','consumed_session_id']) IS DISTINCT FROM (to_jsonb(OLD)-ARRAY['consumed_at','consumed_xid','consumed_session_id'])
 THEN RAISE EXCEPTION 'Invalid dedicated approval transition'; END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_approval_immutable() FROM PUBLIC;
CREATE TRIGGER historical_approval_immutable BEFORE INSERT OR UPDATE OR DELETE ON public.sales_drawer_recovery_approval FOR EACH ROW EXECUTE FUNCTION public.historical_approval_immutable();
CREATE TRIGGER historical_approval_no_truncate BEFORE TRUNCATE ON public.sales_drawer_recovery_approval FOR EACH STATEMENT EXECUTE FUNCTION public.prevent_audit_mutation();

-- Approval issuance derives time and xid after all authority and period locks.
-- No cash, movement or journal is created at this phase.
CREATE FUNCTION public.historical_issue(b uuid,ap_id uuid,op uuid,review uuid,resolution uuid,executor uuid,approver uuid,session_id uuid,expected_r bigint,period uuid,period_version bigint,plan text,command text)
RETURNS TABLE(created_at timestamptz,expires_at timestamptz)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE a public.sales_drawer_recovery_approval%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE;
 r public.sales_drawer_recovery_review%ROWTYPE; d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE;
 observer_session uuid; t timestamptz; n integer;
BEGIN
 IF b IS NULL OR ap_id IS NULL OR op IS NULL OR review IS NULL OR resolution IS NULL OR executor IS NULL OR approver IS NULL OR session_id IS NULL OR expected_r IS NULL OR period IS NULL OR period_version IS NULL OR plan IS NULL OR command IS NULL THEN RAISE EXCEPTION 'Null historical approval argument'; END IF;
 PERFORM public.historical_fence_begin();
 PERFORM 1 FROM public.branches WHERE "Id"=b FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Branch absent'; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=d.shift_id FOR UPDATE;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op FOR SHARE;
 SELECT * INTO STRICT r FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.review_id=review FOR SHARE;
 SELECT p.session_id INTO STRICT observer_session FROM public.platform_recovery_proof p WHERE p.branch_id=b AND p.action='drawer-recovery-review' AND p.source_id=review AND p.actor_id=r.observer_id AND p.resource=op::text;
 PERFORM 1 FROM public.erp_period x WHERE x.branch_id=b AND x.period_id=period AND x.version=period_version AND NOT x.locked AND m.original_business_date BETWEEN x.start_date AND x.end_date FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Original accounting period invalid'; END IF;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(m.debit_account_id,m.credit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS n=ROW_COUNT;
 IF n<>2 THEN RAISE EXCEPTION 'Historical accounts inactive'; END IF;
 t:=clock_timestamp();
 IF d.state<>'Pending' OR sh.state<>'Open' OR sh.version<>expected_r OR expected_r<m.v1 OR expected_r=9223372036854775807
 OR r.operation_id<>op OR r.shift_version<>expected_r OR r.intent_digest<>m.pending_intent_digest OR r.observation<>'Applied'
 OR r.observed_centavos IS DISTINCT FROM m.amount_centavos OR r.observed_direction IS DISTINCT FROM (CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END)
 OR r.observed_effect_at IS NULL OR r.observed_effect_at<d.created_at OR r.observed_effect_at>r.created_at OR r.observed_effect_at>t
 OR m.original_actor_id IN(r.observer_id,approver,executor) OR r.observer_id IN(approver,executor) OR approver=executor
 OR NOT public.historical_named_session(b,r.observer_id,observer_session,'drawer-recovery-review',t)
 OR NOT public.historical_named_session(b,approver,session_id,'drawer-recovery-approve',t)
 OR NOT public.historical_named_grant(b,executor,'drawer-recovery-resolve')
 OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.operation_id=op AND x.review_id<>review AND (x.observation='Discrepancy' OR x.created_at>=r.created_at))
 OR EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.source_id=op)
 OR EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND (x.source_event_id=op OR x.subject_id=op))
 THEN RAISE EXCEPTION 'Historical recovery issue refused'; END IF;
 a.branch_id:=b;a.approval_id:=ap_id;a.operation_id:=op;a.mapping_evidence_id:=m.mapping_evidence_id;a.review_id:=review;a.resolution_id:=resolution;
 a.executor_id:=executor;a.approver_id:=approver;a.approver_session_id:=session_id;a.expected_shift_version:=expected_r;
 a.period_id:=period;a.period_version:=period_version;a.plan_digest:=plan;a.command_digest:=command;
 a.created_at:=t;a.expires_at:=t+interval '600 seconds';a.created_xid:=pg_current_xact_id();
 IF public.historical_hash(public.historical_plan(m,r,a))<>plan OR public.historical_hash(public.historical_command(a))<>command THEN RAISE EXCEPTION 'Canonical approval digest mismatch'; END IF;
 INSERT INTO public.sales_drawer_recovery_approval SELECT (a).*;
 RETURN QUERY SELECT a.created_at,a.expires_at;
END $$;
REVOKE ALL ON FUNCTION public.historical_issue(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,bigint,text,text) FROM PUBLIC;

-- Same-transaction financial staging, never an instruction to move cash.
CREATE FUNCTION public.historical_stage(b uuid,ap_id uuid,op uuid,executor uuid,session_id uuid,expected_r bigint)
RETURNS TABLE(movement_id uuid,resulting_shift_version bigint)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE a public.sales_drawer_recovery_approval%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE;
 d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE; resulting numeric;
BEGIN
 PERFORM public.historical_fence_begin();
 SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=ap_id FOR UPDATE;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=m.shift_id FOR UPDATE;
 IF a.operation_id IS DISTINCT FROM op OR a.executor_id IS DISTINCT FROM executor OR a.expected_shift_version IS DISTINCT FROM expected_r
 OR a.consumed_xid IS DISTINCT FROM pg_current_xact_id() OR a.consumed_session_id IS DISTINCT FROM session_id OR a.consumed_at IS NULL OR d.state<>'Pending' OR sh.state<>'Open' OR sh.version<>expected_r
 OR NOT public.historical_named_session(b,executor,session_id,'drawer-recovery-resolve',clock_timestamp())
 THEN RAISE EXCEPTION 'Dedicated current consumption required for staging'; END IF;
 SELECT sh.opening_centavos+coalesce(sum(x.amount_centavos::numeric*x.direction),0)+m.amount_centavos::numeric*CASE WHEN m.kind='CashIn' THEN 1 ELSE -1 END
 INTO resulting FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.shift_id=m.shift_id;
 IF resulting<0 OR resulting>9223372036854775807 THEN RAISE EXCEPTION 'Historical drawer total out of range'; END IF;
 INSERT INTO public.sales_cash_movement(branch_id,movement_id,shift_id,source_id,actor_id,movement_type,amount_centavos,direction,reason,occurred_at)
 VALUES(b,op,m.shift_id,op,m.original_actor_id,m.kind,m.amount_centavos,CASE WHEN m.kind='CashIn' THEN 1 ELSE -1 END,m.reason,a.consumed_at);
 UPDATE public.sales_drawer_operation x SET state='Applied',completed_at=a.consumed_at WHERE x.branch_id=b AND x.operation_id=op AND x.state='Pending';
 IF NOT FOUND THEN RAISE EXCEPTION 'Missing Pending drawer transition'; END IF;
 UPDATE public.sales_shift x SET version=x.version+1 WHERE x.branch_id=b AND x.shift_id=m.shift_id AND x.version=expected_r AND x.state='Open';
 IF NOT FOUND THEN RAISE EXCEPTION 'Missing recovery version transition'; END IF;
 RETURN QUERY SELECT op,expected_r+1;
END $$;
REVOKE ALL ON FUNCTION public.historical_stage(uuid,uuid,uuid,uuid,uuid,bigint) FROM PUBLIC;

CREATE FUNCTION public.historical_movement_tag() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 NEW.historical_effect_xid:=NULL;
 IF EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval a WHERE a.branch_id=NEW.branch_id AND a.operation_id=NEW.source_id AND a.consumed_xid=pg_current_xact_id())
 THEN NEW.historical_effect_xid:=pg_current_xact_id(); END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_movement_tag() FROM PUBLIC;
CREATE TRIGGER historical_movement_tag BEFORE INSERT ON public.sales_cash_movement FOR EACH ROW EXECUTE FUNCTION public.historical_movement_tag();

-- A historical posting consumes no approval and reads no live posting map.
-- Only W02 calls this real insertion after the W01 stage.
CREATE FUNCTION public.historical_post(b uuid,ap_id uuid,op uuid,executor uuid,session_id uuid,movement uuid,resulting_r bigint,review uuid,resolution uuid,expected_r bigint,plan text,command text)
RETURNS TABLE(operation_id uuid,movement_id uuid,journal_id uuid,resulting_shift_version bigint)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE a public.sales_drawer_recovery_approval%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE;
 d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE; j uuid; n integer;
BEGIN
 PERFORM public.historical_fence_begin();
 SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=ap_id FOR UPDATE;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=m.shift_id FOR UPDATE;
 IF a.review_id IS DISTINCT FROM review OR a.resolution_id IS DISTINCT FROM resolution OR a.expected_shift_version IS DISTINCT FROM expected_r
 OR a.plan_digest IS DISTINCT FROM plan OR a.command_digest IS DISTINCT FROM command
 OR a.operation_id IS DISTINCT FROM op OR a.executor_id IS DISTINCT FROM executor OR a.consumed_xid IS DISTINCT FROM pg_current_xact_id() OR a.consumed_session_id IS DISTINCT FROM session_id
 OR movement IS DISTINCT FROM op OR resulting_r IS DISTINCT FROM a.expected_shift_version+1 OR sh.version<>resulting_r OR sh.state<>'Open'
 OR d.state<>'Applied' OR d.historical_applied_xid IS DISTINCT FROM pg_current_xact_id()
 OR NOT public.historical_named_session(b,executor,session_id,'drawer-recovery-resolve',clock_timestamp())
 OR NOT EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.movement_id=movement AND x.source_id=op AND x.shift_id=m.shift_id AND x.actor_id=m.original_actor_id AND x.amount_centavos=m.amount_centavos AND x.movement_type=m.kind AND x.reason=m.reason AND x.direction=CASE WHEN m.kind='CashIn' THEN 1 ELSE -1 END AND x.historical_effect_xid=pg_current_xact_id())
 OR EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND (x.subject_id=op OR x.source_event_id=op OR x.approval_id=ap_id))
 THEN RAISE EXCEPTION 'Exact historical stage required for posting'; END IF;
 PERFORM 1 FROM public.erp_period x WHERE x.branch_id=b AND x.period_id=a.period_id AND x.version=a.period_version AND NOT x.locked AND m.original_business_date BETWEEN x.start_date AND x.end_date FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Historical period changed'; END IF;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(m.debit_account_id,m.credit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS n=ROW_COUNT;
 IF n<>2 THEN RAISE EXCEPTION 'Historical accounts inactive'; END IF;
 j:=gen_random_uuid();
 INSERT INTO public.erp_journal(branch_id,journal_id,period_id,source_event_id,posting_type,business_date,actor,created_at,reversal_of,subject_id,approval_id,approved_by,reason)
 VALUES(b,j,a.period_id,op,m.posting_type,m.original_business_date,executor,a.consumed_at,NULL,op,ap_id,a.approver_id,m.reason);
 INSERT INTO public.erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos)
 VALUES(b,j,1,m.debit_account_id,m.amount_centavos,0),(b,j,2,m.credit_account_id,0,m.amount_centavos);
 RETURN QUERY SELECT op,movement,j,resulting_r;
END $$;
REVOKE ALL ON FUNCTION public.historical_post(uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,uuid,bigint,text,text) FROM PUBLIC;

CREATE FUNCTION public.historical_seal(b uuid,ap_id uuid,op uuid,resolution uuid,executor uuid,session_id uuid,movement uuid,journal uuid,resulting_r bigint) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE a public.sales_drawer_recovery_approval%ROWTYPE;
BEGIN
 SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=ap_id FOR UPDATE;
 IF a.operation_id IS DISTINCT FROM op OR a.resolution_id IS DISTINCT FROM resolution OR a.executor_id IS DISTINCT FROM executor
 OR a.consumed_xid IS DISTINCT FROM pg_current_xact_id() OR a.consumed_session_id IS DISTINCT FROM session_id OR movement IS DISTINCT FROM op OR resulting_r IS DISTINCT FROM a.expected_shift_version+1
 OR NOT public.historical_named_session(b,executor,session_id,'drawer-recovery-resolve',clock_timestamp()) THEN RAISE EXCEPTION 'Dedicated resolution sealing refused'; END IF;
 INSERT INTO public.sales_drawer_recovery_resolution(branch_id,resolution_id,operation_id,approval_id,movement_id,journal_id,executor_session_id,executor_id,resulting_shift_version,created_at,created_xid)
 VALUES(b,resolution,op,ap_id,movement,journal,session_id,executor,resulting_r,a.consumed_at,pg_current_xact_id());
END $$;
REVOKE ALL ON FUNCTION public.historical_seal(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint) FROM PUBLIC;

-- Validate the complete terminal financial union, independent of caller tags.
CREATE FUNCTION public.historical_assert_resolution(b uuid,op uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE z public.sales_drawer_recovery_resolution%ROWTYPE; a public.sales_drawer_recovery_approval%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE; r public.sales_drawer_recovery_review%ROWTYPE; observer_session uuid;
BEGIN
 SELECT * INTO STRICT z FROM public.sales_drawer_recovery_resolution x WHERE x.branch_id=b AND x.operation_id=op;
 SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=z.approval_id;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op;
 SELECT * INTO STRICT r FROM public.sales_drawer_recovery_review q WHERE q.branch_id=b AND q.review_id=a.review_id;
 SELECT q.session_id INTO STRICT observer_session FROM public.platform_recovery_proof q WHERE q.branch_id=b AND q.action='drawer-recovery-review' AND q.source_id=r.review_id AND q.actor_id=r.observer_id AND q.resource=op::text;
 IF a.consumed_at IS NULL OR a.consumed_at<a.created_at OR a.consumed_at>=a.expires_at OR a.consumed_at>clock_timestamp()
 OR r.operation_id IS DISTINCT FROM op OR r.shift_version IS DISTINCT FROM a.expected_shift_version OR r.intent_digest IS DISTINCT FROM m.pending_intent_digest OR r.observation<>'Applied'
 OR m.original_actor_id IN(r.observer_id,a.approver_id,z.executor_id) OR r.observer_id IN(a.approver_id,z.executor_id) OR a.approver_id=z.executor_id
 OR NOT public.historical_named_session(b,r.observer_id,observer_session,'drawer-recovery-review',clock_timestamp())
 OR NOT public.historical_named_session(b,a.approver_id,a.approver_session_id,'drawer-recovery-approve',clock_timestamp())
 OR public.historical_hash(public.historical_plan(m,r,a)) IS DISTINCT FROM a.plan_digest OR public.historical_hash(public.historical_command(a)) IS DISTINCT FROM a.command_digest
 OR NOT EXISTS(SELECT 1 FROM public.erp_period q WHERE q.branch_id=b AND q.period_id=a.period_id AND q.version=a.period_version AND NOT q.locked AND m.original_business_date BETWEEN q.start_date AND q.end_date)
 OR z.created_xid IS DISTINCT FROM pg_current_xact_id() OR a.consumed_xid IS DISTINCT FROM z.created_xid OR a.consumed_session_id IS DISTINCT FROM z.executor_session_id
 OR a.operation_id<>op OR a.mapping_evidence_id<>m.mapping_evidence_id OR a.resolution_id<>z.resolution_id
 OR z.executor_id<>a.executor_id OR z.movement_id<>op OR z.resulting_shift_version<>a.expected_shift_version+1 OR z.created_at IS DISTINCT FROM a.consumed_at
 OR NOT public.historical_named_session(b,z.executor_id,z.executor_session_id,'drawer-recovery-resolve',clock_timestamp())
 OR NOT EXISTS(SELECT 1 FROM public.sales_drawer_operation d JOIN public.sales_shift sh USING(branch_id,shift_id) WHERE d.branch_id=b AND d.operation_id=op
 AND d.state='Applied' AND d.completed_at=a.consumed_at AND d.historical_applied_xid=z.created_xid AND d.approval_id=m.original_approval_id AND sh.state='Open' AND sh.version=z.resulting_shift_version)
 OR NOT EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.movement_id=z.movement_id AND x.source_id=op AND x.shift_id=m.shift_id
 AND x.actor_id=m.original_actor_id AND x.movement_type=m.kind AND x.amount_centavos=m.amount_centavos AND x.reason=m.reason AND x.direction=CASE WHEN m.kind='CashIn' THEN 1 ELSE -1 END AND x.occurred_at=a.consumed_at AND x.historical_effect_xid=z.created_xid)
 OR NOT EXISTS(SELECT 1 FROM public.erp_journal j WHERE j.branch_id=b AND j.journal_id=z.journal_id AND j.source_event_id=op AND j.subject_id=op AND j.posting_type=m.posting_type
 AND j.business_date=m.original_business_date AND j.period_id=a.period_id AND j.approval_id=a.approval_id AND j.actor=z.executor_id AND j.approved_by=a.approver_id AND j.reason=m.reason AND j.reversal_of IS NULL AND j.created_xid=z.created_xid AND j.created_at=a.consumed_at)
 OR (SELECT count(*) FROM public.erp_journal j WHERE j.branch_id=b AND (j.source_event_id=op OR j.subject_id=op OR j.approval_id=a.approval_id))<>1
 OR (SELECT count(*) FROM public.erp_journal_line l WHERE l.branch_id=b AND l.journal_id=z.journal_id)<>2
 OR NOT EXISTS(SELECT 1 FROM public.erp_journal_line l WHERE l.branch_id=b AND l.journal_id=z.journal_id AND l.line_no=1 AND l.account_id=m.debit_account_id AND l.debit_centavos=m.amount_centavos AND l.credit_centavos=0)
 OR NOT EXISTS(SELECT 1 FROM public.erp_journal_line l WHERE l.branch_id=b AND l.journal_id=z.journal_id AND l.line_no=2 AND l.account_id=m.credit_account_id AND l.credit_centavos=m.amount_centavos AND l.debit_centavos=0)
 THEN RAISE EXCEPTION 'Exact same-transaction historical financial union required'; END IF;
END $$;
REVOKE ALL ON FUNCTION public.historical_assert_resolution(uuid,uuid) FROM PUBLIC;

-- Reverse checks on all financial effects, including untagged direct writes.
-- Ordinary captured drawer completion must still satisfy its original journal
-- predicate; a historical resolution may never use that ordinary bypass.
CREATE FUNCTION public.historical_financial_reverse() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE b uuid; op uuid; j public.erp_journal%ROWTYPE; d public.sales_drawer_operation%ROWTYPE; a public.sales_drawer_recovery_approval%ROWTYPE;
BEGIN
 b:=NEW.branch_id;
 IF TG_TABLE_NAME='sales_drawer_recovery_resolution' THEN
 PERFORM public.historical_assert_resolution(b,NEW.operation_id); RETURN NULL;
 ELSIF TG_TABLE_NAME='sales_cash_movement' THEN op:=NEW.source_id;
 ELSIF TG_TABLE_NAME='sales_drawer_operation' THEN op:=NEW.operation_id;
 ELSE
 IF TG_TABLE_NAME='erp_journal' THEN j:=NEW;
 ELSE SELECT * INTO STRICT j FROM public.erp_journal x WHERE x.branch_id=b AND x.journal_id=NEW.journal_id; END IF;
 SELECT * INTO a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=j.approval_id;
 IF FOUND THEN PERFORM public.historical_assert_resolution(b,a.operation_id); RETURN NULL; END IF;
 SELECT x.operation_id INTO op FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id IN(j.source_event_id,j.subject_id);
 IF op IS NULL THEN RETURN NULL; END IF;
 END IF;
 IF NOT EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op) THEN RETURN NULL; END IF;
 IF EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.operation_id=op AND x.consumed_xid=pg_current_xact_id())
 OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_resolution x WHERE x.branch_id=b AND x.operation_id=op)
 THEN PERFORM public.historical_assert_resolution(b,op); RETURN NULL; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op;
 IF TG_TABLE_NAME='sales_drawer_operation' AND d.state='Cancelled' THEN RETURN NULL; END IF;
 IF d.state<>'Applied' OR NOT EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.source_id=op AND x.shift_id=d.shift_id AND x.actor_id=d.actor_id AND x.movement_type=d.kind AND x.amount_centavos=d.amount_centavos AND x.reason=d.reason AND x.direction=CASE WHEN d.kind='CashIn' THEN 1 ELSE -1 END)
 OR NOT EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND x.source_event_id=op AND x.subject_id=op AND x.approval_id=d.approval_id AND x.actor=d.actor_id AND x.created_xid=pg_current_xact_id())
 OR (SELECT count(*) FROM public.erp_journal x WHERE x.branch_id=b AND (x.source_event_id=op OR x.subject_id=op))<>1
 THEN RAISE EXCEPTION 'Orphan or mismatched ordinary drawer financial effect'; END IF;
 RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION public.historical_financial_reverse() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER historical_financial_reverse AFTER INSERT ON public.sales_drawer_recovery_resolution DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_financial_reverse();
CREATE CONSTRAINT TRIGGER historical_financial_reverse AFTER INSERT ON public.sales_cash_movement DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_financial_reverse();
CREATE CONSTRAINT TRIGGER historical_financial_reverse AFTER UPDATE ON public.sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_financial_reverse();
CREATE CONSTRAINT TRIGGER historical_financial_reverse AFTER INSERT ON public.erp_journal DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_financial_reverse();
CREATE CONSTRAINT TRIGGER historical_financial_reverse AFTER INSERT ON public.erp_journal_line DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_financial_reverse();

CREATE OR REPLACE FUNCTION public.sales_require_drawer_finance() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 BEGIN
 IF NEW.historical_applied_xid IS NOT NULL THEN
  PERFORM public.historical_assert_resolution(NEW.branch_id,NEW.operation_id); RETURN NULL;
 END IF;
 IF NEW.finance_required AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j JOIN sales_approval a ON a.branch_id=j.branch_id AND a.approval_id=j.approval_id
 WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id
 AND j.posting_type=CASE NEW.kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END
 AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id AND j.approved_by=a.approved_by
 AND j.created_xid=pg_current_xact_id()
 AND (SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=j.branch_id AND journal_id=j.journal_id)=NEW.amount_centavos)
 THEN RAISE EXCEPTION 'Drawer effect requires exact atomic financial journal'; END IF;
 RETURN NULL;
 END; $$;
CREATE OR REPLACE FUNCTION public.sales_expense_posting_required() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 BEGIN
 IF NEW.historical_applied_xid IS NOT NULL THEN
  PERFORM public.historical_assert_resolution(NEW.branch_id,NEW.operation_id); RETURN NULL;
 END IF;
 IF NEW.kind='Expense' AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id AND j.posting_type='cash_expense' AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id)
 THEN RAISE EXCEPTION 'Applied expense requires atomic approved accounting posting'; END IF;
 RETURN NULL;
 END; $$;

-- Historical preview reads a typed persisted mapping, never the current map.
CREATE FUNCTION public.historical_preview(b uuid,actor uuid,session_id uuid,act text,op uuid,review uuid,resolution uuid,executor uuid,expected_r bigint)
RETURNS TABLE(mapping_evidence_id uuid,mapping_digest text,original_approval_id uuid,original_approval_digest text,pending_intent_digest text,shift_id uuid,drawer_id uuid,terminal_id uuid,original_actor_id uuid,custody_epoch bigint,original_business_date date,kind text,reason text,amount_centavos bigint,direction text,review_digest text,period_id uuid,period_version bigint,debit_account_id uuid,credit_account_id uuid,drawer_control_id uuid,plan_digest text)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE m public.erp_drawer_mapping_evidence%ROWTYPE; r public.sales_drawer_recovery_review%ROWTYPE; d public.sales_drawer_operation%ROWTYPE;
 sh public.sales_shift%ROWTYPE; p public.erp_period%ROWTYPE; a public.sales_drawer_recovery_approval%ROWTYPE; observer_session uuid; t timestamptz; n integer;
BEGIN
 IF act IS NULL OR act NOT IN ('drawer-recovery-review','drawer-recovery-approve','drawer-recovery-resolve') OR actor IS NULL OR session_id IS NULL OR resolution IS NULL OR executor IS NULL OR expected_r IS NULL THEN RAISE EXCEPTION 'Invalid historical preview identity'; END IF;
 PERFORM public.historical_fence_begin();
 PERFORM 1 FROM public.branches WHERE "Id"=b FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Branch absent'; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=b AND x.operation_id=op FOR UPDATE;
 SELECT * INTO STRICT sh FROM public.sales_shift x WHERE x.branch_id=b AND x.shift_id=d.shift_id FOR UPDATE;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op FOR SHARE;
 SELECT * INTO STRICT r FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.review_id=review FOR SHARE;
 SELECT q.session_id INTO STRICT observer_session FROM public.platform_recovery_proof q WHERE q.branch_id=b AND q.action='drawer-recovery-review' AND q.source_id=review AND q.actor_id=r.observer_id AND q.resource=op::text;
 SELECT * INTO STRICT p FROM public.erp_period x WHERE x.branch_id=b AND NOT x.locked AND m.original_business_date BETWEEN x.start_date AND x.end_date FOR UPDATE;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(m.debit_account_id,m.credit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS n=ROW_COUNT;
 t:=clock_timestamp();
 IF n<>2 OR expected_r<m.v1 OR expected_r=9223372036854775807 OR d.state<>'Pending' OR sh.state<>'Open' OR sh.version<>expected_r
 OR r.operation_id<>op OR r.shift_version<>expected_r OR r.intent_digest<>m.pending_intent_digest OR r.observation<>'Applied' OR r.observed_centavos IS DISTINCT FROM m.amount_centavos
 OR r.observed_direction IS DISTINCT FROM (CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END) OR r.observed_effect_at IS NULL OR r.observed_effect_at<d.created_at OR r.observed_effect_at>r.created_at OR r.observed_effect_at>t
 OR m.original_actor_id IN(actor,executor,r.observer_id) OR r.observer_id=executor
 OR (act='drawer-recovery-review' AND actor<>r.observer_id) OR (act='drawer-recovery-approve' AND actor IN(executor,r.observer_id)) OR (act='drawer-recovery-resolve' AND actor<>executor)
 OR NOT public.historical_named_session(b,actor,session_id,act,t)
 OR NOT public.historical_named_session(b,r.observer_id,observer_session,'drawer-recovery-review',t)
 OR NOT public.historical_named_grant(b,executor,'drawer-recovery-resolve')
 OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.operation_id=op AND x.review_id<>review AND (x.observation='Discrepancy' OR x.created_at>=r.created_at))
 OR EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.source_id=op)
 OR EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND (x.source_event_id=op OR x.subject_id=op))
 THEN RAISE EXCEPTION 'Historical preview refused'; END IF;
 a.resolution_id:=resolution;a.expected_shift_version:=expected_r;a.period_id:=p.period_id;a.period_version:=p.version;a.executor_id:=executor;
 RETURN QUERY SELECT m.mapping_evidence_id,m.mapping_digest,m.original_approval_id,m.original_approval_digest,m.pending_intent_digest,m.shift_id,m.drawer_id,m.terminal_id,m.original_actor_id,m.custody_epoch,m.original_business_date,m.kind,m.reason,m.amount_centavos,CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END,r.evidence_digest,p.period_id,p.version,m.debit_account_id,m.credit_account_id,m.drawer_control_id,public.historical_hash(public.historical_plan(m,r,a));
END $$;
REVOKE ALL ON FUNCTION public.historical_preview(uuid,uuid,uuid,text,uuid,uuid,uuid,uuid,bigint) FROM PUBLIC;

-- Dedicated receipt classification is disjoint from existing RF01. A receipt
-- cannot be admitted merely because an arbitrary generic mutation succeeded.
CREATE TABLE public.platform_historical_mutation(
 branch_id uuid NOT NULL,action text NOT NULL CHECK(action IN ('drawer-operation-intent','drawer-recovery-approve','drawer-recovery-resolve')),
 source_id uuid NOT NULL,operation_id uuid NOT NULL,approval_id uuid,resolution_id uuid,
 actor_id uuid NOT NULL,session_id uuid NOT NULL,resource text NOT NULL,key text NOT NULL,
 command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),
 request_digest text NOT NULL CHECK(request_digest~'^[A-F0-9]{64}$'),
 result_json text NOT NULL CHECK(jsonb_typeof(result_json::jsonb)='object'),created_xid xid8 NOT NULL,
 PRIMARY KEY(branch_id,action,source_id),UNIQUE(branch_id,action,key),UNIQUE(created_xid),
 FOREIGN KEY(branch_id,operation_id) REFERENCES public.erp_drawer_mapping_evidence(branch_id,operation_id),
 FOREIGN KEY(branch_id,operation_id,approval_id,resolution_id) REFERENCES public.sales_drawer_recovery_approval(branch_id,operation_id,approval_id,resolution_id),
 FOREIGN KEY(branch_id,actor_id) REFERENCES public.branch_members,
 FOREIGN KEY(session_id,actor_id) REFERENCES public.sessions("Id","ActorId"),
 CHECK((action='drawer-operation-intent' AND approval_id IS NULL AND resolution_id IS NULL) OR (action<>'drawer-operation-intent' AND approval_id IS NOT NULL AND resolution_id IS NOT NULL)));
CREATE UNIQUE INDEX historical_one_capture_receipt ON public.platform_historical_mutation(branch_id,operation_id) WHERE action='drawer-operation-intent';
CREATE UNIQUE INDEX historical_one_resolution_receipt ON public.platform_historical_mutation(branch_id,operation_id) WHERE action='drawer-recovery-resolve';
CREATE TRIGGER historical_mutation_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON public.platform_historical_mutation FOR EACH STATEMENT EXECUTE FUNCTION public.prevent_audit_mutation();
REVOKE ALL ON public.platform_historical_mutation FROM PUBLIC;

CREATE FUNCTION public.historical_resolution_payload(z public.sales_drawer_recovery_resolution,a public.sales_drawer_recovery_approval,m public.erp_drawer_mapping_evidence)
RETURNS jsonb LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT jsonb_build_object('operationId',z.operation_id,'resolutionId',z.resolution_id,'approvalId',z.approval_id,'reviewId',a.review_id,'movementId',z.movement_id,'journalId',z.journal_id,'shiftId',m.shift_id,'executorId',z.executor_id,'resultingShiftVersion',z.resulting_shift_version);
$$;
REVOKE ALL ON FUNCTION public.historical_resolution_payload(public.sales_drawer_recovery_resolution,public.sales_drawer_recovery_approval,public.erp_drawer_mapping_evidence) FROM PUBLIC;

CREATE FUNCTION public.historical_trim_reason(v text) RETURNS text LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog,public AS $$
 SELECT btrim(v,U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000');
$$;
REVOKE ALL ON FUNCTION public.historical_trim_reason(text) FROM PUBLIC;
CREATE FUNCTION public.historical_receipt_row(b uuid,act text,src uuid,actor uuid,session_id uuid,resource_id text,request_key text,raw text,digest text,result text) RETURNS public.platform_historical_mutation
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE m public.erp_drawer_mapping_evidence%ROWTYPE; a public.sales_drawer_recovery_approval%ROWTYPE; z public.sales_drawer_recovery_resolution%ROWTYPE;
 cmd jsonb; expected jsonb; op uuid; ap uuid; res uuid;
BEGIN
 IF act IS NULL OR act NOT IN ('drawer-operation-intent','drawer-recovery-approve','drawer-recovery-resolve') OR src IS NULL OR actor IS NULL OR session_id IS NULL OR resource_id IS NULL OR request_key IS NULL OR raw IS NULL OR digest IS NULL OR result IS NULL OR public.rf01_hash(raw)<>digest THEN RAISE EXCEPTION 'Exact receipt command bytes required'; END IF;
 cmd:=raw::jsonb;op:=(cmd->>'operationId')::uuid;
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op;
 IF act='drawer-operation-intent' THEN
  IF actor<>m.original_actor_id OR session_id<>m.initiating_session_id OR resource_id<>m.shift_id::text OR m.created_xid IS DISTINCT FROM pg_current_xact_id()
  OR cmd IS DISTINCT FROM jsonb_build_object('custody',jsonb_build_object('shiftId',m.shift_id,'terminalId',m.terminal_id,'epoch',m.custody_epoch,'version',m.v0),'operationId',op,'kind',m.kind,'amountCentavos',m.amount_centavos,'approvalId',m.original_approval_id,'reason',cmd->>'reason')
  OR public.historical_trim_reason(cmd->>'reason') IS DISTINCT FROM m.reason
  THEN RAISE EXCEPTION 'Exact prospective intent receipt required'; END IF;
  expected:=jsonb_build_object('operationId',op,'shiftVersion',m.v1,'kind',m.kind,'amountCentavos',m.amount_centavos,'state','Pending','journalId',NULL);
 ELSE
  ap:=(cmd->>'approvalId')::uuid;res:=(cmd->>'resolutionId')::uuid;
  SELECT * INTO STRICT a FROM public.sales_drawer_recovery_approval x WHERE x.branch_id=b AND x.approval_id=ap;
  IF a.operation_id<>op OR a.resolution_id<>res OR resource_id<>op::text OR NOT public.historical_named_session(b,actor,session_id,act,clock_timestamp())
  OR cmd IS DISTINCT FROM jsonb_build_object('operationId',op,'reviewId',a.review_id,'resolutionId',a.resolution_id,'approvalId',a.approval_id,'executorId',a.executor_id,'expectedShiftVersion',a.expected_shift_version,'planDigest',a.plan_digest,'commandDigest',a.command_digest)
  THEN RAISE EXCEPTION 'Dedicated receipt identity mismatch'; END IF;
  IF act='drawer-recovery-approve' THEN
   IF src<>ap OR actor<>a.approver_id OR session_id<>a.approver_session_id OR a.created_xid IS DISTINCT FROM pg_current_xact_id() OR a.consumed_xid IS NOT NULL THEN RAISE EXCEPTION 'Exact issue receipt required'; END IF;
   IF NOT EXISTS(SELECT 1 FROM public.historical_preview(b,actor,session_id,act,op,a.review_id,res,a.executor_id,a.expected_shift_version) q WHERE q.period_id=a.period_id AND q.period_version=a.period_version AND q.plan_digest=a.plan_digest)
   OR public.historical_hash(public.historical_command(a)) IS DISTINCT FROM a.command_digest THEN RAISE EXCEPTION 'Issue receipt lacks current typed approval authority'; END IF;
   expected:=jsonb_build_object('approvalId',ap,'operationId',op,'resolutionId',res,'planDigest',a.plan_digest,'commandDigest',a.command_digest);
  ELSE
   SELECT * INTO STRICT z FROM public.sales_drawer_recovery_resolution x WHERE x.branch_id=b AND x.resolution_id=res;
   IF src<>res OR actor<>z.executor_id OR session_id<>z.executor_session_id OR z.created_xid IS DISTINCT FROM pg_current_xact_id() THEN RAISE EXCEPTION 'Exact terminal receipt required'; END IF;
   expected:=public.historical_resolution_payload(z,a,m);
  END IF;
 END IF;
 IF result::jsonb IS DISTINCT FROM expected THEN RAISE EXCEPTION 'Historical receipt result mismatch'; END IF;
 RETURN ROW(b,act,src,op,ap,res,actor,session_id,resource_id,request_key,raw,digest,result,pg_current_xact_id())::public.platform_historical_mutation;
END $$;
REVOKE ALL ON FUNCTION public.historical_receipt_row(uuid,text,uuid,uuid,uuid,text,text,text,text,text) FROM PUBLIC;
CREATE FUNCTION public.historical_bind_receipt(b uuid,act text,src uuid,actor uuid,session_id uuid,resource_id text,request_key text,raw text,digest text,result text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 INSERT INTO public.platform_historical_mutation SELECT (public.historical_receipt_row(b,act,src,actor,session_id,resource_id,request_key,raw,digest,result)).*;
END $$;
REVOKE ALL ON FUNCTION public.historical_bind_receipt(uuid,text,uuid,uuid,uuid,text,text,text,text,text) FROM PUBLIC;
CREATE FUNCTION public.historical_receipt_admission() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE expected public.platform_historical_mutation;
BEGIN
 expected:=public.historical_receipt_row(NEW.branch_id,NEW.action,NEW.source_id,NEW.actor_id,NEW.session_id,NEW.resource,NEW.key,NEW.command_json,NEW.request_digest,NEW.result_json);
 IF to_jsonb(NEW) IS DISTINCT FROM to_jsonb(expected) THEN RAISE EXCEPTION 'Invalid historical receipt insertion'; END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_receipt_admission() FROM PUBLIC;
CREATE TRIGGER historical_receipt_admission BEFORE INSERT ON public.platform_historical_mutation FOR EACH ROW EXECUTE FUNCTION public.historical_receipt_admission();

ALTER TABLE public.mutation_receipts ADD COLUMN historical_xid xid8,ADD COLUMN historical_outer_xid xid8;
ALTER TABLE public.audit_entries ADD COLUMN historical_xid xid8,ADD COLUMN historical_outer_xid xid8;
ALTER TABLE public.outbox ADD COLUMN historical_xid xid8, ADD COLUMN historical_outer_xid xid8;
CREATE FUNCTION public.historical_mutation_tag() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
BEGIN
 NEW.historical_xid:=NULL;
 NEW.historical_outer_xid:=pg_current_xact_id();
 IF TG_TABLE_NAME='mutation_receipts' THEN
 IF NEW."Operation" IN ('sales.drawer-operation-intent.drawer-operation-intent','sales.drawer-recovery-approve.drawer-recovery-approve','sales.drawer-recovery-resolve.drawer-recovery-resolve') THEN NEW.historical_xid:=pg_current_xact_id(); END IF;
 ELSIF TG_TABLE_NAME='audit_entries' THEN
 IF NEW."Feature"='sales' AND NEW."Action" IN ('drawer-operation-intent','drawer-recovery-approve','drawer-recovery-resolve') THEN NEW.historical_xid:=pg_current_xact_id(); END IF;
 ELSE
 NEW.historical_outer_xid:=pg_current_xact_id();
 IF NEW."Type"='sales.drawer-recovery-resolved' THEN NEW.historical_xid:=pg_current_xact_id(); END IF;
 END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_mutation_tag() FROM PUBLIC;
CREATE TRIGGER historical_mutation_tag BEFORE INSERT ON public.mutation_receipts FOR EACH ROW EXECUTE FUNCTION public.historical_mutation_tag();
CREATE TRIGGER historical_mutation_tag BEFORE INSERT ON public.audit_entries FOR EACH ROW EXECUTE FUNCTION public.historical_mutation_tag();
CREATE TRIGGER historical_mutation_tag BEFORE INSERT ON public.outbox FOR EACH ROW EXECUTE FUNCTION public.historical_mutation_tag();

CREATE FUNCTION public.historical_assert_receipt(b uuid,act text,src uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE p public.platform_historical_mutation%ROWTYPE;
BEGIN
 SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=b AND x.action=act AND x.source_id=src;
 IF p.created_xid IS DISTINCT FROM pg_current_xact_id() OR public.rf01_hash(p.command_json)<>p.request_digest
 OR EXISTS(SELECT 1 FROM public.platform_recovery_proof q WHERE q.created_xid=p.created_xid)
 OR (SELECT count(*) FROM public.mutation_receipts x WHERE x.historical_outer_xid=p.created_xid)<>1
 OR (SELECT count(*) FROM public.mutation_receipts x WHERE x."BranchId"=b AND x."Operation"='sales.'||act||'.'||act AND x.historical_xid=p.created_xid)<>1
 OR NOT EXISTS(SELECT 1 FROM public.mutation_receipts x WHERE x."BranchId"=b AND x."Operation"='sales.'||act||'.'||act AND x."ActorId"=p.actor_id AND x."SourceId"=src AND x."Resource"=p.resource AND x."Key"=p.key AND x."Digest"=p.request_digest AND x."Result"=p.result_json AND x.historical_xid=p.created_xid)
 OR (SELECT count(*) FROM public.audit_entries x WHERE x.historical_outer_xid=p.created_xid)<>2
 OR (SELECT count(*) FROM public.audit_entries x WHERE x."BranchId"=b AND x."Feature"='sales' AND x."Action"=act AND x.historical_xid=p.created_xid)<>2
 OR NOT EXISTS(SELECT 1 FROM public.audit_entries x WHERE x."BranchId"=b AND x."ActorId"=p.actor_id AND x."Feature"='sales' AND x."Action"=act AND x."Entity"='mutation' AND x."EntityId"=p.resource AND x."Reason"=p.request_digest AND x."Correlation"=p.key AND x.historical_xid=p.created_xid)
 OR NOT EXISTS(SELECT 1 FROM public.audit_entries x WHERE x."BranchId"=b AND x."ActorId"=p.actor_id AND x."Feature"='sales' AND x."Action"=act AND x."Entity"='sales.'||act AND x."EntityId"=p.resource AND x."Reason"='Authoritative transition' AND x."Correlation"=src::text AND x.historical_xid=p.created_xid)
 THEN RAISE EXCEPTION 'Historical generic receipt/audit lineage mismatch'; END IF;
 IF act='drawer-recovery-resolve' THEN
  IF (SELECT count(*) FROM public.branch_sequences q WHERE q.historical_sequence_xid=p.created_xid)<>1
  OR NOT EXISTS(SELECT 1 FROM public.branch_sequences q JOIN public.outbox o ON o."BranchId"=q.branch_id AND o."Sequence"=q.last_sequence WHERE q.branch_id=b AND q.historical_sequence_xid=p.created_xid AND q.last_sequence=q.historical_sequence_start+1 AND o.historical_outer_xid=p.created_xid) THEN RAISE EXCEPTION 'Exact historical branch sequence delta required'; END IF;
  IF (SELECT count(*) FROM public.outbox x WHERE x.historical_outer_xid=p.created_xid)<>1
  OR (SELECT count(*) FROM public.outbox x WHERE x."BranchId"=b AND x."Type"='sales.drawer-recovery-resolved' AND x.historical_xid=p.created_xid)<>1
  OR NOT EXISTS(SELECT 1 FROM public.outbox x WHERE x."BranchId"=b AND x."Type"='sales.drawer-recovery-resolved' AND x."Payload"::jsonb=p.result_json::jsonb AND x.historical_xid=p.created_xid)
  THEN RAISE EXCEPTION 'Historical resolution requires exact outbox'; END IF;
 ELSE
  IF EXISTS(SELECT 1 FROM public.branch_sequences q WHERE q.historical_sequence_xid=p.created_xid) THEN RAISE EXCEPTION 'Nonterminal historical phase changed branch sequence'; END IF;
  IF EXISTS(SELECT 1 FROM public.outbox x WHERE x.historical_outer_xid=p.created_xid) THEN RAISE EXCEPTION 'Nonterminal historical phase has outbox effect'; END IF;
 END IF;
END $$;
REVOKE ALL ON FUNCTION public.historical_assert_receipt(uuid,text,uuid) FROM PUBLIC;

CREATE FUNCTION public.historical_mutation_reverse() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE p public.platform_historical_mutation%ROWTYPE;
BEGIN
 IF TG_TABLE_NAME='platform_historical_mutation' THEN
  p:=NEW;
 ELSIF TG_TABLE_NAME='erp_drawer_mapping_evidence' THEN
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW.branch_id AND x.operation_id=NEW.operation_id AND x.action='drawer-operation-intent';
 ELSIF TG_TABLE_NAME='sales_drawer_recovery_approval' THEN
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW.branch_id AND x.action='drawer-recovery-approve' AND x.source_id=NEW.approval_id;
 ELSIF TG_TABLE_NAME='sales_drawer_recovery_resolution' THEN
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW.branch_id AND x.action='drawer-recovery-resolve' AND x.source_id=NEW.resolution_id;
 ELSIF TG_TABLE_NAME='mutation_receipts' THEN
  IF NEW.historical_xid IS NULL THEN RETURN NULL; END IF;
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW."BranchId" AND x.source_id=NEW."SourceId" AND NEW."Operation"='sales.'||x.action||'.'||x.action AND x.actor_id=NEW."ActorId" AND x.key=NEW."Key" AND x.resource=NEW."Resource" AND x.request_digest=NEW."Digest" AND x.result_json=NEW."Result";
 ELSIF TG_TABLE_NAME='audit_entries' THEN
  IF NEW.historical_xid IS NULL THEN RETURN NULL; END IF;
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW."BranchId" AND x.action=NEW."Action" AND x.actor_id=NEW."ActorId" AND x.resource=NEW."EntityId"
   AND ((NEW."Entity"='mutation' AND x.key=NEW."Correlation" AND x.request_digest=NEW."Reason") OR (NEW."Entity"='sales.'||x.action AND x.source_id::text=NEW."Correlation" AND NEW."Reason"='Authoritative transition'));
 ELSE
  IF NEW.historical_xid IS NULL THEN RETURN NULL; END IF;
  SELECT * INTO STRICT p FROM public.platform_historical_mutation x WHERE x.branch_id=NEW."BranchId" AND x.action='drawer-recovery-resolve' AND x.source_id::text=NEW."Payload"::jsonb->>'resolutionId' AND x.result_json::jsonb=NEW."Payload"::jsonb;
 END IF;
 PERFORM public.historical_assert_receipt(p.branch_id,p.action,p.source_id);
 IF p.action='drawer-operation-intent' AND NOT EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence m WHERE m.branch_id=p.branch_id AND m.operation_id=p.operation_id AND m.created_xid=p.created_xid) THEN RAISE EXCEPTION 'Orphan capture receipt'; END IF;
 IF p.action='drawer-recovery-approve' AND NOT EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval a WHERE a.branch_id=p.branch_id AND a.approval_id=p.approval_id AND a.created_xid=p.created_xid) THEN RAISE EXCEPTION 'Orphan issue receipt'; END IF;
 IF p.action='drawer-recovery-resolve' THEN PERFORM public.historical_assert_resolution(p.branch_id,p.operation_id); END IF;
 RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION public.historical_mutation_reverse() FROM PUBLIC;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['platform_historical_mutation','erp_drawer_mapping_evidence','sales_drawer_recovery_approval','sales_drawer_recovery_resolution','mutation_receipts','audit_entries','outbox'] LOOP
 EXECUTE format('CREATE CONSTRAINT TRIGGER historical_mutation_reverse AFTER INSERT ON public.%I DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_mutation_reverse()',t);
 END LOOP;
END $$;

CREATE FUNCTION public.historical_replay(b uuid,act text,src uuid,actor uuid,session_id uuid,resource_id text,request_key text,raw text,digest text,result text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 PERFORM public.historical_fence_begin();
 RETURN coalesce(public.historical_named_session(b,actor,session_id,act,clock_timestamp())
 AND EXISTS(SELECT 1 FROM public.platform_historical_mutation x JOIN public.mutation_receipts r ON r."BranchId"=x.branch_id AND r."SourceId"=x.source_id AND r."Operation"='sales.'||x.action||'.'||x.action AND r.historical_xid=x.created_xid
 WHERE x.branch_id=b AND x.action=act AND x.source_id=src AND x.actor_id=actor AND x.resource=resource_id AND x.key=request_key AND x.command_json=raw AND x.request_digest=digest AND x.result_json=result AND r."Key"=x.key AND r."ActorId"=x.actor_id AND r."Resource"=x.resource AND r."Digest"=x.request_digest AND r."Result"=x.result_json),false);
END $$;
REVOKE ALL ON FUNCTION public.historical_replay(uuid,text,uuid,uuid,uuid,text,text,text,text,text) FROM PUBLIC;


-- Legacy intent receipt replay is intentionally evidence-only: the original
-- stored digest/identity remains authoritative and no historical row is written.
-- Post-02600 receipts additionally require the exact typed snapshot receipt.
CREATE FUNCTION public.historical_capture_replay(b uuid,actor uuid,session_id uuid,src uuid,resource_id text,request_key text,raw text,digest text,result text) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE r public.mutation_receipts%ROWTYPE; p public.platform_historical_mutation%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE; t timestamptz;
BEGIN
 IF b IS NULL OR actor IS NULL OR session_id IS NULL OR src IS NULL OR resource_id IS NULL OR request_key IS NULL OR digest IS NULL OR result IS NULL THEN RETURN 0; END IF;
 PERFORM public.historical_fence_begin();
 t:=clock_timestamp();
 IF EXISTS(SELECT 1 FROM public.platform_recovery_hold)
 OR NOT EXISTS(SELECT 1 FROM public.named_users u JOIN public.sessions s ON s."ActorId"=u."Id" WHERE u."Id"=actor AND s."Id"=session_id AND NOT s."Revoked" AND s."ExpiresAt">t)
 OR NOT public.platform_recovery_grant(b,actor,'drawer-operation-intent') THEN RETURN 0; END IF;
 SELECT * INTO r FROM public.mutation_receipts x WHERE x."BranchId"=b AND x."Operation"='sales.drawer-operation-intent.drawer-operation-intent'
 AND x."SourceId"=src AND x."ActorId"=actor AND x."Resource"=resource_id AND x."Key"=request_key AND x."Digest"=digest AND x."Result"=result;
 IF NOT FOUND THEN RETURN 0; END IF;
 IF raw IS NOT NULL AND public.rf01_hash(raw) IS DISTINCT FROM digest THEN RETURN 0; END IF;
 IF r.historical_xid IS NULL THEN
  RETURN CASE WHEN NOT EXISTS(SELECT 1 FROM public.platform_historical_mutation x WHERE x.branch_id=b AND x.action='drawer-operation-intent' AND x.source_id=src)
   AND NOT EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=(r."Result"::jsonb->>'operationId')::uuid) THEN 1 ELSE 0 END;
 END IF;
 IF raw IS NULL THEN RETURN 0; END IF;
 SELECT * INTO p FROM public.platform_historical_mutation x WHERE x.branch_id=b AND x.action='drawer-operation-intent' AND x.source_id=src AND x.actor_id=actor AND x.resource=resource_id AND x.key=request_key AND x.command_json=raw AND x.request_digest=digest AND x.result_json=result AND x.created_xid=r.historical_xid;
 IF NOT FOUND THEN RETURN 0; END IF;
 SELECT * INTO m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=p.operation_id AND x.created_xid=p.created_xid;
 IF NOT FOUND THEN RETURN 0; END IF;
 RETURN CASE WHEN public.historical_device_authorized(b,actor,m.terminal_id,t) THEN 2 ELSE 0 END;
END $$;
REVOKE ALL ON FUNCTION public.historical_capture_replay(uuid,uuid,uuid,uuid,text,text,text,text,text) FROM PUBLIC;

CREATE FUNCTION public.historical_check_scope(b uuid,a uuid,s uuid,act text) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT coalesce(act IN ('drawer-recovery-review','drawer-recovery-approve','drawer-recovery-resolve') AND public.historical_named_session(b,a,s,act,clock_timestamp()),false);
$$;
REVOKE ALL ON FUNCTION public.historical_check_scope(uuid,uuid,uuid,text) FROM PUBLIC;


CREATE FUNCTION public.historical_has_mapping(b uuid,a uuid,s uuid,op uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT EXISTS(SELECT 1 FROM public.sessions x WHERE x."Id"=s AND x."ActorId"=a AND NOT x."Revoked" AND x."ExpiresAt">clock_timestamp())
 AND public.platform_recovery_grant(b,a,'drawer-recovery-review')
 AND EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence m WHERE m.branch_id=b AND m.operation_id=op);
$$;
REVOKE ALL ON FUNCTION public.historical_has_mapping(uuid,uuid,uuid,uuid) FROM PUBLIC;

CREATE FUNCTION public.historical_read_mapping(b uuid,a uuid,s uuid,act text,op uuid)
RETURNS SETOF public.erp_drawer_mapping_evidence
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE m public.erp_drawer_mapping_evidence%ROWTYPE;
BEGIN
 PERFORM public.historical_fence_begin();
 SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=b AND x.operation_id=op FOR SHARE;
 IF act='drawer-operation-intent' THEN
  IF m.original_actor_id IS DISTINCT FROM a OR m.initiating_session_id IS DISTINCT FROM s OR m.created_xid IS DISTINCT FROM pg_current_xact_id()
  OR NOT EXISTS(SELECT 1 FROM public.sessions x WHERE x."Id"=s AND x."ActorId"=a AND NOT x."Revoked" AND x."ExpiresAt">clock_timestamp())
  OR NOT public.platform_recovery_grant(b,a,act) OR EXISTS(SELECT 1 FROM public.platform_recovery_hold)
  OR NOT public.historical_device_authorized(b,a,m.terminal_id,clock_timestamp())
  THEN RAISE EXCEPTION 'Mapping capture read refused'; END IF;
 ELSIF act IS NULL OR act NOT IN ('drawer-recovery-review','drawer-recovery-approve','drawer-recovery-resolve') OR NOT public.historical_named_session(b,a,s,act,clock_timestamp()) THEN
  RAISE EXCEPTION 'Historical mapping read refused';
 END IF;
 RETURN NEXT m;
END $$;
REVOKE ALL ON FUNCTION public.historical_read_mapping(uuid,uuid,uuid,text,uuid) FROM PUBLIC;


ALTER TABLE public.branch_sequences ADD COLUMN historical_sequence_xid xid8,ADD COLUMN historical_sequence_start bigint;
CREATE FUNCTION public.historical_sequence_tag() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
BEGIN
 NEW.historical_sequence_xid:=pg_current_xact_id();
 IF TG_OP='INSERT' THEN NEW.historical_sequence_start:=0;
 ELSIF OLD.historical_sequence_xid=pg_current_xact_id() THEN NEW.historical_sequence_start:=OLD.historical_sequence_start;
 ELSE NEW.historical_sequence_start:=OLD.last_sequence; END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_sequence_tag() FROM PUBLIC;
CREATE TRIGGER historical_sequence_tag BEFORE INSERT OR UPDATE ON public.branch_sequences FOR EACH ROW EXECUTE FUNCTION public.historical_sequence_tag();
