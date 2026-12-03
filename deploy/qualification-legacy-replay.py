"""CI-only real R09 HTTP receipts, followed by R10 successor on the same database."""
import base64, hashlib, json, os, runpy, sys, urllib.error, urllib.request
from pathlib import Path
from uuid import uuid4
http=runpy.run_path(str(Path(__file__).with_name("qualification-http.py")))
Client,db,provision=http["Client"],http["db"],http["provision"]
def uid():return str(uuid4())
def env(c):return {"sourceId":uid(),"key":uid(),"command":c}
def login(name,password):
    c=Client();c.login(name,password);return c
owner=login("ci-owner",os.environ["CAFE_BOOTSTRAP_PASSWORD"])
branch=owner.call("/api/v1/platform/branches")[0]["branchId"]
q=f"/api/v1/qualification/branches/{branch}/documents"
iam=f"/api/v1/platform/branches/{branch}/iam"
grants=[("documents",x) for x in ("read","issue","reprint","void")]+[("erp","procurement_read")]
def stamp():
    queries=[
        f"""SELECT (to_jsonb(t)-'recovery_xid')::text FROM mutation_receipts t WHERE "BranchId"='{branch}' AND "Operation" LIKE 'documents.%' ORDER BY "Operation","Key" """,
        f"""SELECT (to_jsonb(t)-'recovery_xid')::text FROM audit_entries t WHERE "BranchId"='{branch}' AND "Feature"='documents' ORDER BY "Id" """,
        f"""SELECT (to_jsonb(t)-'recovery_xid')::text FROM outbox t WHERE "BranchId"='{branch}' AND "Type" LIKE 'documents.%' ORDER BY "Id" """]
    for table in ("platform_document","platform_document_print","platform_document_void"):
        queries.append(f"SELECT row_to_json(t)::text FROM {table} t WHERE branch_id='{branch}' ORDER BY row_to_json(t)::text")
    return [hashlib.sha256(db(sql).encode()).hexdigest() for sql in queries]
def post(c,path,payload,expect=200):return c.call(q+"/"+path,"POST",payload,expect)
def denied(c,path,payload,expect=403,root=q):
    before=stamp()
    req=urllib.request.Request(http["BASE"]+root+"/"+path,data=json.dumps(payload).encode(),headers={"Accept":"application/json","Content-Type":"application/json","X-CSRF-TOKEN":c.token},method="POST")
    try:
        with c.opener.open(req,timeout=30) as res:status=res.status;body=res.read()
    except urllib.error.HTTPError as e:status=e.code;body=e.read()
    assert status==expect,(path,status,expect)
    assert b"base64" not in body and b"snapshot" not in body and b"source_id" not in body and b"journal_id" not in body
    assert stamp()==before,"Denied replay changed receipt/audit/outbox/registry"
def source(table,col,extra=""):
    return db(f"SELECT {col} FROM {table} WHERE branch_id='{branch}' {extra} ORDER BY {col} LIMIT 1")
def make(c,kind,sourceid,series):
    issue=env(dict(documentId=uid(),kind=kind,sourceId=sourceid,series=series))
    assert not post(c,"issue",issue)["replayed"]
    payload=env(dict(printId=uid(),documentId=issue["command"]["documentId"],reason="Synthetic exact replay"))
    result=post(c,"reprint",payload)["result"]
    data=base64.b64decode(result["base64"]);assert hashlib.sha256(data).hexdigest().upper()==result["sha256"]
    return dict(issue=issue,print=payload,hash=result["sha256"]),data
phase,statefile=sys.argv[1:]
state=Path(statefile)
if phase=="seed":
    assert db('SELECT count(*) FROM "__EFMigrationsHistory"')=="22"
    clerk,actor=provision(owner,branch,"ci-upgrade-clerk",grants)
    other,_=provision(owner,branch,"ci-upgrade-other",grants)
    legacy=[]
    for kind,src in [("AP",source("erp_open_document","document_id","AND kind='AP'")),("PR",source("erp_purchase_request","request_id"))]:
        x,data=make(clerk,kind,src,"LEGACY-"+kind)
        assert b"branch_id" in data and b"procurement-v1" not in data
        assert post(clerk,"reprint",x["print"])["replayed"]
        legacy.append(x)
    state.write_text(json.dumps(dict(branch=branch,actor=actor,legacy=legacy,hashes=stamp())))
    print("Exact R09: real AP and PR full-row HTML issued and replayed; 22 migrations; historic receipt/audit/outbox hashes captured")
