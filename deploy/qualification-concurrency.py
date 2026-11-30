"""Concurrent named HTTPS booking requests: exactly one winner and no loser effects."""
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from uuid import uuid4
from datetime import datetime,timedelta,timezone
import json,urllib.request,urllib.error,subprocess,os
def uid():return str(uuid4())
def verify(owner,manager,staff,cashier,db,branch):
    q=f"/api/v1/qualification/branches/{branch}/sales"
    def env(c):return {"request":{"sourceId":uid(),"key":uid()},"command":c}
    resource=uid()
    owner.call(q+"/booking-resource-save","POST",env({"resourceId":resource,"expectedVersion":None,"name":"Concurrent test","kind":"Booking","capacity":10,"enabled":True}))
    start=datetime.now(timezone.utc)+timedelta(days=7)
    c={"resourceId":resource,"resourceVersion":0,"kind":"Booking","customerName":"Synthetic concurrency","contact":"Synthetic contact","startsAt":start.isoformat(),"endsAt":(start+timedelta(hours=1)).isoformat(),"headcount":5,"location":"Synthetic venue","notes":""}
    requests=[env(dict(c,bookingId=uid())),env(dict(c,bookingId=uid()))]
    fence=Barrier(2)
    def submit(pair):
        client,payload=pair
        req=urllib.request.Request("https://localhost:5443"+q+"/booking-reserve",data=json.dumps(payload).encode(),headers={"Content-Type":"application/json","X-CSRF-TOKEN":client.token},method="POST")
        fence.wait(timeout=10)
        try:
            with client.opener.open(req,timeout=30) as res:return res.status
        except urllib.error.HTTPError as e:return e.code
    with ThreadPoolExecutor(max_workers=2) as pool: codes=list(pool.map(submit,zip([manager,staff],requests)))
    assert sorted(codes)==[200,409],codes
    winner=requests[codes.index(200)];loser=requests[codes.index(409)]
    win=winner["command"]["bookingId"];lose=loser["command"]["bookingId"]
    assert db(f"SELECT count(*) FROM sales_booking WHERE branch_id='{branch}' AND resource_id='{resource}'")=="1"
    assert db(f"SELECT count(*) FROM sales_booking WHERE branch_id='{branch}' AND booking_id='{win}'")=="1"
    assert db(f"SELECT count(*) FROM sales_booking WHERE branch_id='{branch}' AND booking_id='{lose}'")=="0"
    assert db(f"""SELECT count(*) FROM mutation_receipts WHERE "BranchId"='{branch}' AND "SourceId"='{loser['request']['sourceId']}'""")=="0"
    assert db(f"""SELECT count(*) FROM mutation_receipts WHERE "BranchId"='{branch}' AND "SourceId"='{winner['request']['sourceId']}'""")=="1"
    # Cashier sees only own sale status, never contact or address.
    assert cashier.call(q+"/delivery-status")==[]
    staff.call(q+"/delivery-status",expect=403)
    # Separately prove the actual PostgreSQL exclusion constraint, even if branch
    # serialization already controlled the HTTP conflict before it reached that constraint.
    sql=f"""INSERT INTO sales_booking(branch_id,booking_id,resource_id,kind,customer_name,contact,starts_at,ends_at,headcount,location,notes,state,version)
    SELECT branch_id,'{uid()}',resource_id,kind,customer_name,contact,starts_at,ends_at,headcount,location,notes,state,version
    FROM sales_booking WHERE branch_id='{branch}' AND booking_id='{win}'"""
    rejected=subprocess.run(["psql","-XqAt","-h","127.0.0.1","-U","cafe","-d","cafe_qualification","-v","ON_ERROR_STOP=1","-v","VERBOSITY=verbose","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),capture_output=True,text=True)
    assert rejected.returncode!=0 and "23P01" in rejected.stderr,rejected.stderr
    assert db(f"SELECT count(*) FROM sales_booking WHERE branch_id='{branch}' AND resource_id='{resource}'")=="1"
    print("PostgreSQL overlap exclusion SQLSTATE 23P01 verified separately")
    print("Concurrent named booking: one HTTP 200, one HTTP 409, one persisted booking and receipt; scoped cashier delivery status PASS")
