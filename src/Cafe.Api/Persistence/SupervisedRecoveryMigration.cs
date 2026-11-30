using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002400_SupervisedRecovery")]
public sealed class SupervisedRecoveryMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""

 CREATE TABLE sales_delivery_recovery_review(
 branch_id uuid NOT NULL,review_id uuid NOT NULL,sale_id uuid NOT NULL,delivery_version bigint NOT NULL CHECK(delivery_version>0),sale_version bigint NOT NULL CHECK(sale_version>0),
 original_assignee_id uuid NOT NULL,observer_id uuid NOT NULL CHECK(observer_id<>original_assignee_id),observation text NOT NULL CHECK(observation IN ('Unknown','Disputed','ReturnedOriginalSuitable')),
 evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),evidence_digest text NOT NULL CHECK(evidence_digest ~ '^[A-F0-9]{64}$'),created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,review_id),FOREIGN KEY(branch_id,sale_id) REFERENCES sales_delivery,FOREIGN KEY(branch_id,original_assignee_id) REFERENCES branch_members,FOREIGN KEY(branch_id,observer_id) REFERENCES branch_members);
 CREATE TABLE sales_delivery_recovery_approval(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,review_id uuid NOT NULL,resolution_id uuid NOT NULL,executor_id uuid NOT NULL,approver_id uuid NOT NULL CHECK(approver_id<>executor_id),
 approver_session_id uuid NOT NULL,command_digest text NOT NULL CHECK(command_digest ~ '^[A-F0-9]{64}$'),expires_at timestamptz NOT NULL,created_at timestamptz NOT NULL,consumed_at timestamptz,consumed_xid xid8,
 PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,resolution_id),FOREIGN KEY(branch_id,review_id) REFERENCES sales_delivery_recovery_review,
 FOREIGN KEY(branch_id,executor_id) REFERENCES branch_members,FOREIGN KEY(branch_id,approver_id) REFERENCES branch_members,FOREIGN KEY(approver_session_id,approver_id) REFERENCES sessions("Id","ActorId"),
 CHECK(expires_at>created_at AND expires_at<=created_at+interval '10 minutes'),CHECK((consumed_at IS NULL)=(consumed_xid IS NULL)),CHECK(consumed_at IS NULL OR consumed_at BETWEEN created_at AND expires_at));
 CREATE TABLE sales_delivery_recovery_resolution(
 branch_id uuid NOT NULL,resolution_id uuid NOT NULL,approval_id uuid NOT NULL,review_id uuid NOT NULL,sale_id uuid NOT NULL,delivery_version bigint NOT NULL CHECK(delivery_version>0),sale_version bigint NOT NULL CHECK(sale_version>0),
 original_assignee_id uuid NOT NULL,executor_id uuid NOT NULL CHECK(executor_id<>original_assignee_id),created_at timestamptz NOT NULL,created_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
 PRIMARY KEY(branch_id,resolution_id),UNIQUE(branch_id,approval_id),UNIQUE(branch_id,sale_id,delivery_version),FOREIGN KEY(branch_id,approval_id) REFERENCES sales_delivery_recovery_approval,
 FOREIGN KEY(branch_id,review_id) REFERENCES sales_delivery_recovery_review,FOREIGN KEY(branch_id,sale_id) REFERENCES sales_delivery,FOREIGN KEY(branch_id,original_assignee_id) REFERENCES branch_members,FOREIGN KEY(branch_id,executor_id) REFERENCES branch_members);
 CREATE TABLE sales_drawer_recovery_review(
 branch_id uuid NOT NULL,review_id uuid NOT NULL,operation_id uuid NOT NULL,shift_id uuid NOT NULL,shift_version bigint NOT NULL CHECK(shift_version>0),drawer_id uuid NOT NULL,terminal_id uuid NOT NULL,custody_epoch bigint NOT NULL CHECK(custody_epoch>0),
 original_actor_id uuid NOT NULL,original_business_date date NOT NULL,intent_digest text NOT NULL CHECK(intent_digest ~ '^[A-F0-9]{64}$'),observer_id uuid NOT NULL CHECK(observer_id<>original_actor_id),
 observation text NOT NULL CHECK(observation IN ('Unknown','NoEffect','Applied','Discrepancy')),observed_direction text CHECK(observed_direction IN ('In','Out')),observed_centavos bigint CHECK(observed_centavos>=0),observed_effect_at timestamptz,
 evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),evidence_digest text NOT NULL CHECK(evidence_digest ~ '^[A-F0-9]{64}$'),created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,review_id),FOREIGN KEY(branch_id,operation_id) REFERENCES sales_drawer_operation,FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift,
 FOREIGN KEY(branch_id,observer_id) REFERENCES branch_members,FOREIGN KEY(branch_id,original_actor_id) REFERENCES branch_members,
 CHECK(observed_effect_at IS NULL OR observed_effect_at<=created_at),
 CHECK(observation<>'Unknown' OR (observed_direction IS NULL AND observed_centavos IS NULL AND observed_effect_at IS NULL)),
 CHECK(observation<>'NoEffect' OR (observed_direction IS NULL AND observed_centavos IS NOT NULL AND observed_centavos=0 AND observed_effect_at IS NULL)));
 CREATE FUNCTION platform_recovery_grant(b uuid,a uuid,act text) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT EXISTS(SELECT 1 FROM branch_members WHERE "BranchId"=b AND "ActorId"=a AND "Enabled")
 AND EXISTS(SELECT 1 FROM branch_features WHERE "BranchId"=b AND "Feature"='sales' AND "Enabled")
 AND (EXISTS(SELECT 1 FROM named_users WHERE "Id"=a AND "IsOwner") OR EXISTS(SELECT 1 FROM role_assignments r JOIN role_permissions p USING("BranchId","RoleId") WHERE r."BranchId"=b AND r."ActorId"=a AND p."Feature"='sales' AND p."Action"=act)
 OR (NOT EXISTS(SELECT 1 FROM named_users WHERE "Id"=a) AND EXISTS(SELECT 1 FROM branch_grants WHERE "BranchId"=b AND "ActorId"=a AND "Feature"='sales' AND "Action"=act)));
 $$;
 CREATE FUNCTION platform_driver_eligible(b uuid,a uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT platform_recovery_grant(b,a,'delivery.read') AND platform_recovery_grant(b,a,'delivery-dispatch') AND platform_recovery_grant(b,a,'delivery-deliver') AND platform_recovery_grant(b,a,'delivery-fail');
 $$;
 -- Tag only new recovery receipts/audit/outbox with the outer transaction ID.
 -- EF SaveChanges uses subtransactions; xmin alone is not the outer transaction proof.
 -- Existing historical rows remain NULL and unchanged.
 ALTER TABLE mutation_receipts ADD COLUMN recovery_xid xid8;
 ALTER TABLE audit_entries ADD COLUMN recovery_xid xid8;
 ALTER TABLE outbox ADD COLUMN recovery_xid xid8;
 CREATE FUNCTION platform_tag_recovery_write() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 NEW.recovery_xid=NULL;
 IF TG_TABLE_NAME='mutation_receipts' THEN
 IF NEW."Operation" IN ('sales.delivery-custody-review.delivery-custody-review','sales.delivery-custody-approve.delivery-custody-approve','sales.delivery-custody-resolve.delivery-custody-resolve','sales.drawer-recovery-review.drawer-recovery-review') THEN NEW.recovery_xid=pg_current_xact_id(); END IF;
 ELSIF TG_TABLE_NAME='audit_entries' THEN
 IF NEW."Feature"='sales' AND NEW."Action" IN ('delivery-custody-review','delivery-custody-approve','delivery-custody-resolve','drawer-recovery-review') THEN NEW.recovery_xid=pg_current_xact_id(); END IF;
 ELSE
 IF NEW."Type"='sales.delivery-failed' AND NEW."Payload"::jsonb ? 'resolutionId' THEN NEW.recovery_xid=pg_current_xact_id(); END IF;
 END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_recovery_receipt_tag BEFORE INSERT ON mutation_receipts FOR EACH ROW EXECUTE FUNCTION platform_tag_recovery_write();
 CREATE TRIGGER platform_recovery_audit_tag BEFORE INSERT ON audit_entries FOR EACH ROW EXECUTE FUNCTION platform_tag_recovery_write();
 CREATE TRIGGER platform_recovery_outbox_tag BEFORE INSERT ON outbox FOR EACH ROW EXECUTE FUNCTION platform_tag_recovery_write();
 CREATE FUNCTION platform_recovery_receipt(b uuid,actor uuid,source uuid,resource uuid,act text) RETURNS boolean LANGUAGE sql AS $$
 SELECT EXISTS(SELECT 1 FROM mutation_receipts r WHERE r."BranchId"=b AND r."ActorId"=actor AND r."SourceId"=source AND r."Resource"=resource::text AND r."Operation"='sales.'||act||'.'||act AND r.recovery_xid=pg_current_xact_id())
 AND EXISTS(SELECT 1 FROM audit_entries a WHERE a."BranchId"=b AND a."ActorId"=actor AND a."Feature"='sales' AND a."Action"=act AND a."Entity"='sales.'||act AND a."EntityId"=resource::text AND a."Correlation"=source::text AND a.recovery_xid=pg_current_xact_id());
 $$;
 CREATE FUNCTION platform_revoked_dispatch(b uuid,s uuid,dv bigint,sv bigint,driver uuid) RETURNS boolean LANGUAGE sql AS $$
 SELECT NOT platform_driver_eligible(b,driver) AND EXISTS(
 SELECT 1 FROM sales_delivery d JOIN sales_order o USING(branch_id,sale_id) JOIN sales_shift sh USING(branch_id,shift_id)
 WHERE d.branch_id=b AND d.sale_id=s AND d.version=dv AND d.assignee_id=driver AND d.state='Dispatched' AND o.state='Ready' AND o.version=sv AND sh.state='Open'
 AND (SELECT coalesce(sum(applied_centavos),0) FROM sales_tender t WHERE t.branch_id=b AND t.sale_id=s AND t.state='Confirmed')=(o.bill_snapshot->>'total')::bigint
 AND NOT EXISTS(SELECT 1 FROM sales_exchange x WHERE x.branch_id=b AND x.shift_id=sh.shift_id AND x.state='Pending')
 AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation x WHERE x.branch_id=b AND x.shift_id=sh.shift_id AND x.state='Pending')
 AND NOT EXISTS(SELECT 1 FROM sales_mixed_intent x WHERE x.branch_id=b AND x.shift_id=sh.shift_id AND x.state='Pending'));
 $$;
 CREATE FUNCTION platform_recovery_review_guard() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Recovery evidence immutable'; END IF;
 IF NOT platform_recovery_grant(NEW.branch_id,NEW.observer_id,'delivery-custody-review') OR NOT platform_revoked_dispatch(NEW.branch_id,NEW.sale_id,NEW.delivery_version,NEW.sale_version,NEW.original_assignee_id)
 THEN RAISE EXCEPTION 'Recovery review requires current revoked dispatched custody'; END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_dispatch_review_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_delivery_recovery_review FOR EACH ROW EXECUTE FUNCTION platform_recovery_review_guard();
 CREATE FUNCTION platform_recovery_review_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT platform_recovery_receipt(NEW.branch_id,NEW.observer_id,NEW.review_id,NEW.sale_id,'delivery-custody-review') THEN RAISE EXCEPTION 'Recovery review requires same-transaction receipt and audit'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER platform_dispatch_review_receipt AFTER INSERT ON sales_delivery_recovery_review DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION platform_recovery_review_receipt();
 CREATE FUNCTION platform_valid_dispatch_approval(a sales_delivery_recovery_approval) RETURNS boolean LANGUAGE sql AS $$
 SELECT EXISTS(SELECT 1 FROM sales_delivery_recovery_review r JOIN sessions s ON s."Id"=a.approver_session_id AND s."ActorId"=a.approver_id
 WHERE r.branch_id=a.branch_id AND r.review_id=a.review_id AND r.observation='ReturnedOriginalSuitable'
 AND r.observer_id NOT IN (a.approver_id,a.executor_id) AND r.original_assignee_id NOT IN (a.approver_id,a.executor_id)
 AND NOT s."Revoked" AND s."ExpiresAt">now() AND a.expires_at>now()
 AND platform_recovery_grant(a.branch_id,a.approver_id,'delivery-custody-approve') AND platform_recovery_grant(a.branch_id,a.executor_id,'delivery-custody-resolve')
 AND platform_revoked_dispatch(r.branch_id,r.sale_id,r.delivery_version,r.sale_version,r.original_assignee_id)
 AND NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_review x WHERE x.branch_id=r.branch_id AND x.sale_id=r.sale_id AND x.delivery_version=r.delivery_version AND (x.observation='Disputed' OR (x.observation='Unknown' AND x.created_at>=r.created_at))));
 $$;
 CREATE FUNCTION platform_dispatch_approval_guard() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Recovery approval immutable'; END IF;
 IF TG_OP='INSERT' THEN
 IF NEW.consumed_at IS NOT NULL OR NEW.consumed_xid IS NOT NULL OR NOT platform_valid_dispatch_approval(NEW) THEN RAISE EXCEPTION 'Invalid recovery approval'; END IF;
 ELSE
 IF OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR NEW.consumed_xid IS NOT NULL OR (to_jsonb(NEW)-ARRAY['consumed_at','consumed_xid'])<>(to_jsonb(OLD)-ARRAY['consumed_at','consumed_xid']) OR NOT platform_valid_dispatch_approval(OLD) THEN RAISE EXCEPTION 'Invalid recovery approval consumption'; END IF;
 NEW.consumed_xid=pg_current_xact_id();
 END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_dispatch_approval_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_delivery_recovery_approval FOR EACH ROW EXECUTE FUNCTION platform_dispatch_approval_guard();
 CREATE FUNCTION platform_dispatch_approval_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE r sales_delivery_recovery_review%ROWTYPE;
 BEGIN
 SELECT * INTO STRICT r FROM sales_delivery_recovery_review WHERE branch_id=NEW.branch_id AND review_id=NEW.review_id;
 IF TG_OP='INSERT' THEN
 IF NOT platform_recovery_receipt(NEW.branch_id,NEW.approver_id,NEW.approval_id,r.sale_id,'delivery-custody-approve') THEN RAISE EXCEPTION 'Recovery approval requires same-transaction receipt and audit'; END IF;
 ELSE
 IF NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_resolution x WHERE x.branch_id=NEW.branch_id AND x.approval_id=NEW.approval_id AND x.resolution_id=NEW.resolution_id AND x.created_xid=pg_current_xact_id()) THEN RAISE EXCEPTION 'Recovery approval consumed without exact resolution'; END IF;
 END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER platform_dispatch_approval_receipt AFTER INSERT OR UPDATE ON sales_delivery_recovery_approval DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION platform_dispatch_approval_receipt();
 CREATE FUNCTION platform_dispatch_resolution_guard() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Recovery resolution immutable'; END IF;
 IF NEW.created_xid<>pg_current_xact_id() OR NOT EXISTS(
 SELECT 1 FROM sales_delivery_recovery_approval a JOIN sales_delivery_recovery_review r USING(branch_id,review_id)
 WHERE a.branch_id=NEW.branch_id AND a.approval_id=NEW.approval_id AND a.resolution_id=NEW.resolution_id AND a.review_id=NEW.review_id AND a.executor_id=NEW.executor_id AND a.consumed_at IS NOT NULL AND a.consumed_xid=pg_current_xact_id()
 AND r.sale_id=NEW.sale_id AND r.delivery_version=NEW.delivery_version AND r.sale_version=NEW.sale_version AND r.original_assignee_id=NEW.original_assignee_id AND platform_valid_dispatch_approval(a))
 THEN RAISE EXCEPTION 'Recovery resolution requires exact current consumed approval'; END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_dispatch_resolution_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_delivery_recovery_resolution FOR EACH ROW EXECUTE FUNCTION platform_dispatch_resolution_guard();
 -- Additional trigger: do not replace or suppress sales_delivery_guard.
 CREATE FUNCTION platform_guard_revoked_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF OLD.state='Dispatched' AND NEW.state IN ('Failed','Delivered') AND NOT platform_driver_eligible(OLD.branch_id,OLD.assignee_id) THEN
 IF NEW.state<>'Failed' OR NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_resolution r WHERE r.branch_id=OLD.branch_id AND r.sale_id=OLD.sale_id AND r.delivery_version=OLD.version AND r.original_assignee_id=OLD.assignee_id AND r.created_xid=pg_current_xact_id())
 THEN RAISE EXCEPTION 'Revoked driver requires supervised recovery'; END IF;
 END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_revoked_delivery_guard BEFORE UPDATE ON sales_delivery FOR EACH ROW EXECUTE FUNCTION platform_guard_revoked_delivery();
 CREATE FUNCTION platform_dispatch_resolution_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT EXISTS(SELECT 1 FROM sales_delivery d JOIN sales_order o USING(branch_id,sale_id) WHERE d.branch_id=NEW.branch_id AND d.sale_id=NEW.sale_id AND d.state='Failed' AND d.version=NEW.delivery_version+1 AND d.assignee_id=NEW.original_assignee_id AND d.xmin=pg_current_xact_id()::xid AND o.state='Ready' AND o.version=NEW.sale_version)
 OR NOT platform_recovery_receipt(NEW.branch_id,NEW.executor_id,NEW.resolution_id,NEW.sale_id,'delivery-custody-resolve')
 OR NOT EXISTS(SELECT 1 FROM audit_entries a WHERE a."BranchId"=NEW.branch_id AND a."ActorId"=NEW.executor_id AND a."Entity"='sales.delivery-custody-resolved' AND a."Correlation"=NEW.resolution_id::text AND a.recovery_xid=pg_current_xact_id())
 OR NOT EXISTS(SELECT 1 FROM outbox o WHERE o."BranchId"=NEW.branch_id AND o."Type"='sales.delivery-failed' AND o."Payload"::jsonb->>'resolutionId'=NEW.resolution_id::text AND o."Payload"::jsonb->>'saleId'=NEW.sale_id::text AND o.recovery_xid=pg_current_xact_id())
 THEN RAISE EXCEPTION 'Recovery resolution requires exact same-transaction transition, receipt, audit and outbox'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER platform_dispatch_resolution_receipt AFTER INSERT ON sales_delivery_recovery_resolution DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION platform_dispatch_resolution_receipt();
 CREATE FUNCTION platform_drawer_recovery_guard() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Recovery evidence immutable'; END IF;
 IF NOT platform_recovery_grant(NEW.branch_id,NEW.observer_id,'drawer-recovery-review') OR NOT EXISTS(
 SELECT 1 FROM sales_drawer_operation d JOIN sales_shift s USING(branch_id,shift_id)
 WHERE d.branch_id=NEW.branch_id AND d.operation_id=NEW.operation_id AND d.state='Pending' AND d.finance_required AND s.state='Open'
 AND s.shift_id=NEW.shift_id AND s.version=NEW.shift_version AND s.drawer_id=NEW.drawer_id AND s.terminal_id=NEW.terminal_id AND d.terminal_id=NEW.terminal_id
 AND s.custody_epoch=NEW.custody_epoch AND d.custody_epoch=NEW.custody_epoch AND s.cashier_id=NEW.original_actor_id AND d.actor_id=NEW.original_actor_id AND s.business_date=NEW.original_business_date
 AND (NEW.observation<>'Applied' OR (NEW.observed_centavos IS NOT NULL AND NEW.observed_centavos=d.amount_centavos AND NEW.observed_direction IS NOT NULL AND NEW.observed_direction=CASE WHEN d.kind='CashIn' THEN 'In' ELSE 'Out' END)))
 THEN RAISE EXCEPTION 'Drawer recovery review requires exact pending custody and effect'; END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_drawer_recovery_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_drawer_recovery_review FOR EACH ROW EXECUTE FUNCTION platform_drawer_recovery_guard();
 CREATE FUNCTION platform_drawer_recovery_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT platform_recovery_receipt(NEW.branch_id,NEW.observer_id,NEW.review_id,NEW.operation_id,'drawer-recovery-review') THEN RAISE EXCEPTION 'Drawer review requires same-transaction receipt and audit'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER platform_drawer_recovery_receipt AFTER INSERT ON sales_drawer_recovery_review DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION platform_drawer_recovery_receipt();
 CREATE TRIGGER platform_dispatch_review_no_truncate BEFORE TRUNCATE ON sales_delivery_recovery_review FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_dispatch_approval_no_truncate BEFORE TRUNCATE ON sales_delivery_recovery_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_dispatch_resolution_no_truncate BEFORE TRUNCATE ON sales_delivery_recovery_resolution FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER platform_drawer_review_no_truncate BEFORE TRUNCATE ON sales_drawer_recovery_review FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
