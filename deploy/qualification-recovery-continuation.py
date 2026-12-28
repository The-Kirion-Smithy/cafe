"""D21 isolated 02400 upgrade continuation; only real named HTTP creates business writes."""
import hashlib,json,os,runpy,subprocess,sys
from pathlib import Path
from uuid import UUID,uuid4
def uid():return str(uuid4())
phase,case,statefile=sys.argv[1:]
assert case in ("legacy-continuation","fresh-canonical")
old=json.loads(Path(statefile).read_text())
branch=str(UUID(old["branch"]))
def query(database,sql):
    assert database in ("cafe_qualification","cafe_recovery_ci")
    return subprocess.check_output(["psql","-XqAt","-h","127.0.0.1","-U","cafe","-d",database,"-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only")).decode().strip()
def linked(database):
    return int(query(database,"""SELECT count(*) FROM platform_recovery_proof p JOIN mutation_receipts m ON m."BranchId"=p.branch_id AND m."SourceId"=p.source_id AND m."ActorId"=p.actor_id AND m."Resource"=p.resource AND m."Key"=p.key AND m."Operation"='sales.'||p.action||'.'||p.action AND m."Digest"=p.command_digest AND m."Result"=p.result_json AND m.recovery_xid=p.created_xid WHERE rf01_hash(p.command_json)=p.command_digest AND EXISTS(SELECT 1 FROM audit_entries a WHERE a."BranchId"=p.branch_id AND a."ActorId"=p.actor_id AND a."Feature"='sales' AND a."Action"=p.action AND a."Entity"='mutation' AND a."EntityId"=p.resource AND a."Correlation"=p.key AND a."Reason"=p.command_digest AND a.recovery_xid=p.created_xid)"""))
def resolution_link(database):
    return int(query(database,"""SELECT count(*) FROM platform_recovery_proof p JOIN sales_delivery_recovery_resolution r ON r.branch_id=p.branch_id AND r.resolution_id=p.source_id JOIN sales_delivery_recovery_approval a ON a.branch_id=r.branch_id AND a.approval_id=r.approval_id JOIN sales_delivery_recovery_review e ON e.branch_id=r.branch_id AND e.review_id=r.review_id WHERE p.action='delivery-custody-resolve' AND p.actor_id=r.executor_id AND p.created_xid=r.created_xid AND p.created_xid=a.consumed_xid AND a.consumed_at IS NOT NULL AND a.executor_id=r.executor_id AND e.observer_id<>a.approver_id AND e.observer_id<>r.executor_id AND a.approver_id<>r.executor_id AND EXISTS(SELECT 1 FROM outbox o WHERE o."BranchId"=p.branch_id AND o."Type"='sales.delivery-failed' AND o.recovery_xid=p.created_xid AND o."Payload"::jsonb=jsonb_build_object('saleId',r.sale_id,'state','Failed','resolutionId',r.resolution_id))"""))
src,dst="cafe_qualification","cafe_recovery_ci"
if phase=="restored":
    assert case=="fresh-canonical"
    tables=query(src,"SELECT tablename FROM pg_tables WHERE schemaname='public' ORDER BY tablename").splitlines()
    assert tables==query(dst,"SELECT tablename FROM pg_tables WHERE schemaname='public' ORDER BY tablename").splitlines()
    for t in tables:
        if t in {"sessions","platform_device","platform_recovery_hold"}:continue
        ident='"'+t.replace('"','""')+'"'
        sql=f"SELECT row_to_json(t)::text FROM public.{ident} t ORDER BY row_to_json(t)::text COLLATE \"C\""
        a,b=query(src,sql),query(dst,sql)
        assert a==b,t
        print(t,hashlib.sha256(a.encode()).hexdigest())
    assert query(src,'SELECT count(*) FROM sessions WHERE NOT "Revoked"')!="0"
    assert query(src,"SELECT count(*) FROM platform_device WHERE revoked_at IS NULL AND paired_at IS NOT NULL")!="0"
    assert query(dst,'SELECT count(*) FROM sessions WHERE NOT "Revoked"')=="0"
    assert query(dst,"SELECT count(*) FROM platform_device WHERE revoked_at IS NULL")=="0"
    assert query(dst,"SELECT count(*) FROM platform_recovery_hold")=="1"
    for t in ("sessions","platform_device"):
        assert query(src,f"SELECT count(*) FROM {t}")==query(dst,f"SELECT count(*) FROM {t}")
    assert query(dst,"SELECT count(*) FROM platform_recovery_proof")=="3"
    assert linked(dst)==3 and resolution_link(dst)==1
    print("F populated upgraded restore PASS: three exact canonical proof/receipt/audit links, one resolution/outbox/consumption link, exact row hashes, credentials revoked, hold active")
    sys.exit(0)
