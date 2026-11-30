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
    owner.call(iam+"/features/people","PUT",{"enabled":False},204);get(supervisor,"people/employees",403)
    owner.call(iam+"/features/people","PUT",{"enabled":True},204)
    print("Named employee create/update/deactivate, roster conflict/cancel, duplicate attendance, independent correction, restricted incidents and source-linked internal document issue/reprint/void PASS")
