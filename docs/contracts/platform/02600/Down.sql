-- Review candidate. Refuse destructive removal after prospective evidence exists.
DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence) OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval) OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_resolution)
 THEN RAISE EXCEPTION 'Historical accounting evidence exists; restore verified backup'; END IF;
END $$;
DROP FUNCTION public.historical_issue(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,bigint,text,text);
DROP TRIGGER historical_approval_no_truncate ON public.sales_drawer_recovery_approval;
DROP TRIGGER historical_approval_immutable ON public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_approval_immutable();
DROP TRIGGER aa_historical_authority_fence ON public.sales_drawer_recovery_approval;
DO $ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_drawer_recovery_approval'] LOOP
 EXECUTE format('DROP TRIGGER historical_approval_collision ON public.%I',t);
 END LOOP;
END $;
DROP FUNCTION public.historical_approval_collision();
DROP TRIGGER historical_review_admission ON public.sales_drawer_recovery_review;
DROP FUNCTION public.historical_review_admission();
DROP TRIGGER historical_consumption_anchor ON public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_consumption_anchor();
DROP TRIGGER historical_capture_anchor ON public.sales_drawer_operation;
DROP TRIGGER historical_capture_anchor ON public.erp_drawer_mapping_evidence;
DROP FUNCTION public.historical_capture_anchor();
DROP FUNCTION public.historical_consume(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text);
DROP FUNCTION public.historical_command(public.sales_drawer_recovery_approval);
DROP FUNCTION public.historical_plan(public.erp_drawer_mapping_evidence,public.sales_drawer_recovery_review,public.sales_drawer_recovery_approval);
DROP TABLE public.sales_drawer_recovery_resolution;
DROP TABLE public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_capture(uuid,uuid,uuid,uuid,uuid,bigint,text,text,text,text);
DROP TRIGGER zz_historical_original_tag ON public.sales_drawer_operation;
DROP TRIGGER zz_historical_original_tag ON public.sales_approval;
DROP FUNCTION public.historical_original_tag();
DROP FUNCTION public.historical_mapping(public.erp_drawer_mapping_evidence);
DROP FUNCTION public.historical_attestation(public.erp_drawer_mapping_evidence);
DROP TABLE public.erp_drawer_mapping_evidence;
ALTER TABLE public.sales_cash_movement DROP COLUMN historical_effect_xid;
ALTER TABLE public.sales_drawer_operation DROP COLUMN historical_intent_xid,DROP COLUMN historical_applied_xid;
ALTER TABLE public.sales_approval DROP COLUMN historical_consumed_xid;
DROP FUNCTION public.historical_hash(bytea);
DROP FUNCTION public.historical_frame(text,text[]);
DROP FUNCTION public.historical_named_session(uuid,uuid,uuid,text,timestamptz);
DROP FUNCTION public.historical_named_grant(uuid,uuid,text);
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['sessions','named_users','branch_members','branch_roles','role_assignments','role_permissions','branch_features','platform_device','erp_posting_map','erp_period','erp_account','platform_recovery_hold','sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_register','sales_drawer_recovery_review']
 LOOP EXECUTE format('DROP TRIGGER aa_historical_authority_fence ON public.%I',t); END LOOP;
END $$;
DROP FUNCTION public.historical_fence_change();
DROP FUNCTION public.historical_fence_begin();
DROP TABLE public.platform_historical_fence;
