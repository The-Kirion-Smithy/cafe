"""Concurrent named HTTPS booking requests: exactly one winner and no loser effects."""
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from uuid import uuid4
from datetime import datetime,timedelta,timezone
import json,urllib.request,urllib.error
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
    rows=cashier.call(q+"/delivery-status")
    assert rows and all(set(x)=={"saleId","saleVersion","version","state","saleState","feeCentavos"} for x in rows)
    staff.call(q+"/delivery-status",expect=403)
    print("Concurrent named booking: one HTTP 200, one HTTP 409, one persisted booking and receipt; scoped cashier delivery status PASS")
