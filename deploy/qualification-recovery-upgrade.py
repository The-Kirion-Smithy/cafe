"""Synthetic recovery upgrade only: capture real 02400 HTTP envelopes, then verify 02500."""
import hashlib,json,os,runpy,subprocess,sys,urllib.error,urllib.request
from pathlib import Path
from uuid import uuid4
def uid():return str(uuid4())
phase,case,statefile=sys.argv[1:]
assert case in ("completed","pending","legacy-continuation","fresh-canonical")
state=Path(statefile)
if phase=="instrument":
    # Instrument the pinned legacy TEST only, not the legacy runtime or migration.
    path=Path("deploy/qualification-supervised-recovery.py")
    s=path.read_text()
    marker='    def post(c,a,cmd,expect=200,payload=None):return c.call(q+"/"+a,"POST",payload or env(cmd),expect)'
    assert s.count(marker)==1
    s=s.replace(marker,'''    records=[]
    def post(c,a,cmd,expect=200,payload=None):
        envelope=payload or env(cmd)
        result=c.call(q+"/"+a,"POST",envelope,expect)
        if expect==200 and a in ("delivery-custody-review","delivery-custody-approve","delivery-custody-resolve","drawer-recovery-review") and not result["replayed"]:
            username=c.call("/api/v1/auth/session")["username"]
            records.append(dict(actor=username,action=a,payload=envelope,result=result["result"]))
            import json
            with open(os.environ["RF_UPGRADE_STATE"],"w") as f:json.dump(dict(branch=branch,records=records),f)
        return result''')
    marker='    post(manager,"delivery-custody-approve",approval,payload=env(approval,aid))'
    assert s.count(marker)==1
    s=s.replace(marker,marker+'''
    if os.environ["RF_UPGRADE_CASE"] in ("pending","fresh-canonical"):
        assert db(f"SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id='{branch}' AND approval_id='{aid}' AND consumed_at IS NULL AND expires_at>now()")=="1"
        print("Real 02400 pending dispatch review and independent live approval captured")
        return''')
    stop='    post(manager,"delivery-recover",'
    assert s.count(stop)==1
    s=s.replace(stop,'''    if os.environ["RF_UPGRADE_CASE"]=="legacy-continuation":
        assert db(f"SELECT state||'|'||version::text FROM sales_delivery WHERE branch_id='{branch}' AND sale_id='{sale}'")=="Failed|4"
        print("Real 02400 terminal Failed retained before any continuation")
        return
'''+stop)
    path.write_text(s)
    sys.exit(0)
http=runpy.run_path("deploy/qualification-http.py")
db,Client=http["db"],http["Client"]
old=json.loads(state.read_text());branch=old["branch"];records=old["records"]
tables=("sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","sales_drawer_recovery_review","sales_drawer_operation","sales_shift","sales_delivery","sales_order","sales_tender","sales_cash_movement","erp_stock_balance","erp_stock_movement","erp_journal","erp_journal_line","branch_sequences")
def stamp():
    queries={t:f"SELECT row_to_json(t)::text FROM {t} t WHERE branch_id='{branch}' ORDER BY row_to_json(t)::text" for t in tables}
    for t in ("mutation_receipts","audit_entries","outbox"):
        # Include all financial/business history, excluding login/session audit.
        extra={'mutation_receipts':'','audit_entries':""" AND "Feature"<>'iam'""",'outbox':''}[t]
        queries[t]=f"""SELECT row_to_json(t)::text FROM {t} t WHERE "BranchId"='{branch}' {extra} ORDER BY row_to_json(t)::text"""
    return {t:hashlib.sha256(db(q).encode()).hexdigest() for t,q in queries.items()}
def counts():
    return {t:int(db(f"SELECT count(*) FROM {t} WHERE branch_id='{branch}'")) for t in tables[:4]}
def registry():
    return db('SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId"').splitlines()
def reject(sql,msg):
    try:db(sql)
    except subprocess.CalledProcessError as e:
        # psql stderr is emitted to raw CI log; verify exact diagnostic in a separate captured probe.
        pass
    else:raise AssertionError("Unexpected history mutation: "+sql)