elif phase=="verify":
    old=json.loads(state.read_text());assert old["branch"]==branch and old["hashes"]==stamp()
    assert db('SELECT count(*) FROM "__EFMigrationsHistory"')=="25"
    for table in ("mutation_receipts","audit_entries","outbox"):
        assert db(f"SELECT count(*) FROM {table} WHERE recovery_xid IS NOT NULL")=="0",table
    clerk=login("ci-upgrade-clerk",http["PASSWORD"]);other=login("ci-upgrade-other",http["PASSWORD"])
    for x in old["legacy"]:
        denied(clerk,"reprint",x["print"])
        denied(clerk,"issue",x["issue"])
        denied(clerk,"reprint",env(dict(x["print"]["command"],printId=uid())),409)
        denied(other,"reprint",x["print"],409)
    assert stamp()==old["hashes"]
    print("Populated R09 -> successor: unsupported AP and unminimized PR receipt replays refused, no leaked bytes or mutation; old receipts/audit unchanged")
    valid,data=make(clerk,"PO",source("erp_purchase_order","order_id"),"MIN-PO")
    assert b"procurement-v1" in data and b"branch_id" not in data and b"actor" not in data
    before=stamp()
    result=post(clerk,"reprint",valid["print"]);assert result["replayed"] and result["result"]["sha256"]==valid["hash"] and base64.b64decode(result["result"]["base64"])==data
    assert post(clerk,"issue",valid["issue"])["replayed"]
    assert stamp()==before
    denied(other,"reprint",valid["print"],409)
    denied(clerk,"reprint",dict(valid["print"],key=uid()),409)
    denied(clerk,"reprint",dict(valid["print"],command=dict(valid["print"]["command"],reason="Changed digest")),409)
    otherbranch=uid();db(f"""INSERT INTO branches("Id") VALUES('{otherbranch}')""")
    denied(clerk,"reprint",valid["print"],root=f"/api/v1/qualification/branches/{otherbranch}/documents")
    role=db(f"""SELECT "RoleId" FROM role_assignments WHERE "BranchId"='{branch}' AND "ActorId"='{old['actor']}'""")
    def set_grants(g):owner.call(iam+"/roles/"+role,"PUT",{"name":"ci-upgrade-clerk","permissions":[{"feature":f,"action":a} for f,a in g]},204)
    set_grants([x for x in grants if x!=("erp","procurement_read")]);denied(clerk,"reprint",valid["print"])
    set_grants([x for x in grants if x!=("documents","reprint")]);denied(clerk,"reprint",valid["print"])
    set_grants(grants)
    assert post(clerk,"reprint",valid["print"])["replayed"]
    assert stamp()==before
    void=env(dict(documentId=valid["issue"]["command"]["documentId"],reason="Synthetic void"))
    post(clerk,"void",void);assert post(clerk,"void",void)["replayed"]
    denied(clerk,"reprint",valid["print"])
    # Prove actual immutability; no UPDATE/DELETE even by synthetic DB owner.
    import subprocess
    for table,where in [("mutation_receipts",f""""BranchId"='{branch}' AND "Operation" LIKE 'documents.%'"""),("audit_entries",f""""BranchId"='{branch}' AND "Feature"='documents'""")]:
        frozen=stamp()
        try:db(f"DELETE FROM {table} WHERE {where}")
        except subprocess.CalledProcessError:pass
        else:raise AssertionError("History deletion unexpectedly succeeded")
        assert stamp()==frozen
    print("Current source/document grant revocation, actor/branch/key/digest denials, exact minimized issue/print/void replay, void fence and immutable audit/receipt PASS")
else:raise AssertionError(phase)
