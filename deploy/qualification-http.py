"""Synthetic loopback qualification only. No credentials in output."""
import argparse, http.cookiejar, json, os, ssl, subprocess, urllib.error, urllib.request, uuid
BASE="https://localhost:5443"
PASSWORD="Synthetic-CI-user-2026!"
def uid(): return str(uuid.uuid4())
class Client:
    def __init__(self):
        self.jar=http.cookiejar.CookieJar()
        self.opener=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar),urllib.request.HTTPSHandler(context=ssl._create_unverified_context()))
        self.token=None
    def call(self,path,method="GET",body=None,expect=200,csrf=True):
        headers={"Accept":"application/json"}
        if body is not None: headers["Content-Type"]="application/json"
        if csrf and self.token: headers["X-CSRF-TOKEN"]=self.token
        req=urllib.request.Request(BASE+path,data=json.dumps(body).encode() if body is not None else None,headers=headers,method=method)
        try:
            with self.opener.open(req,timeout=30) as res: code=res.status; data=res.read()
        except urllib.error.HTTPError as e: code=e.code; data=e.read()
        assert code==expect, f"{method} {path}: expected {expect}, got {code}"
        return json.loads(data) if data and code==200 else None
    def csrf(self): self.token=self.call("/api/v1/auth/csrf")["token"]
    def login(self,name,pwd):
        self.csrf()
        user=self.call("/api/v1/auth/login","POST",{"username":name,"password":pwd})
        self.csrf()
        assert self.call("/api/v1/auth/session")["actorId"]==user["actorId"]
        return user
