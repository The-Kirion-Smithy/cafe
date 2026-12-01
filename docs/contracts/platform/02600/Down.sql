-- Review candidate. Refuse destructive removal after prospective evidence exists.
DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM public.erp_drawer_mapping_evidence) OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_approval) OR EXISTS(SELECT 1 FROM public.sales_drawer_recovery_resolution)
 OR EXISTS(SELECT 1 FROM public.platform_historical_mutation) OR EXISTS(SELECT 1 FROM public.sales_approval WHERE historical_consumed_xid IS NOT NULL)
 OR EXISTS(SELECT 1 FROM public.sales_drawer_operation WHERE historical_intent_xid IS NOT NULL OR historical_applied_xid IS NOT NULL)
 OR EXISTS(SELECT 1 FROM public.sales_cash_movement WHERE historical_effect_xid IS NOT NULL)
 OR EXISTS(SELECT 1 FROM public.mutation_receipts WHERE historical_xid IS NOT NULL) OR EXISTS(SELECT 1 FROM public.audit_entries WHERE historical_xid IS NOT NULL) OR EXISTS(SELECT 1 FROM public.outbox WHERE historical_xid IS NOT NULL)
 THEN RAISE EXCEPTION 'Historical accounting evidence exists; restore verified backup'; END IF;
END $$;

DROP FUNCTION public.historical_read_mapping(uuid,uuid,uuid,text,uuid);
DROP FUNCTION public.historical_has_mapping(uuid,uuid,uuid,uuid);
DROP FUNCTION public.historical_check_scope(uuid,uuid,uuid,text);
DROP FUNCTION public.historical_capture_replay(uuid,uuid,uuid,uuid,text,text,text,text,text);
DROP FUNCTION public.historical_replay(uuid,text,uuid,uuid,uuid,text,text,text,text,text);
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['platform_historical_mutation','erp_drawer_mapping_evidence','sales_drawer_recovery_approval','sales_drawer_recovery_resolution','mutation_receipts','audit_entries','outbox'] LOOP
 EXECUTE format('DROP TRIGGER historical_mutation_reverse ON public.%I',t);
 END LOOP;
END $$;
DROP FUNCTION public.historical_mutation_reverse();
DROP FUNCTION public.historical_assert_receipt(uuid,text,uuid);
DROP TRIGGER historical_sequence_tag ON public.branch_sequences;
DROP FUNCTION public.historical_sequence_tag();
ALTER TABLE public.branch_sequences DROP COLUMN historical_sequence_xid,DROP COLUMN historical_sequence_start;
DROP TRIGGER historical_mutation_tag ON public.outbox;
DROP TRIGGER historical_mutation_tag ON public.audit_entries;
DROP TRIGGER historical_mutation_tag ON public.mutation_receipts;
DROP FUNCTION public.historical_mutation_tag();
ALTER TABLE public.outbox DROP COLUMN historical_xid,DROP COLUMN historical_outer_xid;
ALTER TABLE public.audit_entries DROP COLUMN historical_xid,DROP COLUMN historical_outer_xid;
ALTER TABLE public.mutation_receipts DROP COLUMN historical_xid,DROP COLUMN historical_outer_xid;
DROP TRIGGER historical_receipt_admission ON public.platform_historical_mutation;
DROP FUNCTION public.historical_receipt_admission();
DROP FUNCTION public.historical_bind_receipt(uuid,text,uuid,uuid,uuid,text,text,text,text,text);
DROP FUNCTION public.historical_receipt_row(uuid,text,uuid,uuid,uuid,text,text,text,text,text);
DROP FUNCTION public.historical_trim_reason(text);
DROP FUNCTION public.historical_resolution_payload(public.sales_drawer_recovery_resolution,public.sales_drawer_recovery_approval,public.erp_drawer_mapping_evidence);
DROP TABLE public.platform_historical_mutation;
DROP FUNCTION public.historical_preview(uuid,uuid,uuid,text,uuid,uuid,uuid,uuid,bigint);
CREATE OR REPLACE FUNCTION public.sales_require_drawer_finance() RETURNS trigger LANGUAGE plpgsql SECURITY INVOKER AS $$
 BEGIN
 IF NEW.finance_required AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j JOIN sales_approval a ON a.branch_id=j.branch_id AND a.approval_id=j.approval_id
 WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id
 AND j.posting_type=CASE NEW.kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END
 AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id AND j.approved_by=a.approved_by
 AND j.created_xid=pg_current_xact_id()
 AND (SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=j.branch_id AND journal_id=j.journal_id)=NEW.amount_centavos)
 THEN RAISE EXCEPTION 'Drawer effect requires exact atomic financial journal'; END IF;
 RETURN NULL;
 END; $$;
