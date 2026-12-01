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
DO $ BEGIN IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_runtime') THEN GRANT EXECUTE ON FUNCTION public.historical_fence_begin() TO cafe_runtime; END IF; END $;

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
CREATE FUNCTION public.historical_named_session(b uuid,a uuid,s uuid,act text,at_time timestamptz) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog,public AS $$
 SELECT public.historical_named_grant(b,a,act)
 AND EXISTS(SELECT 1 FROM public.sessions x WHERE x."Id"=s AND x."ActorId"=a
 AND NOT x."Revoked" AND x."ExpiresAt">at_time);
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
LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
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
   NEW.historical_applied_xid:=CASE WHEN OLD.state='Pending' AND NEW.state='Applied' AND OLD.historical_intent_xid IS NOT NULL THEN pg_current_xact_id() ELSE OLD.historical_applied_xid END;
  END IF;
 END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_original_tag() FROM PUBLIC;
CREATE TRIGGER zz_historical_original_tag BEFORE INSERT OR UPDATE ON public.sales_approval FOR EACH ROW EXECUTE FUNCTION public.historical_original_tag();
CREATE TRIGGER zz_historical_original_tag BEFORE INSERT OR UPDATE ON public.sales_drawer_operation FOR EACH ROW EXECUTE FUNCTION public.historical_original_tag();

-- No caller-provided account, mapping UUID, issuer, time or xid.
-- Raw approval preimage is an explicit proposed DTO addition: its exact bytes
-- must match the legacy approval digest as well as the persisted typed fields.
CREATE FUNCTION public.historical_capture(b uuid,a uuid,s uuid,op uuid,approval uuid,context_version bigint,
 approval_digest text,intent_digest text,intent_preimage text,approval_preimage text)
