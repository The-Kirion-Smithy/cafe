"""Named ERP command/report qualification on actual HTTP."""
from uuid import uuid4
def uid():return str(uuid4())
def verify(owner,buyer,manager,cashier,db,branch,buyer_id,key,day,supplier,setup):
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
    # Report totals authoritative, not page arithmetic.
    trial=get(buyer,f"trial-balance?from={day}&through={day}")
    for prefix in ("opening","movement","closing"):assert trial[prefix+"Debit"]==trial[prefix+"Credit"]
    stmt=get(buyer,f"party-statement?partyId={supplier}&kind=AP&from={day}&through={day}&limit=1&offset=0")
    assert stmt["openingCentavos"]+stmt["chargesCentavos"]-stmt["settledCentavos"]==stmt["closingCentavos"]
    get(cashier,f"trial-balance?from={day}&through={day}",403)
    print("Named ERP count/waste independent approval and replay, positive-count refusal, complete trial balance and paginated AP statement PASS")