def sql_refused(sql,msg):
    before=stamp()
    r=subprocess.run(["psql","-XqAt","-h","127.0.0.1","-U","cafe","-d","cafe_qualification","-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),capture_output=True,text=True)
    assert r.returncode!=0 and msg in r.stderr,r.stderr
    print("SQL refused:",msg)
    assert stamp()==before
if phase=="snapshot":
    assert len(registry())==24 and registry()[-1].startswith("20261130002400")
    assert db("SELECT to_regclass('platform_recovery_proof') IS NULL")=="t"
    assert len(records)=={"completed":4,"pending":2,"legacy-continuation":3,"fresh-canonical":2}[case]
    expected={"completed":[1,1,1,1],"pending":[1,1,0,0],"legacy-continuation":[1,1,1,0],"fresh-canonical":[1,1,0,0]}[case]
    assert list(counts().values())==expected,counts()
    assert int(db(f"""SELECT count(*) FROM mutation_receipts WHERE "BranchId"='{branch}' AND recovery_xid IS NOT NULL"""))==len(records)
    old.update(hashes=stamp(),counts=counts(),registry=registry())
    state.write_text(json.dumps(old))
    print("02400 populated baseline:",json.dumps(old["counts"],sort_keys=True))
    print("02400 historic hashes:",json.dumps(old["hashes"],sort_keys=True))
elif phase=="verify":
    assert registry()[:-1]==old["registry"] and registry()[-1]=="20261130002500_RecoveryCanonicalProof"
    assert stamp()==old["hashes"] and counts()==old["counts"]
    assert db("SELECT count(*) FROM platform_recovery_proof")=="0"
    print("02500 migration preserved exact 24-entry registry prefix and all historical row hashes; zero fabricated proofs")
    clients={}
    q=f"/api/v1/qualification/branches/{branch}/sales/"
    for r in records:
        name=r["actor"]
        if name not in clients:
            c=Client();c.login(name,os.environ["CAFE_BOOTSTRAP_PASSWORD"] if name=="ci-owner" else http["PASSWORD"]);clients[name]=c
        c=clients[name]
        req=urllib.request.Request(http["BASE"]+q+r["action"],data=json.dumps(r["payload"]).encode(),headers={"Accept":"application/json","Content-Type":"application/json","X-CSRF-TOKEN":c.token},method="POST")
        try:
            with c.opener.open(req,timeout=30) as res:status=res.status;body=res.read()
        except urllib.error.HTTPError as e:status=e.code;body=e.read()
        assert status==403,(r["action"],status)
        assert not body or (b"evidenceDigest" not in body and b"replayed" not in body and b"resolutionId" not in body)
        assert stamp()==old["hashes"]
        print("Exact historical HTTP receipt refused:",r["action"],status)
    for t,col,msg in (("sales_delivery_recovery_review","review_id","Recovery evidence immutable"),("sales_delivery_recovery_approval","approval_id","Recovery approval immutable"),("sales_delivery_recovery_resolution","resolution_id","Recovery resolution immutable"),("sales_drawer_recovery_review","review_id","Recovery evidence immutable")):
        if old["counts"][t]:
            sql_refused(f"DELETE FROM {t} WHERE branch_id='{branch}'",msg)
    if case in ("pending","fresh-canonical"):
        approval=next(r["payload"]["command"] for r in records if r["action"]=="delivery-custody-approve")
        cmd=approval["command"]
        aid=approval["approvalId"]
        assert db(f"SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id='{branch}' AND approval_id='{aid}' AND consumed_at IS NULL AND expires_at>now()")=="1"
        assert db(f"""SELECT count(*) FROM sessions s JOIN sales_delivery_recovery_approval a ON a.approver_session_id=s."Id" WHERE a.branch_id='{branch}' AND a.approval_id='{aid}' AND NOT s."Revoked" AND s."ExpiresAt">now()""")=="1"
        executor=Client();assert executor.login("ci-booking",http["PASSWORD"])["actorId"]==approval["executorId"]
        def env(c,i):return dict(request=dict(sourceId=i,key=uid()),command=c)
        executor.call(q+"delivery-custody-resolve","POST",env(cmd,cmd["resolutionId"]),409)
        assert stamp()==old["hashes"]
        fresh=dict(cmd,resolutionId=uid(),recoveryApprovalId=uid())
        clients["ci-manager"].call(q+"delivery-custody-approve","POST",env(dict(approvalId=fresh["recoveryApprovalId"],executorId=approval["executorId"],command=fresh),fresh["recoveryApprovalId"]),409)
        assert stamp()==old["hashes"]
        assert db(f"SELECT state FROM sales_delivery WHERE branch_id='{branch}' AND sale_id='{cmd['saleId']}'")=="Dispatched"
        assert db(f"SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id='{branch}' AND approval_id='{aid}' AND consumed_at IS NULL")=="1"
        print("Still-current legacy review/approval cannot authorize fresh approval or resolution; no consumption or delivery change")
    elif case=="completed":
        drawer=next(r["payload"]["command"] for r in records if r["action"]=="drawer-recovery-review")
        op=drawer["operationId"]
        assert db(f"SELECT state FROM sales_drawer_operation WHERE branch_id='{branch}' AND operation_id='{op}'")=="Pending"
        assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{op}'")=="0"
        assert db(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{op}'")=="0"
        print("Historical completed dispatch and pending drawer preserved; no drawer completion or accounting posting")
    if case=="legacy-continuation":
        cmd=next(r["payload"]["command"] for r in records if r["action"]=="delivery-custody-resolve")
        assert db(f"SELECT state||'|'||version::text FROM sales_delivery WHERE branch_id='{branch}' AND sale_id='{cmd['saleId']}'")=="Failed|4"
    assert stamp()==old["hashes"] and db("SELECT count(*) FROM platform_recovery_proof")=="0"
    print("RF upgrade PASS",case,": populated 02400 -> 02500, exact legacy refusal, immutable evidence, no fabricated proof or finance effects")
else:raise AssertionError(phase)