assert phase=="execute"
http=runpy.run_path("deploy/qualification-http.py")
db,Client=http["db"],http["Client"]
def login(name):
    c=Client()
    actor=c.login(name,os.environ["CAFE_BOOTSTRAP_PASSWORD"] if name=="ci-owner" else http["PASSWORD"])["actorId"]
    return c,str(UUID(actor))
owner,observer=login("ci-owner")
manager,approver=login("ci-manager")
executor,executor_id=login("ci-booking")
cashier,_=login("ci-cashier")
records={r["action"]:r for r in old["records"]}
review=records["delivery-custody-review"]["payload"]["command"]
approval=records["delivery-custody-approve"]["payload"]["command"]
cmd=approval["command"]
sale=str(UUID(cmd["saleId"]));sv=cmd["saleVersion"]
assert executor_id==approval["executorId"] and len({observer,approver,executor_id,cmd["originalAssigneeId"]})==4
q=f"/api/v1/qualification/branches/{branch}/sales/"
def envelope(command,source=None):
    return dict(request=dict(sourceId=source or uid(),key=uid()),command=command)
tables=db("SELECT table_name FROM information_schema.columns WHERE table_schema='public' AND column_name='branch_id' AND (table_name LIKE 'sales_%' OR table_name LIKE 'erp_%' OR table_name IN ('platform_recovery_proof','branch_sequences')) ORDER BY table_name").splitlines()
def rows(t):
    ident='"'+t.replace('"','""')+'"'
    where=f"branch_id='{branch}'" if t in tables else f"\"BranchId\"='{branch}'"
    if t=="audit_entries":where+=' AND "Feature"<>\'iam\''
    return [json.loads(x) for x in db(f"SELECT row_to_json(t)::text FROM {ident} t WHERE {where} ORDER BY row_to_json(t)::text").splitlines()]
def snap():return {t:rows(t) for t in tables+["mutation_receipts","audit_entries","outbox"]}
def pick(t):
    return next(x for x in rows(t) if x["sale_id"]==sale)
def check(c,action,command,expect,source=None,payload=None):
    before=snap()
    result=c.call(q+action,"POST",payload or envelope(command,source),expect)
    if expect!=200:assert snap()==before,(action,expect)
    return result
def once(c,action,command,source=None):
    payload=envelope(command,source)
    result=check(c,action,command,200,payload=payload)
    assert not result["replayed"],action
    after=snap()
    replay=check(c,action,command,200,payload=payload)
    assert replay["replayed"] and replay["result"]==result["result"] and snap()==after,action
    return result["result"]
def history_subset(before,after):
    for t in ("sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","mutation_receipts","audit_entries","outbox"):
        assert all(x in after[t] for x in before[t]),t
def only_target_changed(before,after,t,allowed,expected):
    a,b=before[t],after[t]
    assert len(a)==len(b)
    oldrow=next(x for x in a if x["sale_id"]==sale)
    newrow=next(x for x in b if x["sale_id"]==sale)
    assert [x for x in a if x["sale_id"]!=sale]==[x for x in b if x["sale_id"]!=sale],t
    assert {k:v for k,v in oldrow.items() if k not in allowed}=={k:v for k,v in newrow.items() if k not in allowed},t
    assert all(newrow[k]==v for k,v in expected.items()),t