CREATE OR REPLACE FUNCTION public.sales_expense_posting_required() RETURNS trigger LANGUAGE plpgsql SECURITY INVOKER AS $$
 BEGIN
 IF NEW.kind='Expense' AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id AND j.posting_type='cash_expense' AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id)
 THEN RAISE EXCEPTION 'Applied expense requires atomic approved accounting posting'; END IF;
 RETURN NULL;
 END; $$;
ALTER FUNCTION public.sales_require_drawer_finance() RESET ALL;
ALTER FUNCTION public.sales_expense_posting_required() RESET ALL;
DROP TRIGGER historical_financial_reverse ON public.erp_journal_line;
DROP TRIGGER historical_financial_reverse ON public.erp_journal;
DROP TRIGGER historical_financial_reverse ON public.sales_drawer_operation;
DROP TRIGGER historical_financial_reverse ON public.sales_cash_movement;
DROP TRIGGER historical_financial_reverse ON public.sales_drawer_recovery_resolution;
DROP FUNCTION public.historical_financial_reverse();
DROP FUNCTION public.historical_assert_resolution(uuid,uuid);
DROP FUNCTION public.historical_seal(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint);
DROP FUNCTION public.historical_post(uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,uuid,bigint,text,text);
DROP TRIGGER historical_movement_tag ON public.sales_cash_movement;
DROP FUNCTION public.historical_movement_tag();
DROP FUNCTION public.historical_stage(uuid,uuid,uuid,uuid,uuid,bigint);
DROP FUNCTION public.historical_issue(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,bigint,text,text);
DROP TRIGGER historical_approval_no_truncate ON public.sales_drawer_recovery_approval;
DROP TRIGGER historical_approval_immutable ON public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_approval_immutable();
DROP TRIGGER aa_historical_authority_fence ON public.sales_drawer_recovery_approval;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_drawer_recovery_approval'] LOOP
 EXECUTE format('DROP TRIGGER historical_approval_collision ON public.%I',t);
 END LOOP;
END $$;
DROP FUNCTION public.historical_approval_collision();
DROP TRIGGER historical_review_admission ON public.sales_drawer_recovery_review;
DROP FUNCTION public.historical_review_admission();
DROP TRIGGER historical_consumption_anchor ON public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_consumption_anchor();
DROP TRIGGER historical_capture_anchor ON public.sales_approval;
DROP TRIGGER historical_capture_anchor ON public.sales_drawer_operation;
DROP TRIGGER historical_capture_anchor ON public.erp_drawer_mapping_evidence;
DROP FUNCTION public.historical_capture_anchor();
DROP FUNCTION public.historical_consume(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text);
DROP FUNCTION public.historical_validate(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text);
DROP FUNCTION public.historical_command(public.sales_drawer_recovery_approval);
DROP FUNCTION public.historical_plan(public.erp_drawer_mapping_evidence,public.sales_drawer_recovery_review,public.sales_drawer_recovery_approval);
DROP TABLE public.sales_drawer_recovery_resolution;
DROP TABLE public.sales_drawer_recovery_approval;
DROP FUNCTION public.historical_capture(uuid,uuid,uuid,uuid,uuid,bigint,text,text,text,text);
DROP FUNCTION public.historical_preflight_capture(uuid,uuid,uuid,uuid,bigint,text);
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
DROP FUNCTION public.historical_device_authorized(uuid,uuid,uuid,timestamptz);
DROP FUNCTION public.historical_named_grant(uuid,uuid,text);
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['sessions','named_users','branch_members','branch_roles','role_assignments','role_permissions','branch_features','platform_device','erp_posting_map','erp_period','erp_account','platform_recovery_hold','sales_approval','erp_finance_approval','sales_delivery_recovery_approval','sales_register','sales_drawer_recovery_review']
 LOOP EXECUTE format('DROP TRIGGER aa_historical_authority_fence ON public.%I',t); END LOOP;
END $$;
DROP FUNCTION public.historical_fence_change();
DROP FUNCTION public.historical_fence_begin();
DROP TABLE public.platform_historical_fence;
