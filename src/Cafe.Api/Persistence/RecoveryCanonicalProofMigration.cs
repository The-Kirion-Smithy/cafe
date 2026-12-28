using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002500_RecoveryCanonicalProof")]
public sealed class RecoveryCanonicalProofMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""

 -- Only new proofs; no historical receipt or 02400 trigger is rewritten.
 CREATE TABLE platform_recovery_proof(
 branch_id uuid NOT NULL,action text NOT NULL CHECK(action IN ('delivery-custody-review','delivery-custody-approve','delivery-custody-resolve','drawer-recovery-review')),
 source_id uuid NOT NULL,actor_id uuid NOT NULL,session_id uuid NOT NULL,resource text NOT NULL,key text NOT NULL,
 command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),command_digest text NOT NULL CHECK(command_digest ~ '^[A-F0-9]{64}$'),
 evidence_json text NOT NULL CHECK(jsonb_typeof(evidence_json::jsonb)='object'),intent_json text CHECK(jsonb_typeof(intent_json::jsonb)='object'),
 result_json text NOT NULL CHECK(jsonb_typeof(result_json::jsonb)='object'),created_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
 PRIMARY KEY(branch_id,action,source_id),UNIQUE(branch_id,action,key),
 FOREIGN KEY(branch_id,actor_id) REFERENCES branch_members,FOREIGN KEY(session_id,actor_id) REFERENCES sessions("Id","ActorId"),
 CHECK((action='drawer-recovery-review')=(intent_json IS NOT NULL)));
 CREATE FUNCTION rf01_hash(v text) RETURNS text LANGUAGE sql IMMUTABLE STRICT AS $$
 SELECT upper(encode(sha256(convert_to(v,'UTF8')),'hex'));
 $$;
 CREATE FUNCTION rf01_proof_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN RAISE EXCEPTION 'Recovery canonical proof immutable'; END $$;
 CREATE TRIGGER rf01_proof_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON platform_recovery_proof FOR EACH STATEMENT EXECUTE FUNCTION rf01_proof_immutable();
 CREATE FUNCTION rf01_check_proof() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE p platform_recovery_proof%ROWTYPE; r sales_delivery_recovery_review%ROWTYPE; a sales_delivery_recovery_approval%ROWTYPE;
 z sales_delivery_recovery_resolution%ROWTYPE; d sales_drawer_recovery_review%ROWTYPE; o sales_drawer_operation%ROWTYPE;
 raw jsonb; evidence jsonb; cmd jsonb; expected jsonb; intent jsonb; base jsonb; action_name text; b uuid; src uuid;
 BEGIN
 b=NEW.branch_id;
 CASE TG_TABLE_NAME
 WHEN 'platform_recovery_proof' THEN action_name=NEW.action;src=NEW.source_id;
 WHEN 'sales_delivery_recovery_review' THEN action_name='delivery-custody-review';src=NEW.review_id;
 WHEN 'sales_delivery_recovery_approval' THEN
   IF TG_OP='UPDATE' THEN RETURN NULL; END IF;
   action_name='delivery-custody-approve';src=NEW.approval_id;
 WHEN 'sales_delivery_recovery_resolution' THEN action_name='delivery-custody-resolve';src=NEW.resolution_id;
 WHEN 'sales_drawer_recovery_review' THEN action_name='drawer-recovery-review';src=NEW.review_id;
 END CASE;
 SELECT * INTO p FROM platform_recovery_proof WHERE branch_id=b AND action=action_name AND source_id=src;
 IF NOT FOUND OR p.created_xid<>pg_current_xact_id() THEN RAISE EXCEPTION 'RF01 missing same-transaction canonical proof'; END IF;
 IF rf01_hash(p.command_json)<>p.command_digest THEN RAISE EXCEPTION 'RF01 canonical command digest mismatch'; END IF;
 IF NOT EXISTS(SELECT 1 FROM sessions s WHERE s."Id"=p.session_id AND s."ActorId"=p.actor_id AND NOT s."Revoked" AND s."ExpiresAt">now())
 OR NOT platform_recovery_grant(b,p.actor_id,p.action) THEN RAISE EXCEPTION 'RF01 current recovery actor or session mismatch'; END IF;
 IF NOT EXISTS(SELECT 1 FROM mutation_receipts m WHERE m."BranchId"=b AND m."ActorId"=p.actor_id AND m."SourceId"=src AND m."Resource"=p.resource AND m."Key"=p.key AND m."Operation"='sales.'||p.action||'.'||p.action AND m."Digest"=p.command_digest AND m."Result"=p.result_json AND m.recovery_xid=p.created_xid)
 OR NOT EXISTS(SELECT 1 FROM audit_entries x WHERE x."BranchId"=b AND x."ActorId"=p.actor_id AND x."Feature"='sales' AND x."Action"=p.action AND x."Entity"='mutation' AND x."EntityId"=p.resource AND x."Reason"=p.command_digest AND x."Correlation"=p.key AND x.recovery_xid=p.created_xid)
 OR NOT platform_recovery_receipt(b,p.actor_id,src,p.resource::uuid,p.action)
 THEN RAISE EXCEPTION 'RF01 exact same-transaction digest result receipt and audit required'; END IF;
 raw=p.command_json::jsonb;evidence=p.evidence_json::jsonb;cmd=evidence->'command';
 IF p.action='delivery-custody-review' THEN
   SELECT * INTO STRICT r FROM sales_delivery_recovery_review WHERE branch_id=b AND review_id=src;
   expected=jsonb_build_object('reviewId',r.review_id,'saleId',r.sale_id,'deliveryVersion',r.delivery_version,'saleVersion',r.sale_version,'originalAssigneeId',r.original_assignee_id,'observation',r.observation,'evidenceReference',r.evidence_reference,'reason',r.reason);
   IF p.actor_id<>r.observer_id OR p.resource<>r.sale_id::text OR evidence IS DISTINCT FROM jsonb_build_object('branch',b,'observer',r.observer_id,'command',expected)
   OR rf01_hash(p.evidence_json)<>r.evidence_digest
   OR (raw-ARRAY['evidenceReference','reason']) IS DISTINCT FROM (expected-ARRAY['evidenceReference','reason'])
   OR regexp_replace(raw->>'evidenceReference','^[[:space:]]+|[[:space:]]+$','','g') IS DISTINCT FROM r.evidence_reference
   OR regexp_replace(raw->>'reason','^[[:space:]]+|[[:space:]]+$','','g') IS DISTINCT FROM r.reason THEN RAISE EXCEPTION 'RF01 dispatch review canonical lineage mismatch'; END IF;
   expected=jsonb_build_object('reviewId',r.review_id,'saleId',r.sale_id,'deliveryVersion',r.delivery_version,'observation',r.observation,'evidenceDigest',r.evidence_digest);
 ELSIF p.action IN ('delivery-custody-approve','delivery-custody-resolve') THEN
   IF p.action='delivery-custody-approve' THEN
    SELECT * INTO STRICT a FROM sales_delivery_recovery_approval WHERE branch_id=b AND approval_id=src;
   ELSE
    SELECT * INTO STRICT z FROM sales_delivery_recovery_resolution WHERE branch_id=b AND resolution_id=src;
    SELECT * INTO STRICT a FROM sales_delivery_recovery_approval WHERE branch_id=b AND approval_id=z.approval_id;
   END IF;
   SELECT * INTO STRICT r FROM sales_delivery_recovery_review WHERE branch_id=b AND review_id=a.review_id;
   IF NOT EXISTS(SELECT 1 FROM platform_recovery_proof q WHERE q.branch_id=b AND q.action='delivery-custody-review' AND q.source_id=r.review_id AND rf01_hash(q.evidence_json)=r.evidence_digest)
   THEN RAISE EXCEPTION 'RF01 approval requires canonical review'; END IF;
   base=jsonb_build_object('resolutionId',a.resolution_id,'saleId',r.sale_id,'deliveryVersion',r.delivery_version,'saleVersion',r.sale_version,'originalAssigneeId',r.original_assignee_id,'reviewId',r.review_id,'recoveryApprovalId',a.approval_id);
   IF (cmd-'evidenceDigest') IS DISTINCT FROM base OR upper(cmd->>'evidenceDigest') IS DISTINCT FROM r.evidence_digest
   OR evidence IS DISTINCT FROM jsonb_build_object('branch',b,'executor',a.executor_id,'command',cmd) OR rf01_hash(p.evidence_json)<>a.command_digest OR p.resource<>r.sale_id::text THEN RAISE EXCEPTION 'RF01 approval canonical digest or branch/version lineage mismatch'; END IF;
   IF p.action='delivery-custody-approve' THEN
    IF p.actor_id<>a.approver_id OR p.session_id<>a.approver_session_id OR raw IS DISTINCT FROM jsonb_build_object('approvalId',a.approval_id,'executorId',a.executor_id,'command',cmd) THEN RAISE EXCEPTION 'RF01 forged approval actor or command'; END IF;
    expected=jsonb_build_object('approvalId',a.approval_id,'action','delivery-custody-resolve');
   ELSE
    IF p.actor_id<>a.executor_id OR raw IS DISTINCT FROM cmd OR a.consumed_xid IS DISTINCT FROM p.created_xid OR z.created_xid<>p.created_xid
    OR NOT EXISTS(SELECT 1 FROM platform_recovery_proof q WHERE q.branch_id=b AND q.action='delivery-custody-approve' AND q.source_id=a.approval_id AND rf01_hash(q.evidence_json)=a.command_digest)
    THEN RAISE EXCEPTION 'RF01 resolution requires exact canonical consumed approval'; END IF;
    IF NOT EXISTS(SELECT 1 FROM audit_entries x WHERE x."BranchId"=b AND x."ActorId"=p.actor_id AND x."Feature"='sales' AND x."Action"=p.action AND x."Entity"='sales.delivery-custody-resolved' AND x."EntityId"=p.resource AND x."Correlation"=src::text AND x.recovery_xid=p.created_xid AND x."Reason"::jsonb=jsonb_build_object('resolutionId',src,'reviewId',r.review_id,'recoveryApprovalId',a.approval_id,'originalAssignee',r.original_assignee_id,'executor',a.executor_id,'priorVersion',r.delivery_version))
    OR NOT EXISTS(SELECT 1 FROM outbox x WHERE x."BranchId"=b AND x."Type"='sales.delivery-failed' AND x.recovery_xid=p.created_xid AND x."Payload"::jsonb=jsonb_build_object('saleId',r.sale_id,'state','Failed','resolutionId',src)) THEN RAISE EXCEPTION 'RF01 exact resolution audit and outbox lineage required'; END IF;
    expected=jsonb_build_object('resolutionId',src,'saleId',r.sale_id,'deliveryVersion',r.delivery_version+1,'saleVersion',r.sale_version,'state','Failed');
   END IF;
 ELSE
   SELECT * INTO STRICT d FROM sales_drawer_recovery_review WHERE branch_id=b AND review_id=src;
   SELECT * INTO STRICT o FROM sales_drawer_operation WHERE branch_id=b AND operation_id=d.operation_id;
   base=jsonb_build_object('id',o.operation_id,'shift',o.shift_id,'epoch',o.custody_epoch,'actor',o.actor_id,'terminal',o.terminal_id,'kind',o.kind,'amount',o.amount_centavos,'reason',o.reason,'approval',o.approval_id,'state',o.state);
   IF p.intent_json::jsonb IS DISTINCT FROM base OR rf01_hash(p.intent_json)<>d.intent_digest THEN RAISE EXCEPTION 'RF01 original drawer intent digest mismatch'; END IF;
   intent=jsonb_build_object('operationId',d.operation_id,'shiftId',d.shift_id,'shiftVersion',d.shift_version,'drawerId',d.drawer_id,'terminalId',d.terminal_id,'custodyEpoch',d.custody_epoch,'originalActorId',d.original_actor_id,'originalBusinessDate',d.original_business_date,'kind',o.kind,'amountCentavos',o.amount_centavos,'direction',CASE WHEN o.kind='CashIn' THEN 'In' ELSE 'Out' END,'intentDigest',d.intent_digest);
   expected=jsonb_build_object('reviewId',d.review_id,'operationId',d.operation_id,'shiftId',d.shift_id,'expectedShiftVersion',d.shift_version,'intentDigest',d.intent_digest,'observation',d.observation,'observedDirection',d.observed_direction,'observedCentavos',d.observed_centavos,'evidenceReference',d.evidence_reference,'reason',d.reason);
   IF p.actor_id<>d.observer_id OR p.resource<>d.operation_id::text OR evidence IS DISTINCT FROM jsonb_build_object('branch',b,'observer',d.observer_id,'intent',intent,'command',cmd) OR rf01_hash(p.evidence_json)<>d.evidence_digest
   OR (cmd-'observedEffectAt') IS DISTINCT FROM expected OR (cmd->>'observedEffectAt')::timestamptz IS DISTINCT FROM d.observed_effect_at
   OR (raw-ARRAY['intentDigest','evidenceReference','reason','observedEffectAt']) IS DISTINCT FROM (expected-ARRAY['intentDigest','evidenceReference','reason'])
   OR upper(raw->>'intentDigest') IS DISTINCT FROM d.intent_digest OR (raw->>'observedEffectAt')::timestamptz IS DISTINCT FROM d.observed_effect_at
   OR regexp_replace(raw->>'evidenceReference','^[[:space:]]+|[[:space:]]+$','','g') IS DISTINCT FROM d.evidence_reference
   OR regexp_replace(raw->>'reason','^[[:space:]]+|[[:space:]]+$','','g') IS DISTINCT FROM d.reason THEN RAISE EXCEPTION 'RF01 drawer review canonical lineage mismatch'; END IF;
   expected=jsonb_build_object('reviewId',d.review_id,'operationId',d.operation_id,'state','Pending','observation',d.observation,'evidenceDigest',d.evidence_digest);
 END IF;
 IF p.result_json::jsonb IS DISTINCT FROM expected THEN RAISE EXCEPTION 'RF01 canonical result mismatch'; END IF;
 RETURN NULL;
 END $$;
 CREATE FUNCTION rf01_check_tagged_write() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE p platform_recovery_proof%ROWTYPE;
 BEGIN
 IF TG_TABLE_NAME='mutation_receipts' THEN
  SELECT * INTO p FROM platform_recovery_proof q WHERE q.branch_id=NEW."BranchId" AND q.actor_id=NEW."ActorId" AND q.source_id=NEW."SourceId" AND q.resource=NEW."Resource" AND q.key=NEW."Key" AND NEW."Operation"='sales.'||q.action||'.'||q.action AND q.command_digest=NEW."Digest" AND q.result_json=NEW."Result";
 ELSIF TG_TABLE_NAME='audit_entries' THEN
  SELECT * INTO p FROM platform_recovery_proof q WHERE q.branch_id=NEW."BranchId" AND q.actor_id=NEW."ActorId" AND q.action=NEW."Action" AND q.resource=NEW."EntityId"
  AND ((NEW."Entity"='mutation' AND q.key=NEW."Correlation" AND q.command_digest=NEW."Reason") OR (NEW."Entity" IN ('sales.'||q.action,'sales.delivery-custody-resolved') AND q.source_id::text=NEW."Correlation"));
 ELSE
  SELECT * INTO p FROM platform_recovery_proof q WHERE q.branch_id=NEW."BranchId" AND q.action='delivery-custody-resolve' AND q.source_id::text=NEW."Payload"::jsonb->>'resolutionId' AND q.resource=NEW."Payload"::jsonb->>'saleId';
 END IF;
 IF NOT FOUND OR p.created_xid<>pg_current_xact_id() OR p.created_xid<>NEW.recovery_xid THEN RAISE EXCEPTION 'RF01 orphan or prior-transaction recovery lineage'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER zz_rf01_tagged_receipt AFTER INSERT ON mutation_receipts DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.recovery_xid IS NOT NULL) EXECUTE FUNCTION rf01_check_tagged_write();
 CREATE CONSTRAINT TRIGGER zz_rf01_tagged_audit AFTER INSERT ON audit_entries DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.recovery_xid IS NOT NULL) EXECUTE FUNCTION rf01_check_tagged_write();
 CREATE CONSTRAINT TRIGGER zz_rf01_tagged_outbox AFTER INSERT ON outbox DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.recovery_xid IS NOT NULL) EXECUTE FUNCTION rf01_check_tagged_write();
 CREATE CONSTRAINT TRIGGER zz_rf01_proof AFTER INSERT ON platform_recovery_proof DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rf01_check_proof();
 CREATE CONSTRAINT TRIGGER zz_rf01_review AFTER INSERT ON sales_delivery_recovery_review DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rf01_check_proof();
 CREATE CONSTRAINT TRIGGER zz_rf01_approval AFTER INSERT ON sales_delivery_recovery_approval DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rf01_check_proof();
 CREATE CONSTRAINT TRIGGER zz_rf01_resolution AFTER INSERT ON sales_delivery_recovery_resolution DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rf01_check_proof();
 CREATE CONSTRAINT TRIGGER zz_rf01_drawer AFTER INSERT ON sales_drawer_recovery_review DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rf01_check_proof();

 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