assert pick("sales_order")["state"]=="Ready" and pick("sales_order")["version"]==sv
assert db(f"SELECT count(*) FROM sales_shift s JOIN sales_order o ON o.branch_id=s.branch_id AND o.shift_id=s.shift_id WHERE o.branch_id='{branch}' AND o.sale_id='{sale}' AND s.state='Open'")=="1"
assert db("SELECT count(*) FROM platform_recovery_proof")=="0"
before=snap()
if case=="legacy-continuation":
    assert pick("sales_delivery")["state"]=="Failed" and pick("sales_delivery")["version"]==4
    c=dict(saleId=sale,version=4,saleVersion=sv,assigneeId=approver,reason="Synthetic D21 verified retry",returnEvidenceReference=review["evidenceReference"])
    check(cashier,"delivery-recover",c,403)
    check(manager,"delivery-recover",dict(c,returnEvidenceReference="MISMATCH"),409)
    check(manager,"delivery-recover",dict(c,version=3),409)
    check(manager,"delivery-recover",dict(c,assigneeId=cmd["originalAssigneeId"]),403)
    a=once(manager,"delivery-recover",c)
    assert a["state"]=="Assigned" and a["version"]==5 and a["assigneeId"]==approver
    for action,v,status in (("delivery-dispatch",5,"Dispatched"),("delivery-deliver",6,"Delivered")):
        result=once(manager,action,dict(saleId=sale,version=v,saleVersion=sv,reason="Synthetic D21 continuation"))
        assert result["state"]==status and result["version"]==v+1
    check(manager,"delivery-recover",c,409)
    after=snap()
    only_target_changed(before,after,"sales_order",{"state","version"},dict(state="Fulfilled",version=sv+1))
    only_target_changed(before,after,"sales_delivery",{"state","version","assignee_id","reason"},dict(state="Delivered",version=7,assignee_id=approver))
    mutable={"sales_order","sales_delivery","mutation_receipts","audit_entries","outbox","branch_sequences"}
    assert len(after["mutation_receipts"])-len(before["mutation_receipts"])==3
    events=[x for x in after["outbox"] if x not in before["outbox"]]
    assert sorted(x["Type"] for x in events)==["sales.delivery-delivered","sales.delivery-dispatched","sales.delivery-reassigned"]
    assert all(json.loads(x["Payload"])["saleId"]==sale for x in events)
    assert db("SELECT count(*) FROM platform_recovery_proof")=="0"
else:
    assert pick("sales_delivery")["state"]=="Dispatched" and pick("sales_delivery")["version"]==3
    fresh=dict(review,reviewId=uid(),reason="Synthetic D21 independently observed original goods after upgrade")
    check(cashier,"delivery-custody-review",fresh,403,fresh["reviewId"])
    observed=once(owner,"delivery-custody-review",fresh,fresh["reviewId"])
    new=dict(cmd,resolutionId=uid(),reviewId=fresh["reviewId"],evidenceDigest=observed["evidenceDigest"],recoveryApprovalId=uid())
    grant=dict(approvalId=new["recoveryApprovalId"],executorId=executor_id,command=new)
    check(owner,"delivery-custody-approve",grant,403,grant["approvalId"])
    approved=once(manager,"delivery-custody-approve",grant,grant["approvalId"])
    check(cashier,"delivery-custody-resolve",new,403,new["resolutionId"])
    check(executor,"delivery-custody-resolve",dict(new,evidenceDigest="0"*64),409,new["resolutionId"])
    result=once(executor,"delivery-custody-resolve",new,new["resolutionId"])
    assert result["state"]=="Failed" and result["deliveryVersion"]==4 and result["saleVersion"]==sv
    after=snap()
    only_target_changed(before,after,"sales_delivery",{"state","version","reason"},dict(state="Failed",version=4))
    mutable={"sales_delivery","sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","platform_recovery_proof","mutation_receipts","audit_entries","outbox","branch_sequences"}
    for t in ("sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution"):
        assert len(after[t])-len(before[t])==1,t
    assert len(after["mutation_receipts"])-len(before["mutation_receipts"])==3
    assert len(after["outbox"])-len(before["outbox"])==1
    proofs=after["platform_recovery_proof"]
    expected={fresh["reviewId"]:observed,grant["approvalId"]:approved,new["resolutionId"]:result}
    assert len(proofs)==3 and {p["source_id"]:json.loads(p["result_json"]) for p in proofs}==expected
    assert linked(src)==3 and resolution_link(src)==1
    assert db(f"SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id='{branch}' AND approval_id='{approval['approvalId']}' AND consumed_at IS NULL")=="1"
for t in before:
    if t not in mutable:assert before[t]==after[t],t
history_subset(before,after)
for t in before:
    print(t,hashlib.sha256(json.dumps(before[t],sort_keys=True).encode()).hexdigest(),hashlib.sha256(json.dumps(after[t],sort_keys=True).encode()).hexdigest())
print(case,"PASS: genuine upgraded named HTTP, exact replay, refusals, legacy history unchanged, no duplicate financial/stock effects")
