"""Named HTTPS delivery and exclusive booking qualification, using real mapped
routes, paired cashier custody and an isolated synthetic database.
No actual customer data, external payment, deposit or mobile allocation.
"""
from datetime import datetime, timedelta, timezone
from uuid import UUID, uuid4

def uid():
    return str(uuid4())

def fulfillment_oracle(owner, cashier, manager, kitchen, driver, booking_staff, db, branch, driver_id, drawer, terminal, variant, revision):
    branch,driver_id,drawer,terminal,variant,revision=map(lambda v:str(UUID(str(v))),(branch,driver_id,drawer,terminal,variant,revision))
    q="/api/v1/qualification/branches/"+branch+"/sales"
    def env(cmd): return {"request":{"sourceId":uid(),"key":uid()},"command":cmd}
    def post(client,action,cmd,expect=200,envelope=None):
        return client.call(q+"/"+action,"POST",envelope or env(cmd),expect=expect)
    def custody():
        row=cashier.call(q+"/current-shift")
        return {k:row[k] for k in ("shiftId","terminalId","epoch","version")}
    def order(sale):
        return next(x for x in cashier.call(q+"/orders") if x["saleId"]==sale)
    def delivery(sale):
        return next(x for x in manager.call(q+"/deliveries") if x["saleId"]==sale)
    rate=uid()
    cmd={"revisionId":rate,"description":"Synthetic local delivery","feeCentavos":1500}
    post(cashier,"delivery-rate-publish",cmd,expect=403)
    post(owner,"delivery-rate-publish",cmd)
    assert next(x for x in cashier.call(q+"/delivery-rates") if x["revisionId"]==rate)["feeCentavos"]==1500
    shift,sale=uid(),uid()
    post(cashier,"open",{"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000})
    cmd={"custody":custody(),"saleId":sale,"lines":[{"variantId":variant,"revision":revision,"quantity":1}],"rateRevisionId":rate,"recipient":"Synthetic recipient","contact":"555-0100","address":"Synthetic test location"}
    post(cashier,"confirm-delivery",dict(cmd,rateRevisionId=uid()),expect=409)
    result=post(cashier,"confirm-delivery",cmd)["result"]
    total=result["totalCentavos"]
    assert total==int(db(f"SELECT unit_centavos FROM sales_catalog WHERE branch_id='{branch}' AND variant_id='{variant}'"))+1500
    post(owner,"delivery-rate-disable",{"revisionId":rate})
    assert db(f"SELECT (bill_snapshot->'delivery'->>'feeCentavos')::bigint FROM sales_order WHERE branch_id='{branch}' AND sale_id='{sale}'")=="1500"
    post(manager,"delivery-assign",{"saleId":sale,"version":1,"assigneeId":driver_id},expect=409)
    exchange=uid()
    post(cashier,"cash-intent",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange,"receivedCentavos":total})
    post(cashier,"cash-complete",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange})
    row=next(x for x in kitchen.call(q+"/kitchen-queue") if x["saleId"]==sale)
    assert not any(k in row for k in ("recipient","contact","address","feeCentavos","totalCentavos"))
    post(kitchen,"kitchen-ack",{"saleId":sale,"version":row["version"],"outboxId":row["outboxId"]})
    post(kitchen,"prepare",{"saleId":sale,"version":order(sale)["version"]})
    post(kitchen,"ready",{"saleId":sale,"version":order(sale)["version"]})
    post(cashier,"fulfill",{"saleId":sale,"version":order(sale)["version"]},expect=409)
    post(manager,"delivery-assign",{"saleId":sale,"version":delivery(sale)["version"],"assigneeId":driver_id})
    assert any(x["saleId"]==sale for x in driver.call(q+"/deliveries"))
    step={"saleId":sale,"version":delivery(sale)["version"],"saleVersion":order(sale)["version"],"reason":"Synthetic handoff"}
    post(driver,"delivery-deliver",step,expect=409)
    post(driver,"delivery-dispatch",step)
    step=dict(step,version=delivery(sale)["version"])
    request=env(step)
    assert post(driver,"delivery-deliver",step,envelope=request)["result"]["state"]=="Delivered"
    assert post(driver,"delivery-deliver",step,envelope=request)["replayed"]
    assert db(f"SELECT state FROM sales_order WHERE branch_id='{branch}' AND sale_id='{sale}'")=="Fulfilled"
    post(cashier,"count",{"custody":custody(),"actualCentavos":10000+total})
    assert manager.call(q+"/close-review/"+shift)["expectedCentavos"]==10000+total
    post(cashier,"close",{"custody":custody(),"approvalId":None,"reason":""})
    before=db(f"SELECT count(*) FROM sales_order WHERE branch_id='{branch}'")
    resources={}
    for kind in ("Booking","Event","CoffeeCart"):
        resource=uid();resources[kind]=resource
        post(owner,"booking-resource-save",{"resourceId":resource,"expectedVersion":None,"name":"Synthetic "+kind,"kind":kind,"capacity":30,"enabled":True})
    available=booking_staff.call(q+"/booking-resources")
    assert all(any(x["resourceId"]==resource and x["enabled"] for x in available) for resource in resources.values())
    start=datetime.now(timezone.utc)+timedelta(days=3)
    for kind,resource in resources.items():
        booking=uid()
        cmd={"bookingId":booking,"resourceId":resource,"resourceVersion":0,"kind":kind,"customerName":"Synthetic customer","contact":"555-0100","startsAt":start.isoformat(),"endsAt":(start+timedelta(hours=2)).isoformat(),"headcount":20,"location":"Synthetic venue","notes":""}
        request=env(cmd)
        assert post(booking_staff,"booking-reserve",cmd,envelope=request)["result"]["state"]=="Reserved"
        assert post(booking_staff,"booking-reserve",cmd,envelope=request)["replayed"]
        post(booking_staff,"booking-reserve",dict(cmd,bookingId=uid()),expect=409)
        post(booking_staff,"booking-reserve",dict(cmd,bookingId=uid(),headcount=31),expect=409)
        post(owner,"booking-resource-save",{"resourceId":resource,"expectedVersion":0,"name":"Synthetic "+kind,"kind":kind,"capacity":10,"enabled":True},expect=409)
        revise=dict(cmd,version=1,startsAt=(start+timedelta(days=1)).isoformat(),endsAt=(start+timedelta(days=1,hours=2)).isoformat())
        assert post(booking_staff,"booking-revise",revise)["result"]["version"]==2
        post(booking_staff,"booking-cancel",{"bookingId":booking,"version":2,"reason":"Synthetic cancellation"})
        assert next(x for x in booking_staff.call(q+"/bookings") if x["bookingId"]==booking)["state"]=="Cancelled"
        post(owner,"booking-resource-save",{"resourceId":resource,"expectedVersion":0,"name":"Synthetic "+kind,"kind":kind,"capacity":30,"enabled":False})
        post(booking_staff,"booking-reserve",dict(cmd,bookingId=uid(),resourceVersion=1),expect=409)
    assert db(f"SELECT count(*) FROM sales_order WHERE branch_id='{branch}'")==before
    print("Named HTTP frozen delivery fee, assigned dispatch, replay, exact drawer close, Booking/Event/CoffeeCart conflicts and cancellation PASS")
