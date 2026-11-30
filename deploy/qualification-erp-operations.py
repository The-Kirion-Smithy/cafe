"""Named ERP command/report qualification on actual HTTP."""
from uuid import uuid4
import subprocess
def uid():return str(uuid4())
def verify(owner,buyer,manager,cashier,db,branch,buyer_id,key,day,supplier,setup,customer):
    q=f"/api/v1/qualification/branches/{branch}/erp"
    def post(c,a,cmd,expect=200,payload=None):return c.call(q+"/"+a,"POST",payload or {"key":uid(),"command":cmd},expect)
    def get(c,a,expect=200):return c.call(q+"/"+a,expect=expect)
    def stock(k):
        return db(f"SELECT quantity::text||'|'||version::text FROM erp_stock_balance WHERE branch_id='{branch}' AND location_id='{k['locationId']}' AND item_id='{k['itemId']}'").split("|")
    def command(kind,quantity,**extra):
        qty,version=stock(key)
        return dict(sourceId=uid(),requestId=uid(),approvalId=uid(),kind=kind,key=key,expectedVersion=int(version),quantity=quantity,businessDate=day,reason="Synthetic independent operation",**extra)
    def execute(c):
        post(cashier,"request-stock-operation",{"sourceId":uid(),"command":c},403)
        post(buyer,"request-stock-operation",{"sourceId":uid(),"command":c})
        post(buyer,"approve-stock-operation",{"sourceId":uid(),"requesterId":buyer_id,"command":c},403)
        post(manager,"approve-stock-operation",{"sourceId":uid(),"requesterId":buyer_id,"command":c})
        payload={"key":uid(),"command":c}
        result=post(buyer,"post-stock-operation",c,payload=payload)
        assert post(buyer,"post-stock-operation",c,payload=payload)["replayed"]
        return result
    qty,_=stock(key);c=command("count",float(qty))
    execute(c);assert db(f"SELECT count(*) FROM erp_stock_movement WHERE branch_id='{branch}' AND subject_id='{c['requestId']}'")=="0"
    c=command("waste",1);execute(c)
    assert db(f"SELECT count(*) FROM erp_stock_movement WHERE branch_id='{branch}' AND subject_id='{c['requestId']}' AND effect_kind='waste'")=="1"
    qty,_=stock(key)
    post(buyer,"request-stock-operation",{"sourceId":uid(),"command":command("count",float(qty)+1)},409)
    assert get(buyer,"stock-operations") is not None
    destination=uid(); target=dict(key,locationId=destination)
    setup("location",{"locationId":destination,"name":"Synthetic transfer shelf","active":True,"expectedVersion":None})
    setup("stock-key",{"key":target})
    def balance(k):
        return tuple(map(int,db(f"SELECT quantity::bigint||'|'||value_centavos FROM erp_stock_balance WHERE branch_id='{branch}' AND location_id='{k['locationId']}' AND item_id='{k['itemId']}'").split("|")))
    # Direct SQL with a genuinely approved command: a false no-op must fail at the new result fence.
    qty,version=stock(key)
    false_count=command("count",float(qty)-1)
    post(buyer,"request-stock-operation",{"sourceId":uid(),"command":false_count})
    post(manager,"approve-stock-operation",{"sourceId":uid(),"requesterId":buyer_id,"command":false_count})
    def reject_sql(sql,expected):
        import os
        probe=subprocess.run(["psql","-XqAt","-h","127.0.0.1","-U","cafe","-d","cafe_qualification","-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),capture_output=True,text=True)
        assert probe.returncode!=0 and expected in probe.stderr,probe.stderr
    def invalid_result(cmd,extra=""):
        return f"""BEGIN;
        UPDATE erp_finance_approval SET consumed_at=now() WHERE branch_id='{branch}' AND approval_id='{cmd['approvalId']}';
        {extra}
        INSERT INTO erp_stock_command_result(branch_id,request_id,source_id,journal_id,created_at) VALUES('{branch}','{cmd['requestId']}','{cmd['sourceId']}',NULL,now());
        COMMIT;"""
    def assert_unconsumed(cmd):
        assert db(f"SELECT count(*) FROM erp_finance_approval WHERE branch_id='{branch}' AND approval_id='{cmd['approvalId']}' AND consumed_at IS NULL")=="1"
        assert db(f"SELECT count(*) FROM erp_stock_command_result WHERE branch_id='{branch}' AND request_id='{cmd['requestId']}'")=="0"
    reject_sql(invalid_result(false_count),"Count result does not match approved target and version")
    assert_unconsumed(false_count)
    # Use a real independent approval, but a fabricated two-unit waste for a one-unit command.
    bad_waste=command("waste",1)
    post(buyer,"request-stock-operation",{"sourceId":uid(),"command":bad_waste})
    post(manager,"approve-stock-operation",{"sourceId":uid(),"requesterId":buyer_id,"command":bad_waste})
    manager_actor=db(f"SELECT approved_by FROM erp_finance_approval WHERE branch_id='{branch}' AND approval_id='{bad_waste['approvalId']}'")
    wrong=f"""INSERT INTO erp_stock_movement(branch_id,movement_id,location_id,item_id,event_source,effect_kind,quantity_delta,reserved_delta,value_delta_centavos,resulting_version,actor,occurred_at,reason,subject_id,approval_id,approved_by)
    VALUES('{branch}','{uid()}','{key['locationId']}','{key['itemId']}','{bad_waste['sourceId']}','waste',-2,0,0,{int(version)+1},'{buyer_id}',now(),'Synthetic invalid quantity','{bad_waste['requestId']}','{bad_waste['approvalId']}','{manager_actor}');"""
    reject_sql(invalid_result(bad_waste,wrong),"Stock result quantity differs from approved command")
    assert_unconsumed(bad_waste)
    assert db(f"SELECT count(*) FROM erp_stock_movement WHERE branch_id='{branch}' AND event_source='{bad_waste['sourceId']}'")=="0"
    assert stock(key)==[qty,version]
    print("Direct SQL approved-context false count and wrong waste refused; approval/result/movement rolled back PASS")
    before=balance(key); dest=balance(target)
    c=command("transfer",1,destinationLocationId=destination,expectedDestinationVersion=int(stock(target)[1]))
    result=execute(c)["result"]
    after=balance(key); moved=balance(target)
    assert after[0]==before[0]-1 and moved[0]==dest[0]+1 and after[1]+moved[1]==before[1]+dest[1] and len(result["effects"])==2
    assert db(f"SELECT count(*) FROM erp_stock_movement WHERE branch_id='{branch}' AND subject_id='{c['requestId']}'")=="2"
    # Parent command and line IDs are independent, with exact replay and no partial writes.
    def batch(client,path,cmd,expect=200):
        payload={"key":uid(),"command":cmd}
        response=post(client,path,cmd,expect,payload)
        if expect==200:assert post(client,path,cmd,payload=payload)["replayed"]
        return response
    request=uid(); order=uid(); receipt=uid()
    lines=[dict(sourceId=uid(),requestId=uid(),supplierId=supplier,key=k,quantity=3,approvedCeilingCentavos=401) for k in (key,target)]
    request_cmd=dict(sourceId=uid(),batchId=request,supplierId=supplier,lines=lines)
    batch(cashier,"purchase-batch-request",request_cmd,403)
    batch(buyer,"purchase-batch-request",request_cmd)
    approvals=[dict(sourceId=uid(),requestId=x["requestId"],expectedVersion=0) for x in lines]
    batch(buyer,"purchase-batch-approve",dict(sourceId=uid(),batchId=request,lines=approvals),403)
    batch(manager,"purchase-batch-approve",dict(sourceId=uid(),batchId=request,lines=approvals[:1]),409)
    assert db(f"SELECT count(*) FROM erp_purchase_request WHERE branch_id='{branch}' AND request_id IN ('{lines[0]['requestId']}','{lines[1]['requestId']}') AND state='requested'")=="2"
    batch(manager,"purchase-batch-approve",dict(sourceId=uid(),batchId=request,lines=approvals))
    orders=[dict(sourceId=uid(),orderId=uid(),requestId=x["requestId"],expectedRequestVersion=1,agreedTotalCentavos=401) for x in lines]
    batch(buyer,"purchase-batch-order",dict(sourceId=uid(),batchId=order,requestBatchId=request,lines=orders[:1]),409)
    batch(buyer,"purchase-batch-order",dict(sourceId=uid(),batchId=order,requestBatchId=request,lines=orders))
    receipts=[dict(sourceId=uid(),receiptId=uid(),orderId=o["orderId"],quantity=1,expectedOrderVersion=0,expectedStockVersion=int(stock(k)[1]),businessDate=day) for o,k in zip(orders,(key,target))]
    bad=[receipts[0],dict(receipts[1],quantity=4)]
    batch(buyer,"purchase-batch-receive",dict(sourceId=uid(),batchId=uid(),orderBatchId=order,lines=bad),409)
    assert db(f"SELECT count(*) FROM erp_receiving_report WHERE branch_id='{branch}' AND receipt_id IN ('{receipts[0]['receiptId']}','{receipts[1]['receiptId']}')")=="0"
    result=batch(buyer,"purchase-batch-receive",dict(sourceId=uid(),batchId=receipt,orderBatchId=order,lines=receipts))["result"]
    assert result["costCentavos"]==268 and len(result["relatedJournalIds"])==2
    assert len(next(b for b in get(buyer,"purchase-batches") if b["batchId"]==receipt)["lineIds"])==2
    for o in orders:
        assert db(f"SELECT received_qty::bigint||'|'||received_centavos FROM erp_purchase_order WHERE branch_id='{branch}' AND order_id='{o['orderId']}'")=="1|134"
    before=balance(key)
    original=receipts[0]["receiptId"]
    c=command("supplier_return",1,receiptId=original)
    returned=execute(c)["result"]
    assert returned["costCentavos"]==134 and balance(key)==(before[0]-1,before[1]-134)
    assert next(x for x in get(buyer,"supplier-returns") if x["receiptId"]==original)["costCentavos"]==134
    post(buyer,"request-stock-operation",{"sourceId":uid(),"command":command("supplier_return",1,receiptId=original)},409)
    ar=get(buyer,f"party-statement?partyId={customer}&kind=AR&from={day}&through={day}&limit=1&offset=0")
    assert ar["chargesCentavos"]==600 and ar["settledCentavos"]==250 and ar["closingCentavos"]==350 and ar["entryCount"]==2
    recon=get(buyer,"ledger-reconciliation")
    assert recon["stockKeyMismatches"]==0 and recon["stockValueCentavos"]==recon["stockMovementValueCentavos"]
    get(cashier,"ledger-reconciliation",403)
    print("Named transfer exact value, grouped request/approval/order/partial receipt replay and rollback, original return, AR and current reconciliation PASS")
    # Report totals authoritative, not page arithmetic.
    trial=get(buyer,f"trial-balance?from={day}&through={day}")
    for prefix in ("opening","movement","closing"):assert trial[prefix+"Debit"]==trial[prefix+"Credit"]
    stmt=get(buyer,f"party-statement?partyId={supplier}&kind=AP&from={day}&through={day}&limit=1&offset=0")
    assert stmt["openingCentavos"]+stmt["chargesCentavos"]-stmt["settledCentavos"]==stmt["closingCentavos"]
    get(cashier,f"trial-balance?from={day}&through={day}",403)
    print("Named ERP count/waste independent approval and replay, positive-count refusal, complete trial balance and paginated AP statement PASS")