RETURNS TABLE(mapping_evidence_id uuid,mapping_digest text,canonical_version integer)
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE d public.sales_drawer_operation%ROWTYPE; sh public.sales_shift%ROWTYPE; ap public.sales_approval%ROWTYPE;
 ctx public.sales_approval_context%ROWTYPE; m public.erp_drawer_mapping_evidence%ROWTYPE; map public.erp_posting_map%ROWTYPE;
 drawer public.erp_posting_map%ROWTYPE; t timestamptz; account_count integer;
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
 -- Original action uses ordinary named policy, not the new strict recovery grant.
 t:=clock_timestamp();
 IF EXISTS(SELECT 1 FROM public.platform_recovery_hold)
 OR NOT EXISTS(SELECT 1 FROM public.named_users WHERE "Id"=a)
 OR NOT EXISTS(SELECT 1 FROM public.named_users WHERE "Id"=ap.approved_by)
 OR NOT EXISTS(SELECT 1 FROM public.sessions WHERE "Id"=s AND "ActorId"=a AND NOT "Revoked" AND "ExpiresAt">t)
 OR NOT EXISTS(SELECT 1 FROM public.sessions WHERE "Id"=ap.approved_session_id AND "ActorId"=ap.approved_by AND NOT "Revoked" AND "ExpiresAt">t)
 OR NOT public.platform_recovery_grant(b,a,'drawer-operation-intent')
 OR NOT public.platform_recovery_grant(b,ap.approved_by,'approve-cash-operation')
 THEN RAISE EXCEPTION 'Original named authority invalid'; END IF;
 m.posting_type:=CASE d.kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END;
 PERFORM 1 FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type IN (m.posting_type,'tender_cash') ORDER BY x.posting_type FOR UPDATE;
 SELECT * INTO STRICT map FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type=m.posting_type AND x.policy_approved;
 SELECT * INTO STRICT drawer FROM public.erp_posting_map x WHERE x.branch_id=b AND x.posting_type='tender_cash' AND x.policy_approved;
 PERFORM 1 FROM public.erp_account x WHERE x.branch_id=b AND x.account_id IN(map.debit_account_id,map.credit_account_id,drawer.debit_account_id) AND x.active ORDER BY x.account_id FOR SHARE;
 GET DIAGNOSTICS account_count=ROW_COUNT;
 IF account_count<>2 OR map.debit_account_id=map.credit_account_id OR drawer.debit_account_id<>CASE WHEN d.kind='CashIn' THEN map.debit_account_id ELSE map.credit_account_id END THEN RAISE EXCEPTION 'Drawer mapping invalid'; END IF;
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
 consumed_at timestamptz,consumed_xid xid8,
 PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,resolution_id),
 UNIQUE(branch_id,operation_id,approval_id,resolution_id),
 FOREIGN KEY(branch_id,operation_id,mapping_evidence_id) REFERENCES public.erp_drawer_mapping_evidence(branch_id,operation_id,mapping_evidence_id),
 FOREIGN KEY(branch_id,review_id) REFERENCES public.sales_drawer_recovery_review,
 FOREIGN KEY(branch_id,executor_id) REFERENCES public.branch_members,
 FOREIGN KEY(branch_id,approver_id) REFERENCES public.branch_members,
 FOREIGN KEY(approver_session_id,approver_id) REFERENCES public.sessions("Id","ActorId"),
 FOREIGN KEY(branch_id,period_id) REFERENCES public.erp_period,
 CHECK(executor_id<>approver_id),CHECK(expires_at=created_at+interval '600 seconds'),
 CHECK((consumed_at IS NULL)=(consumed_xid IS NULL)),CHECK(consumed_at IS NULL OR (created_at<=consumed_at AND consumed_at<expires_at)));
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
CREATE FUNCTION public.historical_consume(b uuid,ap_id uuid,op uuid,review uuid,resolution uuid,executor uuid,session_id uuid,expected_r bigint,plan text,command text)
RETURNS TABLE(consumed_at timestamptz,consumed_xid xid8)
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
 OR r.observation<>'Applied' OR r.observed_centavos IS DISTINCT FROM m.amount_centavos OR r.observed_direction IS DISTINCT FROM CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END OR r.observed_effect_at IS NULL OR r.observed_effect_at<d.created_at OR r.observed_effect_at>r.created_at OR r.observed_effect_at>t
 OR m.original_actor_id IN(r.observer_id,a.approver_id,executor) OR r.observer_id IN(a.approver_id,executor) OR a.approver_id=executor
 OR NOT public.historical_named_session(b,r.observer_id,observer_session,'drawer-recovery-review',t)
 OR NOT public.historical_named_session(b,a.approver_id,a.approver_session_id,'drawer-recovery-approve',t)
 OR NOT public.historical_named_session(b,executor,session_id,'drawer-recovery-resolve',t)
 OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_review x WHERE x.branch_id=b AND x.operation_id=op AND x.review_id<>review AND (x.observation='Discrepancy' OR (x.created_at>=r.created_at)))
 OR EXISTS(SELECT 1 FROM public.sales_cash_movement x WHERE x.branch_id=b AND x.source_id=op)
 OR EXISTS(SELECT 1 FROM public.erp_journal x WHERE x.branch_id=b AND (x.source_event_id=op OR x.subject_id=op))
 THEN RAISE EXCEPTION 'Historical recovery consume refused'; END IF;
 UPDATE public.sales_drawer_recovery_approval x SET consumed_at=t,consumed_xid=pg_current_xact_id() WHERE x.branch_id=b AND x.approval_id=ap_id AND x.consumed_at IS NULL;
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
LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
DECLARE m public.erp_drawer_mapping_evidence%ROWTYPE; d public.sales_drawer_operation%ROWTYPE;
BEGIN
 IF TG_TABLE_NAME='sales_drawer_operation' THEN
  IF NEW.historical_intent_xid IS NULL THEN RETURN NULL; END IF;
  SELECT * INTO STRICT m FROM public.erp_drawer_mapping_evidence x WHERE x.branch_id=NEW.branch_id AND x.operation_id=NEW.operation_id;
 ELSE m:=NEW; END IF;
 SELECT * INTO STRICT d FROM public.sales_drawer_operation x WHERE x.branch_id=m.branch_id AND x.operation_id=m.operation_id;
 IF m.created_xid IS DISTINCT FROM pg_current_xact_id() OR d.historical_intent_xid IS DISTINCT FROM m.created_xid
 OR d.state<>'Pending' OR NOT EXISTS(SELECT 1 FROM public.sales_shift sh WHERE sh.branch_id=m.branch_id AND sh.shift_id=m.shift_id AND sh.version=m.v1)
 OR public.historical_hash(public.historical_attestation(m))<>m.proof_content_sha256 OR public.historical_hash(public.historical_mapping(m))<>m.mapping_digest
 THEN RAISE EXCEPTION 'Original mapping capture orphan or inconsistent'; END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER historical_capture_anchor AFTER INSERT ON public.sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_capture_anchor();
CREATE CONSTRAINT TRIGGER historical_capture_anchor AFTER INSERT ON public.erp_drawer_mapping_evidence DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.historical_capture_anchor();
CREATE FUNCTION public.historical_consumption_anchor() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public AS $$
BEGIN
 IF NEW.consumed_xid IS NOT NULL AND NOT EXISTS(SELECT 1 FROM public.sales_drawer_recovery_resolution z WHERE z.branch_id=NEW.branch_id AND z.approval_id=NEW.approval_id AND z.operation_id=NEW.operation_id AND z.resolution_id=NEW.resolution_id AND z.created_xid=NEW.consumed_xid AND z.executor_id=NEW.executor_id AND z.resulting_shift_version=NEW.expected_shift_version+1)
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
 IF OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR NEW.consumed_xid IS DISTINCT FROM pg_current_xact_id()
 OR (to_jsonb(NEW)-ARRAY['consumed_at','consumed_xid']) IS DISTINCT FROM (to_jsonb(OLD)-ARRAY['consumed_at','consumed_xid'])
 THEN RAISE EXCEPTION 'Invalid dedicated approval transition'; END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION public.historical_approval_immutable() FROM PUBLIC;
CREATE TRIGGER historical_approval_immutable BEFORE UPDATE OR DELETE ON public.sales_drawer_recovery_approval FOR EACH ROW EXECUTE FUNCTION public.historical_approval_immutable();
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
 OR r.observed_centavos IS DISTINCT FROM m.amount_centavos OR r.observed_direction IS DISTINCT FROM CASE WHEN m.kind='CashIn' THEN 'In' ELSE 'Out' END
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
