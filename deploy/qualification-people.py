"""Named isolated HTTPS people and document qualification."""
from uuid import uuid4
from datetime import datetime,timedelta,timezone
import base64,hashlib,time
def uid():return str(uuid4())
def verify(owner,cashier,manager,db,branch,actor,receipt,provision):
    q=f"/api/v1/qualification/branches/{branch}"
    iam=f"/api/v1/platform/branches/{branch}/iam"
    for feature in ("people","documents"):owner.call(iam+"/features/"+feature,"PUT",{"enabled":True},204)
    worker,worker_id=provision(owner,branch,"ci-employee",[("people","attendance.self")])
    supervisor,supervisor_id=provision(owner,branch,"ci-people-supervisor",[("people",x) for x in ["employee.read","employee.manage","attendance.manage","attendance.approve","incident.read","incident.write"]]+[("documents",x) for x in ["read","issue","reprint","void"]]+[("erp","procurement_read")])
    doc_only,_=provision(owner,branch,"ci-document-only",[("documents",x) for x in ["read","issue","reprint","void"]])
    def env(c):return {"sourceId":uid(),"key":uid(),"command":c}
    def post(client,path,c,expect=200,payload=None):return client.call(q+"/"+path,"POST",payload or env(c),expect)
    def get(client,path,expect=200):return client.call(q+"/"+path,expect=expect)
    emp=uid();punch=uid();roster=uid();correction=uid();incident=uid();doc=uid()
    employee={"employeeId":emp,"actorId":worker_id,"employeeCode":"E-001","displayName":"Synthetic employee","active":True,"expectedVersion":None}
    post(worker,"people/employee-save",employee,403)
    payload=env(employee);assert post(supervisor,"people/employee-save",employee,payload=payload)["result"]["version"]==0
    assert post(supervisor,"people/employee-save",employee,payload=payload)["replayed"]
    updated=dict(employee,displayName="Synthetic renamed employee",expectedVersion=0)
    post(supervisor,"people/employee-save",updated);post(supervisor,"people/employee-save",updated,409)
    assert get(supervisor,"people/employees")[0]["displayName"]=="Synthetic renamed employee"
    get(worker,"people/employees",403)
    start=(datetime.now(timezone.utc)+timedelta(days=2)).replace(hour=14,minute=0,second=0,microsecond=0)
    schedule={"rosterId":roster,"employeeId":emp,"startsAt":start.isoformat(),"endsAt":(start+timedelta(hours=8)).isoformat(),"cancelled":False,"expectedVersion":None}
    post(supervisor,"people/roster-save",schedule)
    post(supervisor,"people/roster-save",dict(schedule,rosterId=uid()),409)
    post(supervisor,"people/roster-save",dict(schedule,cancelled=True,expectedVersion=0))
    assert get(supervisor,"people/rosters")[0]["cancelled"]
    post(worker,"people/clock-in",{"attendanceId":punch})
    post(worker,"people/clock-in",{"attendanceId":uid()},409)
    post(supervisor,"people/employee-save",dict(updated,active=False,expectedVersion=1),409)
    post(worker,"people/clock-out",{"attendanceId":punch})
    row=get(worker,"people/my-attendance")[0];assert row["clockOut"] and row["attendanceId"]==punch
    post(worker,"people/clock-out",{"attendanceId":punch},409)
    get(worker,"people/attendance",403)
    past=datetime.now(timezone.utc)-timedelta(days=1)
    cmd={"correctionId":correction,"attendanceId":punch,"proposedIn":(past-timedelta(hours=8)).isoformat(),"proposedOut":past.isoformat(),"reason":"Synthetic overnight correction"}
    post(worker,"people/correction-request",cmd)
    post(worker,"people/correction-decide",{"correctionId":correction,"approved":True,"reason":"self"},403)
    assert get(supervisor,"people/corrections")[0]["correctionId"]==correction
    post(supervisor,"people/correction-decide",{"correctionId":correction,"approved":True,"reason":"Synthetic independent review"})
    corrected=get(worker,"people/my-attendance")[0];assert corrected["clockIn"]==row["clockIn"] and corrected["effectiveIn"]!=row["clockIn"]
    second=uid()
    post(worker,"people/clock-in",{"attendanceId":second})
    post(worker,"people/clock-out",{"attendanceId":second})
    overlap=dict(cmd,correctionId=uid(),attendanceId=second)
    post(worker,"people/correction-request",overlap)
    post(supervisor,"people/correction-decide",{"correctionId":overlap["correctionId"],"approved":True,"reason":"Overlap must fail"},409)
    assert db(f"SELECT count(*) FROM platform_attendance_decision WHERE branch_id='{branch}' AND correction_id='{overlap['correctionId']}'")=="0"
    adjacent=dict(cmd,correctionId=uid(),attendanceId=second,proposedIn=past.isoformat(),proposedOut=(past+timedelta(hours=1)).isoformat())
    post(worker,"people/correction-request",adjacent)
    post(supervisor,"people/correction-decide",{"correctionId":adjacent["correctionId"],"approved":True,"reason":"Valid adjacent interval"})
    assert db(f"SELECT count(*) FROM platform_attendance_decision WHERE branch_id='{branch}' AND correction_id='{adjacent['correctionId']}' AND approved")=="1"
    # Competing approvals by separate currently authorized actors for different punches.
    import concurrent.futures,threading,urllib.error,urllib.request,json
    candidate=[]
    for _ in range(2):
        a=uid();post(worker,"people/clock-in",{"attendanceId":a});post(worker,"people/clock-out",{"attendanceId":a})
        x=dict(cmd,correctionId=uid(),attendanceId=a,proposedIn=(past-timedelta(days=2)).isoformat(),proposedOut=(past-timedelta(days=2)+timedelta(hours=1)).isoformat())
        post(worker,"people/correction-request",x);candidate.append(x)
    barrier=threading.Barrier(2)
    def compete(client,x):
        decision=env({"correctionId":x["correctionId"],"approved":True,"reason":"Concurrent independent decision"})
        req=urllib.request.Request("https://localhost:5443"+q+"/people/correction-decide",data=json.dumps(decision).encode(),headers={"Content-Type":"application/json","X-CSRF-TOKEN":client.token},method="POST")
        barrier.wait(timeout=10)
        try:
            with client.opener.open(req,timeout=30) as res:return res.status
        except urllib.error.HTTPError as e:return e.code
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        futures=[pool.submit(compete,client,x) for client,x in zip((supervisor,owner),candidate)]
        assert sorted(f.result(timeout=40) for f in futures)==[200,409]
    assert db(f"SELECT count(*) FROM platform_attendance_decision WHERE branch_id='{branch}' AND correction_id IN ('{candidate[0]['correctionId']}','{candidate[1]['correctionId']}') AND approved")=="1"
    # A proposed historic correction crossing a currently open punch must be refused.
    open_punch=uid();post(worker,"people/clock-in",{"attendanceId":open_punch})
    time.sleep(0.15)
    loser=next(x for x in candidate if db(f"SELECT count(*) FROM platform_attendance_decision WHERE branch_id='{branch}' AND correction_id='{x['correctionId']}'")=="0")
    now=datetime.now(timezone.utc)
    crossing=dict(cmd,correctionId=uid(),attendanceId=loser["attendanceId"],proposedIn=(now-timedelta(minutes=1)).isoformat(),proposedOut=now.isoformat())
    post(worker,"people/correction-request",crossing)
    post(supervisor,"people/correction-decide",{"correctionId":crossing["correctionId"],"approved":True,"reason":"Open overlap must refuse"},409)
    assert db(f"SELECT count(*) FROM platform_attendance_decision WHERE branch_id='{branch}' AND correction_id='{crossing['correctionId']}'")=="0"
    post(worker,"people/clock-out",{"attendanceId":open_punch})
    print("Concurrent correction one 200/one 409, valid half-open adjacency, open attendance overlap refused PASS")
    post(supervisor,"people/incident-record",{"incidentId":incident,"employeeId":emp,"category":"Synthetic","description":"Restricted observation"})
    get(worker,"people/incidents",403);assert get(supervisor,"people/incidents")[0]["incidentId"]==incident
    post(supervisor,"people/employee-save",dict(updated,active=False,expectedVersion=1))
    post(worker,"people/clock-in",{"attendanceId":uid()},403)
    # Internal document uses actual prior RR, not caller-entered values.
    issue={"documentId":doc,"kind":"RR","sourceId":receipt,"series":"INT-RR"}
    post(worker,"documents/issue",issue,403)
    post(doc_only,"documents/issue",issue,403)
    other=uid()
    db(f"""INSERT INTO branches("Id") VALUES('{other}')""")
    supervisor.call(f"/api/v1/qualification/branches/{other}/documents/issue","POST",env(issue),403)
    supervisor.call(f"/api/v1/qualification/branches/{other}/documents/registry",expect=403)
    get(doc_only,"documents/registry",403)
    post(supervisor,"documents/issue",dict(issue,kind="AP"),400)
    post(supervisor,"documents/issue",dict(issue,sourceId=uid()),409)
    issued=post(supervisor,"documents/issue",issue)["result"];assert issued["number"]==1
    post(supervisor,"documents/issue",dict(issue,documentId=uid()),409)
    get(worker,"documents/registry",403)
    printcmd={"printId":uid(),"documentId":doc,"reason":"Synthetic reprint"};payload=env(printcmd)
    post(doc_only,"documents/reprint",printcmd,403)
    first=post(supervisor,"documents/reprint",printcmd,payload=payload)["result"];data=base64.b64decode(first["base64"])
    assert hashlib.sha256(data).hexdigest().upper()==first["sha256"] and b"NON-FISCAL" in data and receipt.encode() in data
    assert b"procurement-v1" in data and b"movement_id" not in data and b"actor" not in data and b"source_id" not in data
    replay=post(supervisor,"documents/reprint",printcmd,payload=payload)
    assert replay["replayed"] and replay["result"]==first
    post(doc_only,"documents/reprint",printcmd,403,payload=payload)
    assert len(get(supervisor,"documents/prints"))==1
    post(supervisor,"documents/void",{"documentId":doc,"reason":"Registry copy superseded"})
    post(supervisor,"documents/reprint",dict(printcmd,printId=uid()),409)
    post(supervisor,"documents/reprint",printcmd,403,payload=payload)
    assert get(supervisor,"documents/registry")[0]["state"]=="Voided"
    assert db(f"SELECT count(*) FROM erp_receiving_report WHERE branch_id='{branch}' AND receipt_id='{receipt}'")=="1"
    po=db(f"SELECT order_id FROM erp_receiving_report WHERE branch_id='{branch}' AND receipt_id='{receipt}'")
    po_doc=uid();po_issue=env({"documentId":po_doc,"kind":"PO","sourceId":po,"series":"INT-PO"})
    assert not post(supervisor,"documents/issue",po_issue["command"],payload=po_issue)["replayed"]
    po_print=env({"printId":uid(),"documentId":po_doc,"reason":"Synthetic PO copy"})
    po_result=post(supervisor,"documents/reprint",po_print["command"],payload=po_print)["result"]
    po_bytes=base64.b64decode(po_result["base64"])
    assert hashlib.sha256(po_bytes).hexdigest().upper()==po_result["sha256"] and po.encode() in po_bytes and b"procurement-v1" in po_bytes and b"source_id" not in po_bytes and b"actor" not in po_bytes
    role=db(f"""SELECT "RoleId" FROM role_assignments WHERE "BranchId"='{branch}' AND "ActorId"='{supervisor_id}'""")
    grants=[{"feature":"people","action":x} for x in ["employee.read","employee.manage","attendance.manage","attendance.approve","incident.read","incident.write"]]+[{"feature":"documents","action":x} for x in ["read","issue","reprint","void"]]
    def set_role(g):owner.call(iam+"/roles/"+role,"PUT",{"name":"ci-people-supervisor","permissions":g},204)
    def document_stamp():
        return db(f"""SELECT md5(coalesce(string_agg(row_to_json(t)::text,'' ORDER BY "Operation","Key"),'')) FROM mutation_receipts t WHERE "BranchId"='{branch}' AND "Operation" LIKE 'documents.%'""")
    stamp=document_stamp();set_role(grants)
    post(supervisor,"documents/issue",po_issue["command"],403,payload=po_issue)
    post(supervisor,"documents/reprint",po_print["command"],403,payload=po_print)
    get(supervisor,"documents/registry",403)
    assert stamp==document_stamp()
    set_role(grants+[{"feature":"erp","action":"procurement_read"}])
    assert post(supervisor,"documents/reprint",po_print["command"],payload=po_print)=={"result":po_result,"replayed":True}
    assert stamp==document_stamp()
    print("Actual minimized PO issue/reprint, current source grant revocation and exact authorized replay PASS")
    owner.call(iam+"/features/people","PUT",{"enabled":False},204);get(supervisor,"people/employees",403)
    owner.call(iam+"/features/people","PUT",{"enabled":True},204)
    print("Named employee create/update/deactivate, roster conflict/cancel, duplicate attendance, independent correction, restricted incidents and source-linked internal document issue/reprint/void PASS")