def db(sql):
    return subprocess.check_output(["psql","-X","-qAt","-h","127.0.0.1","-U","cafe","-d","cafe_qualification","-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),text=True).strip()
def env(body):
    return {"request":{"sourceId":uid(),"key":uid()},"command":body}
def erp_env(body):
    return {"key":uid(),"command":dict(body,sourceId=uid())}
def provision(owner,branch,name,grants,authenticate=True):
    root=f"/api/v1/platform/branches/{branch}/iam"
    role=uid()
    owner.call(root+"/roles/"+role,"PUT",{"name":name,"permissions":[{"feature":f,"action":a} for f,a in grants]},204)
    owner.call(root+"/users","POST",{"username":name,"displayName":name,"password":PASSWORD,"roleId":role},204)
    if not authenticate: return None,None
    c=Client(); actor=c.login(name,PASSWORD)
    return c,actor["actorId"]
def run(expect_modules,seed_browser=False):
    owner=Client()
    owner.login("ci-owner",os.environ["CAFE_BOOTSTRAP_PASSWORD"])
    branch=owner.call("/api/v1/platform/branches")[0]["branchId"]
    path=f"/api/v1/platform/branches/{branch}"
    perms=owner.call(path+"/permissions")
    assert owner.call("/api/v1/auth/session")["username"]=="ci-owner"
    assert all(not f["enabled"] for f in perms["features"] if f["feature"] in ("sales","erp","offline","native","fiscal"))
    assert all(not f["available"] for f in perms["features"] if f["feature"] in ("offline","native","fiscal"))
    if not expect_modules:
        assert all(not f["available"] for f in perms["features"] if f["feature"] in ("sales","erp"))
        owner.call(path+"/iam/features/sales","PUT",{"enabled":True},409)
        owner.call(f"/api/v1/qualification/branches/{branch}/sales/open","POST",env({}),404)
        print("Isolated qualification shell PASS; module donors absent, business journey NOT RUN")
        return
    for feature in ["sales","erp"]:owner.call(path+"/iam/features/"+feature,"PUT",{"enabled":True},204)
    permissions=owner.call(path+"/permissions")["permissions"]
    workspace=any(x["feature"]=="erp" and x["action"]=="stock_setup" for x in permissions)
    cart=any(x["feature"]=="sales" and x["action"]=="confirm-cart" for x in permissions)
    finance=any(x["feature"]=="erp" and x["action"]=="ar_originate" for x in permissions)
    finance_custody=any(x["feature"]=="sales" and x["action"]=="mixed-reversal-intent" for x in permissions)
    fulfillment=any(x["feature"]=="sales" and x["action"]=="booking-reserve" for x in permissions)
    recovery=any(x["feature"]=="sales" and x["action"]=="physical-recovery-review" for x in permissions)
    supervised=any(x["feature"]=="sales" and x["action"]=="delivery-custody-resolve" for x in permissions)
    cashier,actor=provision(owner,branch,"ci-cashier",[("sales",x) for x in ["menu.read","shift.read","orders.read","open","confirm","cash-intent","cash-complete","fulfill","blind-view","count","close"] + (["confirm-cart","evidence-submit","drawer-operation-intent","drawer-operation-complete"] if cart else []) + (["mixed-reversal-intent","mixed-reversal-complete"] if finance_custody else []) + (["delivery-rates.read","confirm-delivery"] if fulfillment else [])]+[("platform","device.pair")])
    kitchen,_=provision(owner,branch,"ci-kitchen",[("sales",x) for x in ["kitchen.read","kitchen-ack","prepare","ready"]]+[("platform","outbox.read")],authenticate=not seed_browser)
    manager,manager_id=provision(owner,branch,"ci-manager",[("sales","close-review"),("sales","approve-close"),("erp","approve_purchase")]+([("sales",x) for x in ["evidence-resolve","approve-cash-operation","drawer-operation-cancel"]] if cart else [])+([("erp","approve_finance")] if finance else [])+([("sales",x) for x in ["delivery.read","delivery-assign","delivery-dispatch","delivery-deliver","delivery-fail","booking.read","booking-resources.read","booking-reserve","booking-revise","booking-cancel"]] if fulfillment else [])+([("sales","delivery-recover"),("sales","physical-recovery-review")] if recovery else [])+([("sales","delivery-custody-approve")] if supervised else []),authenticate=not seed_browser)
    buyer,buyer_id=provision(owner,branch,"ci-buyer",[("erp",x) for x in ["execute","purchase_request","purchase_order","purchase_receive","ap_invoice","settle_document"] + (["stock_read","stock_manage","procurement_read","finance_read","party_read","journal_read"] if workspace else []) + (["ar_originate"] if finance else [])])
    terminal=os.environ["CAFE_QUALIFICATION_TERMINAL"]; drawer=uid();location=uid();item=uid();variant=uid();revision=uid()
    accounts={n:uid() for n in ["inventory","receipt","cogs","cash","tender","ap","clearing","receivable","vault","expense"]}
    supplier=uid()
    if not workspace:
        db(f"""BEGIN;
        INSERT INTO erp_stock_balance VALUES ('{branch}','{location}','{item}',0,0,0,0,0);
        INSERT INTO sales_catalog VALUES ('{branch}','{variant}','{revision}','Synthetic coffee',10000,'{location}','{item}',1,true);
        INSERT INTO erp_party VALUES ('{branch}','{supplier}','Synthetic supplier',true,false,true);
        COMMIT;""")
    db(f"""BEGIN;
    INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES {",".join(f"('{branch}','{v}','{k}',true,'synthetic')" for k,v in accounts.items())};
    INSERT INTO erp_posting_map VALUES {",".join(f"('{branch}','{k}','{accounts[d]}','{accounts[c]}',true)" for k,d,c in [("inventory_receipt","inventory","receipt"),("cost_of_goods","cogs","inventory"),("tender_cash","cash","tender"),("ap_invoice","receipt","ap"),("ap_payment","ap","cash"),("tender_clearing","clearing","tender"),("ar_invoice","receivable","tender"),("ar_collection","cash","receivable"),("drawer_cash_in","cash","vault"),("drawer_cash_out","vault","cash"),("drawer_drop","vault","cash"),("cash_expense","expense","cash"),("stock_count_loss","expense","inventory"),("stock_waste","expense","inventory")])};
    INSERT INTO erp_period VALUES ('{branch}','{uid()}',(now() AT TIME ZONE 'Asia/Manila')::date-1,(now() AT TIME ZONE 'Asia/Manila')::date+1,false,0);
    COMMIT;""")
    if fulfillment:
        driver,driver_id=provision(owner,branch,"ci-driver",[("sales",x) for x in ["delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"]],authenticate=not seed_browser)
        booking_staff,_=provision(owner,branch,"ci-booking",[("sales",x) for x in ["booking-resources.read","booking.read","booking-reserve","booking-revise","booking-cancel"]]+([("sales","delivery-custody-resolve")] if supervised else []),authenticate=not seed_browser)
    day=db("SELECT (now() AT TIME ZONE 'Asia/Manila')::date")
    q=f"/api/v1/qualification/branches/{branch}"
    def sale(c,action,body,expect=200):
        res=c.call(q+"/sales/"+action,"POST",env(body),expect)
        return res["result"] if res else None
    def erp(c,action,body,expect=200):
        res=c.call(q+"/erp/"+action,"POST",erp_env(body),expect)
        return res["result"] if res else None
    register= {"sourceId":uid(),"key":uid(),"terminalId":terminal,"enabled":True,"label":"Main register"}
    assert owner.call(q+"/sales/register-admin")["qualificationTerminalId"]==terminal
    cashier.call(q+"/sales/register-admin",expect=403)
    cashier.call(q+"/sales/registers/"+drawer,"PUT",register,403)
    assert owner.call(q+"/sales/registers/"+drawer,"PUT",register)["result"]["enabled"]
    assert owner.call(q+"/sales/registers/"+drawer,"PUT",register)["replayed"]
    assert owner.call(q+"/sales/register-admin")["registers"][0]["label"]=="Main register"
    renamed=dict(register,sourceId=uid(),key=uid(),label="Front counter")
    assert owner.call(q+"/sales/registers/"+drawer,"PUT",renamed)["result"]["label"]=="Front counter"
    assert cashier.call(q+"/sales/registers")[0]["label"]=="Front counter"
    assert cashier.call(q+"/sales/registers")[0]["drawerId"]==drawer
    assert cashier.call(q+"/sales/current-shift") is None
    key={"locationId":location,"itemId":item}
    if workspace:
        def setup(action,body,expect=200,source=None,client=owner):
            payload={"key":uid(),"command":dict(body,sourceId=source or uid())}
            return client.call(q+"/erp/"+action,"POST",payload,expect)
        setup("location",{"locationId":location,"name":"Main stock","active":True,"expectedVersion":None})
        setup("item",{"itemId":item,"name":"Packaged coffee","baseUnit":"each","active":True,"expectedVersion":None})
        setup("stock-key",{"key":key})
        setup("party",{"partyId":supplier,"name":"Synthetic supplier","supplier":True,"customer":False,"active":True,"expected":None})
        setup("catalog-variant",{"variantId":variant,"expectedRevisionId":None,"revisionId":revision,"description":"Synthetic coffee","unitCentavos":10000,"key":key,"unitsPerItem":1,"enabled":True},source=revision)
        rv=uid(); recipe=uid()
        setup("recipe-version",{"recipeId":recipe,"versionId":rv,"description":"Recipe example (not sellable)","minimumSaleIncrement":1,"yield":1,"ingredients":[{"itemId":item,"quantity":1}]},source=rv)
        assert owner.call(q+"/erp/recipes")[0]["versionId"]==rv
        assert owner.call(q+"/erp/catalog")[0]["revisionId"]==revision
        assert owner.call(q+"/erp/locations")[0]["name"]=="Main stock"
        assert owner.call(q+"/erp/items")[0]["baseUnit"]=="each"
        assert buyer.call(q+"/erp/stock")[0]["onHand"]==0
        setup("item",{"itemId":item,"name":"Packaged coffee","baseUnit":"each","active":False,"expectedVersion":0},409)
        setup("item",{"itemId":item,"name":"Packaged coffee","baseUnit":"each","active":True,"expectedVersion":0},403,client=cashier)
        print("Named catalog, stock key, party and recipe CRUD qualification PASS")
    stock=erp(buyer,"receive",{"key":key,"quantity":10,"costCentavos":1000,"expectedVersion":0,"businessDate":day})
    assert stock["costCentavos"]==1000
    menu=cashier.call(q+"/sales/menu")
    assert menu==[{"variantId":variant,"revisionId":revision,"description":"Synthetic coffee","unitCentavos":10000,"availableQuantity":10}]
    if not seed_browser: kitchen.call(q+"/sales/menu",expect=403)
    if seed_browser:
        if finance:
            policy_owner=owner.call("/api/v1/auth/session")["actorId"]
            db(f"INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES('{branch}',true,100000,1,'Synthetic browser policy','{policy_owner}',now())")
        # The browser must independently sign in; do not spend its IP rate budget on redundant fixture sessions.
        print("Synthetic named browser fixture ready; business journey NOT RUN")
        return
    device=uid()
    devices=path+"/devices"
    issue={"deviceId":device,"terminalId":terminal,"actorId":actor,"label":"Synthetic registered terminal"}
    cashier.call(devices+"/issue","POST",issue,403)
    issued=owner.call(devices+"/issue","POST",issue)
    assert "pairingCode" not in owner.call(devices)[0] and "credentialDigest" not in owner.call(devices)[0]
    # Once enrolled, no synthetic fallback even before pairing.
    cashier.call(q+"/sales/registers",expect=403)
    cashier.call(devices+"/pair","POST",{"deviceId":device,"code":"0"*64},403)
    cashier.call(devices+"/pair","POST",{"deviceId":device,"code":issued["pairingCode"]},204)
    cashier.call(devices+"/pair","POST",{"deviceId":device,"code":issued["pairingCode"]},403)
    assert cashier.call(devices+"/current")["terminalId"]==terminal
    assert cashier.call(q+"/sales/registers")[0]["drawerId"]==drawer
    print("Named one-time device pairing and no-fallback fence PASS")
    shift=uid(); order=uid(); exchange=uid()
    def custody(v):return {"shiftId":shift,"terminalId":terminal,"epoch":1,"version":v}
    opened={"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000}
    Client().call(q+"/sales/open","POST",env(opened),401)
    cashier.call(q+"/sales/open","POST",env(opened),400,csrf=False)
    sale(kitchen,"open",opened,403)
    sale(cashier,"open",dict(opened,terminalId=uid()),403)
    cashier.call(f"/api/v1/qualification/branches/{uid()}/sales/open","POST",env(opened),403)
    assert sale(cashier,"open",opened)["epoch"]==1
    assert cashier.call(q+"/sales/current-shift")["shiftId"]==shift
    owner.call(q+"/sales/registers/"+drawer,"PUT",dict(register,sourceId=uid(),key=uid(),enabled=False),409)
    view=cashier.call(q+"/sales/blind-view","POST",custody(1))
    assert set(view)=={"shiftId","epoch","version","state"}
    assert sale(cashier,"confirm",{"custody":custody(1),"saleId":order,"variantId":variant,"revision":revision,"quantity":2})["totalCentavos"]==20000
    assert cashier.call(q+"/sales/orders")[0]["paidCentavos"]==0
    assert kitchen.call(q+"/sales/kitchen-queue")==[]
    intent=sale(cashier,"cash-intent",{"custody":custody(1),"saleId":order,"saleVersion":1,"exchangeId":exchange,"receivedCentavos":22000})
    assert intent["changeCentavos"]==2000
    assert cashier.call(q+"/sales/orders")[0]["pendingExchange"]["exchangeId"]==exchange
    complete=env({"custody":custody(2),"saleId":order,"saleVersion":1,"exchangeId":exchange})
    a=cashier.call(q+"/sales/cash-complete","POST",complete)
    replay=cashier.call(q+"/sales/cash-complete","POST",complete)
    assert not a["replayed"] and replay["replayed"] and a["result"]==replay["result"]
    changed=json.loads(json.dumps(complete));changed["command"]["exchangeId"]=uid()
    cashier.call(q+"/sales/cash-complete","POST",changed,409)
    events=kitchen.call(f"/api/v1/platform/outbox/{branch}?after=0")["events"]
    ticket=next(x for x in events if x["type"]=="sales.kitchen-ticket")
    assert cashier.call(q+"/sales/orders")[0]["paidCentavos"]==20000
    queue=kitchen.call(q+"/sales/kitchen-queue")
    assert len(queue)==1 and queue[0]["outboxId"]==ticket["id"] and "totalCentavos" not in queue[0]
    cashier.call(q+"/sales/kitchen-queue",expect=403)
    sale(kitchen,"prepare",{"saleId":order,"version":2},409)
    sale(kitchen,"kitchen-ack",{"saleId":order,"version":2,"outboxId":ticket["id"]})
    prep=sale(kitchen,"prepare",{"saleId":order,"version":3})
    assert prep["state"]=="Preparing" and "costCentavos" not in prep
    sale(kitchen,"ready",{"saleId":order,"version":4})
    sale(cashier,"fulfill",{"saleId":order,"version":5})
    counted=sale(cashier,"count",{"custody":custody(3),"actualCentavos":29900})
    assert counted["state"]=="Counted" and "expectedCentavos" not in counted
    cashier.call(q+"/sales/close-review/"+shift,expect=403)
    cashier.call(q+"/sales/close-queue",expect=403)
    assert manager.call(q+"/sales/close-queue")[0]["varianceCentavos"]==-100
    review=manager.call(q+"/sales/close-review/"+shift);assert review["varianceCentavos"]==-100
    approval=uid()
    sale(cashier,"close",{"custody":custody(4),"approvalId":None,"reason":"Short 100"},409)
    sale(manager,"approve-close",{"shiftId":shift,"countVersion":4,"approvalId":approval,"reason":"Short 100"})
    if cart:
        choices=cashier.call(q+"/sales/approvals")
        assert len(choices)==1 and choices[0]["approvalId"]==approval and choices[0]["reason"]=="Short 100" and choices[0]["shiftVersion"]==4
        assert "expectedCentavos" not in choices[0] and "managerSessionId" not in choices[0]
        kitchen.call(q+"/sales/approvals",expect=403)
    assert sale(cashier,"close",{"custody":custody(4),"approvalId":approval,"reason":"Short 100"})["state"]=="Closed"
    if cart: assert cashier.call(q+"/sales/approvals")==[]
    assert db(f"SELECT quantity::text||'|'||reserved::text||'|'||value_centavos FROM erp_stock_balance WHERE branch_id='{branch}'")=="8.000000|0.000000|800"
    assert db(f"SELECT expected_centavos||'|'||actual_centavos FROM sales_count WHERE branch_id='{branch}'")=="30000|29900"
    assert db(f"SELECT approved_by FROM sales_close WHERE branch_id='{branch}'")==manager_id
    assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}'")=="1"
    assert db(f"SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id='{branch}' GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x")=="0"
    assert cashier.call(q+"/sales/current-shift") is None
    cashier.call(q+"/sales/report",expect=403)
    report=owner.call(q+"/sales/report")
    assert report["closedShifts"][0]["actualCentavos"]==29900 and report["stock"][0]["quantity"]==8
    assert all(j["debitCentavos"]==j["creditCentavos"] for j in report["journals"])
    assert kitchen.call(q+"/sales/kitchen-queue")==[]
    print("Authenticated online synthetic cashier journey and operator projections PASS; physical cash/printing not tested")
    pr=uid();po=uid();rr=uid();invoice=uid()
    erp(buyer,"purchase-request",{"requestId":pr,"supplierId":supplier,"key":key,"quantity":4,"approvedCeilingCentavos":400})
    erp(buyer,"approve-purchase",{"requestId":pr,"expectedVersion":0},403)
    erp(manager,"approve-purchase",{"requestId":pr,"expectedVersion":0})
    erp(buyer,"purchase-order",{"orderId":po,"requestId":pr,"expectedRequestVersion":1,"agreedTotalCentavos":400})
    version=int(db(f"SELECT version FROM erp_stock_balance WHERE branch_id='{branch}'"))
    erp(buyer,"receiving-report",{"receiptId":rr,"orderId":po,"quantity":2,"expectedOrderVersion":0,"expectedStockVersion":version,"businessDate":day})
    erp(buyer,"match-invoice",{"invoiceId":invoice,"receiptId":rr,"supplierId":supplier,"supplierReference":"test invoice","amountCentavos":201,"businessDate":day},409)
    erp(buyer,"match-invoice",{"invoiceId":invoice,"receiptId":rr,"supplierId":supplier,"supplierReference":"test invoice","amountCentavos":200,"businessDate":day})
    erp(buyer,"allocate",{"allocationId":uid(),"documentId":invoice,"partyId":supplier,"kind":1,"amountCentavos":100,"expectedVersion":0,"actualPaidDate":day})
    erp(buyer,"allocate",{"allocationId":uid(),"documentId":invoice,"partyId":supplier,"kind":1,"amountCentavos":101,"expectedVersion":1,"actualPaidDate":day},409)
    assert db(f"SELECT outstanding_centavos FROM erp_open_document WHERE branch_id='{branch}'")=="100"
    if workspace:
        assert buyer.call(q+"/erp/documents")[0]["outstandingCentavos"]==100
        assert buyer.call(q+"/erp/purchase-orders")[0]["receivedQuantity"]==2
        journal=owner.call(q+"/erp/journals")[0]["journalId"]
        lines=owner.call(q+"/erp/journals/"+journal)["lines"]
        assert sum(x["debitCentavos"] for x in lines)==sum(x["creditCentavos"] for x in lines)
        cashier.call(q+"/erp/documents",expect=403)
        print("Actual procurement, stock and journal read projections PASS")
    print("Authenticated synthetic PR/PO/partial RR/AP invoice/partial settlement PASS")
    if cart:
        assert workspace
        ingredient=uid(); variant2=uid(); rev2=uid(); recipe2=uid(); rv2=uid()
        setup("item",{"itemId":ingredient,"name":"Milk","baseUnit":"ml","active":True,"expectedVersion":None})
        key2={"locationId":location,"itemId":ingredient}
        setup("stock-key",{"key":key2})
        erp(buyer,"receive",{"key":key2,"quantity":20,"costCentavos":400,"expectedVersion":0,"businessDate":day})
        setup("recipe-version",{"recipeId":recipe2,"versionId":rv2,"description":"Latte","minimumSaleIncrement":1,"yield":1,"ingredients":[{"itemId":item,"quantity":2},{"itemId":ingredient,"quantity":3}]},source=rv2)
        setup("catalog-variant",{"variantId":variant2,"expectedRevisionId":None,"revisionId":rev2,"description":"Latte","unitCentavos":15000,"key":key,"unitsPerItem":1,"enabled":True},source=rev2)
        newrev=uid()
        binding={"sourceId":newrev,"key":uid(),"expectedRevisionId":rev2,"revisionId":newrev,"recipeVersionId":rv2}
        cashier.call(q+"/sales/recipe-bindings/"+variant2,"PUT",binding,403)
        assert owner.call(q+"/sales/recipe-bindings/"+variant2,"PUT",binding)["result"]["recipeVersionId"]==rv2
        assert owner.call(q+"/sales/recipe-bindings/"+variant2,"PUT",binding)["replayed"]
        assert next(x for x in cashier.call(q+"/sales/menu") if x["variantId"]==variant2)["availableQuantity"]==5
        shift=uid(); order=uid(); exchange=uid()
        sale(cashier,"open",dict(opened,shiftId=shift))
        def cur():
            v=cashier.call(q+"/sales/current-shift")
            return {k:v[k] for k in ["shiftId","terminalId","epoch","version"]}
        def orderrow():return next(x for x in cashier.call(q+"/sales/orders") if x["saleId"]==order)
        command={"custody":cur(),"saleId":order,"lines":[{"variantId":variant,"revision":revision,"quantity":2},{"variantId":variant2,"revision":newrev,"quantity":2}]}
        stale=json.loads(json.dumps(command));stale["lines"][1]["revision"]=rev2
        sale(cashier,"confirm-cart",stale,409)
        assert sale(cashier,"confirm-cart",command)["totalCentavos"]==50000
        assert len(orderrow()["lines"])==2
        tender=uid()
        evidence={"custody":cur(),"saleId":order,"saleVersion":orderrow()["version"],"tenderId":tender,"channel":"GCASH","evidenceReference":"Synthetic mixed proof","amountCentavos":7000}
        pending=sale(cashier,"evidence-submit",evidence)
        assert pending["paidCentavos"]==0 and not pending["fullyPaid"]
        assert kitchen.call(q+"/sales/kitchen-queue")==[]
        assert cashier.call(q+"/sales/tenders")[0]["state"]=="Pending"
        cashier.call(q+"/sales/evidence-queue",expect=403)
        assert manager.call(q+"/sales/evidence-queue")[0]["tenderId"]==tender
        resolution={"saleId":order,"saleVersion":orderrow()["version"],"tenderId":tender,"confirm":True,"reason":"Verified synthetic clearing evidence"}
        sale(cashier,"evidence-resolve",resolution,403)
        assert sale(manager,"evidence-resolve",resolution)["remainingCentavos"]==43000
        assert kitchen.call(q+"/sales/kitchen-queue")==[]
        intent=sale(cashier,"cash-intent",{"custody":cur(),"saleId":order,"saleVersion":orderrow()["version"],"exchangeId":exchange,"receivedCentavos":45000})
        assert intent["appliedCentavos"]==43000 and intent["changeCentavos"]==2000
        sale(cashier,"cash-complete",{"custody":cur(),"saleId":order,"saleVersion":orderrow()["version"],"exchangeId":exchange})
        ticket=kitchen.call(q+"/sales/kitchen-queue")[0]
        assert len(ticket["lines"])==2 and all(set(x)=={"description","quantity"} for x in ticket["lines"])
        sale(kitchen,"kitchen-ack",{"saleId":order,"version":ticket["version"],"outboxId":ticket["outboxId"]})
        for action,client in [("prepare",kitchen),("ready",kitchen),("fulfill",cashier)]:
            sale(client,action,{"saleId":order,"version":orderrow()["version"]})
        assert db(f"SELECT quantity::text FROM erp_stock_balance WHERE branch_id='{branch}' AND item_id='{item}'")=="4.000000"
        assert db(f"SELECT quantity::text FROM erp_stock_balance WHERE branch_id='{branch}' AND item_id='{ingredient}'")=="14.000000"
        operation=uid(); approval=uid(); reason="Synthetic vault transfer"
        review=manager.call(q+"/sales/drawer-review")[0]
        sale(manager,"approve-cash-operation",{"shiftId":shift,"shiftVersion":review["shiftVersion"],"operationId":operation,"kind":"Drop","amountCentavos":3000,"approvalId":approval,"reason":reason})
        choices=cashier.call(q+"/sales/approvals")
        assert len(choices)==1 and choices[0]["operationId"]==operation and choices[0]["amountCentavos"]==3000 and choices[0]["kind"]=="Drop"
        sale(cashier,"drawer-operation-intent",{"custody":cur(),"operationId":operation,"kind":"Drop","amountCentavos":3000,"approvalId":approval,"reason":reason})
        assert cashier.call(q+"/sales/drawer-operations")[0]["state"]=="Pending"
        if recovery:
            review={"shiftId":shift,"shiftVersion":cur()["version"],"intentId":operation,"kind":"Drawer","observation":"Unknown","observedCashCentavos":None,"evidenceReference":"Synthetic unknown observation","reason":"Independent check only"}
            cashier.call(q+"/sales/physical-recovery",expect=403)
            sale(cashier,"physical-recovery-review",review,403)
            assert any(x["intentId"]==operation for x in manager.call(q+"/sales/physical-recovery"))
            sale(manager,"physical-recovery-review",review)
            observed=next(x for x in manager.call(q+"/sales/physical-recovery") if x["intentId"]==operation)
            assert observed["reviews"][0]["evidence"]["observation"]=="Unknown"
            assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{operation}'")=="0"
            print("Independent unknown physical recovery evidence, pending custody preserved PASS")
        sale(cashier,"count",{"custody":cur(),"actualCentavos":50000},409)
        assert sale(cashier,"drawer-operation-complete",{"custody":cur(),"operationId":operation})["state"]=="Applied"
        assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{operation}' AND direction=-1 AND amount_centavos=3000")=="1"
        if finance_custody:
            assert db(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{operation}' AND posting_type='drawer_drop'")=="1"
            assert db(f"SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id='{branch}' AND account_id='{accounts['vault']}'")=="3000"
        cancelop=uid(); cancelapproval=uid(); reason="Synthetic cancelled transfer"
        sale(manager,"approve-cash-operation",{"shiftId":shift,"shiftVersion":cur()["version"],"operationId":cancelop,"kind":"CashOut","amountCentavos":100,"approvalId":cancelapproval,"reason":reason})
        sale(cashier,"drawer-operation-intent",{"custody":cur(),"operationId":cancelop,"kind":"CashOut","amountCentavos":100,"approvalId":cancelapproval,"reason":reason})
        sale(manager,"drawer-operation-cancel",{"shiftId":shift,"shiftVersion":cur()["version"],"operationId":cancelop,"reason":"Verified no physical transfer"})
        assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{cancelop}'")=="0"
        sale(cashier,"count",{"custody":cur(),"actualCentavos":50000})
        assert manager.call(q+"/sales/close-review/"+shift)["expectedCentavos"]==50000
        sale(cashier,"close",{"custody":cur(),"approvalId":None,"reason":""})
        assert db(f"SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id='{branch}' AND account_id='{accounts['clearing']}'")=="7000"
        print("Named multi-line recipe cart, partial clearing + cash, drawer drop/cancel and reconciliation PASS")
    if fulfillment:
        import runpy
        from pathlib import Path
        runpy.run_path(str(Path(__file__).resolve().parent/"qualification-fulfillment.py"))["verify"](owner,cashier,manager,kitchen,db,branch,manager_id,drawer,terminal,variant,revision)
    if finance_custody:
        import runpy
        from pathlib import Path
        oracle=runpy.run_path(str(Path(__file__).resolve().parent.parent/"tests/Cafe.Sales.Tests/qualification-finance.py"))["finance_oracle"]
        oracle(cashier,manager,db,branch,actor,drawer,terminal,variant,revision,day)
    if fulfillment and finance_custody:
        assert driver_id in [x["actorId"] for x in manager.call(q+"/sales/delivery-assignees")]
        assert actor not in [x["actorId"] for x in manager.call(q+"/sales/delivery-assignees")]
        cashier.call(q+"/sales/delivery-assignees",expect=403)
        runpy.run_path(str(Path(__file__).resolve().parent.parent/"tests/Cafe.Sales.Tests/qualification-fulfillment.py"))["fulfillment_oracle"](owner,cashier,manager,kitchen,driver,booking_staff,db,branch,driver_id,drawer,terminal,variant,revision)
    if finance:
        customer=uid()
        setup("party",{"partyId":customer,"name":"Synthetic named customer","supplier":False,"customer":True,"active":True,"expected":None})
        cmd={"sourceId":uid(),"documentId":uid(),"customerId":customer,"reference":"SYNTHETIC-AR-01","amountCentavos":600,"expectedPolicyVersion":1,"approvalId":uid(),"reason":"Synthetic documented non-fiscal obligation","businessDate":day}
        assert owner.call(q+"/erp/credit-policy") is None
        erp(buyer,"request-receivable",{"command":cmd},409)
        # Explicit synthetic approved policy setup only; no ordinary runtime policy mutation.
        db(f"INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES('{branch}',true,1000,1,'Synthetic qualification policy','{manager_id}',now())")
        assert owner.call(q+"/erp/credit-policy")["version"]==1
        erp(buyer,"request-receivable",{"command":cmd})
        request=buyer.call(q+"/erp/credit-requests")[0]
        assert request["state"]=="pending" and request["command"]["documentId"]==cmd["documentId"]
        assert manager.call(q+"/erp/credit-approval-queue")[0]["requestedBy"]==buyer_id
        cashier.call(q+"/erp/credit-requests",expect=403)
        buyer.call(q+"/erp/credit-approval-queue",expect=403)
        erp(buyer,"approve-receivable",{"requesterId":buyer_id,"command":cmd},403)
        erp(manager,"approve-receivable",{"requesterId":buyer_id,"command":dict(cmd,amountCentavos=601)},403)
        erp(manager,"approve-receivable",{"requesterId":buyer_id,"command":cmd})
        approved=buyer.call(q+"/erp/credit-requests")[0]
        assert approved["state"]=="approved"
        erp(buyer,"originate-receivable",dict(cmd,amountCentavos=601),403)
        payload={"key":uid(),"command":cmd}
        result=buyer.call(q+"/erp/originate-receivable","POST",payload)
        assert result["result"]["journalId"] and not result["replayed"]
        assert buyer.call(q+"/erp/originate-receivable","POST",payload)["replayed"]
        assert buyer.call(q+"/erp/credit-requests")[0]["state"]=="originated"
        invoice=owner.call(q+"/erp/credit-invoices")[0]
        assert invoice["principalCentavos"]==600 and invoice["outstandingCentavos"]==600
        erp(buyer,"allocate",{"allocationId":uid(),"documentId":cmd["documentId"],"partyId":customer,"kind":2,"amountCentavos":250,"expectedVersion":0,"actualPaidDate":day})
        assert owner.call(q+"/erp/credit-invoices")[0]["outstandingCentavos"]==350
        assert db(f"SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id='{branch}' AND account_id='{accounts['receivable']}'")=="350"
        erp(buyer,"request-receivable",{"command":dict(cmd,sourceId=uid(),documentId=uid(),approvalId=uid(),reference="OVER-CAP",amountCentavos=651)},409)
        print("Named AR request, independent approval, exact origin/replay, cap and partial collection PASS")
    if any(x["feature"]=="people" and x["available"] for x in perms["features"]):
        runpy.run_path(str(Path(__file__).resolve().parent/"qualification-people.py"))["verify"](owner,cashier,manager,db,branch,actor,rr,provision)
    if any(x["feature"]=="erp" and x["action"]=="stock_manage" for x in permissions):
        runpy.run_path(str(Path(__file__).resolve().parent/"qualification-erp-operations.py"))["verify"](owner,buyer,manager,cashier,db,branch,buyer_id,key,day,supplier,setup,customer)
    if fulfillment:
        runpy.run_path(str(Path(__file__).resolve().parent/"qualification-concurrency.py"))["verify"](owner,manager,booking_staff,cashier,db,branch)
    if supervised:
        runpy.run_path(str(Path(__file__).resolve().parent/"qualification-supervised-recovery.py"))["verify"](owner,cashier,manager,kitchen,driver,booking_staff,buyer,db,branch,driver_id,drawer,terminal,variant,revision,key,day)
    owner.call(devices+"/"+device+"/revoke","POST",{},204)
    cashier.call(devices+"/current",expect=403)
    cashier.call(q+"/sales/registers",expect=403)
    cashier.call(q+"/sales/current-shift",expect=403)
    print("Device revocation and cashier approval discovery PASS")
    # Leave a genuinely active second paired credential for the offline restore drill.
    replacement=uid()
    issued=owner.call(devices+"/issue","POST",dict(issue,deviceId=replacement,label="Synthetic recovery drill terminal"))
    cashier.call(devices+"/pair","POST",{"deviceId":replacement,"code":issued["pairingCode"]},204)
    assert cashier.call(devices+"/current")["terminalId"]==terminal
    assert db(f"SELECT count(*) FROM platform_device WHERE branch_id='{branch}' AND revoked_at IS NULL AND paired_at IS NOT NULL")=="1"
if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("--expect-modules",action="store_true");p.add_argument("--seed-browser",action="store_true");args=p.parse_args();run(args.expect_modules,args.seed_browser)
