"""Actual named qualification of delivery and booking routes. Synthetic data only."""
from datetime import datetime, timedelta, timezone
from uuid import uuid4
def uid():return str(uuid4())
def verify(owner,cashier,manager,kitchen,db,branch,manager_id,drawer,terminal,variant,revision):
    q=f"/api/v1/qualification/branches/{branch}/sales"
    def post(c,a,body,expect=200,envelope=None):
        return c.call(q+"/"+a,"POST",envelope or {"request":{"sourceId":uid(),"key":uid()},"command":body},expect=expect)
    def get(c,a,expect=200):return c.call(q+"/"+a,expect=expect)
    def custody():
        r=get(cashier,"current-shift")
        return {k:r[k] for k in ("shiftId","terminalId","epoch","version")}
    def order(sale):return next(r for r in get(cashier,"orders") if r["saleId"]==sale)
    rate=uid()
    cmd={"revisionId":rate,"description":"Synthetic local delivery","feeCentavos":500}
    post(cashier,"delivery-rate-publish",cmd,403)
    post(owner,"delivery-rate-publish",cmd)
    assert next(x for x in get(cashier,"delivery-rates") if x["revisionId"]==rate)["feeCentavos"]==500
    shift=uid(); sale=uid(); exchange=uid()
    post(cashier,"open",{"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000})
    post(cashier,"confirm-delivery",{"custody":custody(),"saleId":sale,"lines":[{"variantId":variant,"revision":revision,"quantity":1}],"rateRevisionId":rate,"recipient":"Synthetic customer","contact":"Synthetic contact","address":"Synthetic address"})
    post(owner,"delivery-rate-disable",{"revisionId":rate})
    assert db(f"SELECT fee_centavos::text FROM sales_delivery WHERE branch_id='{branch}' AND sale_id='{sale}'")=="500"
    amount=order(sale)["totalCentavos"]
    post(cashier,"cash-intent",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange,"receivedCentavos":amount})
    post(cashier,"cash-complete",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange})
    d=next(x for x in get(manager,"deliveries") if x["saleId"]==sale)
    get(kitchen,"deliveries",403)
    post(manager,"delivery-assign",{"saleId":sale,"version":d["version"],"assigneeId":cashier.call("/api/v1/auth/session")["actorId"]},403)
    post(manager,"delivery-assign",{"saleId":sale,"version":d["version"],"assigneeId":manager_id})
    status=next(x for x in get(cashier,"delivery-status") if x["saleId"]==sale)
    assert status["state"]=="Assigned" and set(status)=={"saleId","saleVersion","version","state","saleState","feeCentavos"}
    get(kitchen,"delivery-status",403)
    ticket=next(x for x in get(kitchen,"kitchen-queue") if x["saleId"]==sale)
    assert "recipient" not in ticket and "contact" not in ticket and "address" not in ticket
    post(kitchen,"kitchen-ack",{"saleId":sale,"version":ticket["version"],"outboxId":ticket["outboxId"]})
    for a in ("prepare","ready"):post(kitchen,a,{"saleId":sale,"version":order(sale)["version"]})
    post(cashier,"fulfill",{"saleId":sale,"version":order(sale)["version"]},409)
    d=next(x for x in get(manager,"deliveries") if x["saleId"]==sale)
    step={"saleId":sale,"version":d["version"],"saleVersion":order(sale)["version"],"reason":"Synthetic delivery custody"}
    post(manager,"delivery-dispatch",step)
    step["version"]+=1
    post(manager,"delivery-deliver",step)
    assert db(f"SELECT state FROM sales_order WHERE branch_id='{branch}' AND sale_id='{sale}'")=="Fulfilled"
    post(cashier,"count",{"custody":custody(),"actualCentavos":10000+amount})
    post(cashier,"close",{"custody":custody(),"approvalId":None,"reason":""})
    assert get(cashier,"delivery-status")==[]
    for kind in ("Booking","Event","CoffeeCart"):
        resource=uid(); booking=uid()
        res={"resourceId":resource,"expectedVersion":None,"name":"Synthetic "+kind,"kind":kind,"capacity":10,"enabled":True}
        post(manager,"booking-resource-save",res,403)
        post(owner,"booking-resource-save",res)
        start=datetime.now(timezone.utc)+timedelta(days=2)
        cmd={"bookingId":booking,"resourceId":resource,"resourceVersion":0,"kind":kind,"customerName":"Synthetic attendee","contact":"Synthetic contact","startsAt":start.isoformat(),"endsAt":(start+timedelta(hours=2)).isoformat(),"headcount":5,"location":"Synthetic venue","notes":""}
        post(cashier,"booking-reserve",cmd,403)
        env={"request":{"sourceId":uid(),"key":uid()},"command":cmd}
        post(manager,"booking-reserve",cmd,envelope=env)
        assert post(manager,"booking-reserve",cmd,envelope=env)["replayed"]
        post(manager,"booking-reserve",dict(cmd,bookingId=uid()),409)
        post(manager,"booking-reserve",dict(cmd,bookingId=uid(),headcount=11),409)
        post(manager,"booking-revise",dict(cmd,version=1,headcount=6))
        post(manager,"booking-cancel",{"bookingId":booking,"version":2,"reason":"Synthetic cancellation"})
        assert next(x for x in get(manager,"bookings") if x["bookingId"]==booking)["state"]=="Cancelled"
        post(manager,"booking-reserve",dict(cmd,bookingId=uid()))
    get(kitchen,"bookings",403)
    print("Named delivery rate/fee/assigned dispatch/delivery, three booking types, overlap/capacity/replay and authorization PASS")
