"""Disposable D27 staging, actual HTTPS named operators and independent DB oracles."""
import importlib.util, os, ssl, urllib.request, http.cookiejar, subprocess, http.client, json, time, signal, socket, atexit, runpy
from pathlib import Path
spec=importlib.util.spec_from_file_location("existing",Path(__file__).resolve().parents[1]/"qualification-http.py")
q=importlib.util.module_from_spec(spec);spec.loader.exec_module(q)
uid=q.uid; env=q.env
class Client(q.Client):
    def __init__(self):
        self.jar=http.cookiejar.CookieJar()
        self.opener=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar),urllib.request.HTTPSHandler(context=ssl.create_default_context(cafile=os.environ["STAGE_CA"])))
        self.token=None
q.Client=Client
def db(sql):
    return subprocess.check_output(["psql","-X","-qAt","-h","127.0.0.1","-U","cafe","-d","cafe_beta_stage","-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),text=True).strip()
owner=Client(); owner.login("ci-owner",os.environ["CAFE_BOOTSTRAP_PASSWORD"])
branch=owner.call("/api/v1/platform/branches")[0]["branchId"]; p=f"/api/v1/platform/branches/{branch}"; root=f"/api/v1/business/branches/{branch}/sales"
owner.call(p+"/iam/features/sales","PUT",{"enabled":True},204)
owner.call(p+"/iam/features/erp","PUT",{"enabled":True},204)
cashier,actor=q.provision(owner,branch,"ci-cashier",[("sales",a) for a in ["menu.read","shift.read","orders.read","open","confirm-cart","cash-intent","cash-complete","fulfill","blind-view","count","close","drawer-operation-intent","drawer-operation-complete","evidence-submit","mixed-reversal-intent","mixed-reversal-complete","delivery-rates.read","confirm-delivery"]]+[("platform","device.pair")])
kitchen,_=q.provision(owner,branch,"ci-kitchen",[("sales",a) for a in ["kitchen.read","kitchen-ack","prepare","ready"]])
manager,manager_id=q.provision(owner,branch,"ci-manager",[("sales",a) for a in ["close-review","approve-close","evidence-resolve","approve-cash-operation","drawer-operation-cancel","delivery.read","delivery-assign","delivery-dispatch","delivery-deliver","delivery-fail","booking.read","booking-resources.read","booking-reserve","booking-revise","booking-cancel","physical-recovery-review"]]+[("erp","approve_finance"),("erp","approve_purchase")])
terminal,drawer,location,item,variant,revision=[uid() for _ in range(6)]
accounts={n:uid() for n in ["inventory","receipt","cogs","cash","tender","clearing","ap","vault","expense","receivable"]}
supplier=uid()
# Offline fabricated financial configuration, not runtime admin authority.
db(f"""BEGIN;
INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES {",".join(f"('{branch}','{v}','{k}',true,'synthetic')" for k,v in accounts.items())};
INSERT INTO erp_posting_map VALUES {",".join(f"('{branch}','{k}','{accounts[d]}','{accounts[c]}',true)" for k,d,c in [("inventory_receipt","inventory","receipt"),("cost_of_goods","cogs","inventory"),("tender_cash","cash","tender"),("tender_clearing","clearing","tender"),("drawer_cash_in","cash","vault"),("drawer_cash_out","vault","cash"),("drawer_drop","vault","cash"),("cash_expense","expense","cash"),("ap_invoice","receipt","ap"),("ap_payment","ap","cash"),("ar_invoice","receivable","tender"),("ar_collection","cash","receivable"),("stock_count_loss","expense","inventory"),("stock_waste","expense","inventory")])};
INSERT INTO erp_period VALUES ('{branch}','{uid()}',(now() AT TIME ZONE 'Asia/Manila')::date-1,(now() AT TIME ZONE 'Asia/Manila')::date+1,false,0);
COMMIT;""")
buyer,buyer_id=q.provision(owner,branch,"ci-buyer",[("erp",a) for a in ["execute","purchase_request","purchase_order","purchase_receive","ap_invoice","settle_document","procurement_read","stock_read","stock_manage","finance_read","party_read","journal_read","ar_originate"]])
erp_root=root.rsplit("/",1)[0]+"/erp"
def erp(c,a,b,expect=200):
    return c.call(erp_root+"/"+a,"POST",q.erp_env(b),expect)
def setup(action,body,expect=200,source=None,client=owner):
    return client.call(erp_root+"/"+action,"POST",{"key":uid(),"command":dict(body,sourceId=source or uid())},expect)
day=db("SELECT (now() AT TIME ZONE 'Asia/Manila')::date")
stock_key={"locationId":location,"itemId":item}
setup("location",{"locationId":location,"name":"Synthetic stock","active":True,"expectedVersion":None})
setup("item",{"itemId":item,"name":"Synthetic coffee","baseUnit":"each","active":True,"expectedVersion":None})
setup("stock-key",{"key":stock_key})
setup("party",{"partyId":supplier,"name":"Synthetic supplier","supplier":True,"customer":False,"active":True,"expected":None})
setup("catalog-variant",{"variantId":variant,"expectedRevisionId":None,"revisionId":revision,"description":"Synthetic coffee","unitCentavos":10000,"key":stock_key,"unitsPerItem":1,"enabled":True},source=revision)
setup("item",{"itemId":item,"name":"Synthetic renamed coffee","baseUnit":"each","active":True,"expectedVersion":0})
setup("item",{"itemId":item,"name":"Forbidden","baseUnit":"each","active":True,"expectedVersion":1},403,client=cashier)
erp(buyer,"receive",{"key":stock_key,"quantity":10,"costCentavos":1000,"expectedVersion":0,"businessDate":day})
assert owner.call(erp_root+"/stock")[0]["onHand"]==10
register={"sourceId":uid(),"key":uid(),"terminalId":terminal,"enabled":True,"label":"Synthetic register"}
cashier.call(root+"/registers/"+drawer,"PUT",register,403)
assert owner.call(root+"/registers/"+drawer,"PUT",register)["result"]["enabled"]
assert owner.call(root+"/registers/"+drawer,"PUT",register)["replayed"]
assert owner.call(root+"/register-admin")["registers"][0]["terminalId"]==terminal

def sale(c,a,b,expect=200):
    r=c.call(root+"/"+a,"POST",env(b),expect); return r["result"] if r else None
cashier.call(root+"/registers",expect=403)
device=uid();issued=owner.call(p+"/devices/issue","POST",{"deviceId":device,"terminalId":terminal,"actorId":actor,"label":"Synthetic"})
cashier.call(p+"/devices/pair","POST",{"deviceId":device,"code":issued["pairingCode"]},204)
assert cashier.call(root+"/registers")[0]["drawerId"]==drawer
shift,order,exchange=[uid() for _ in range(3)]
opened={"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000}
Client().call(root+"/open","POST",env(opened),401)
cashier.call(root+"/open","POST",env(opened),400,csrf=False)
sale(kitchen,"open",opened,403)
sale(cashier,"open",dict(opened,terminalId=uid()),403)
cashier.call(f"/api/v1/business/branches/{uid()}/sales/open","POST",env(opened),403)
owner.call(f"/api/v1/qualification/branches/{branch}/sales/open","POST",env(opened),404)
owner.call(root+"/drawer-recovery-resolve","POST",env({}),404)
owner.call(f"/api/v1/platform/outbox/{branch}?after=0",expect=404)
sale(cashier,"open",opened)
owner.call(root+"/registers/"+drawer,"PUT",dict(register,sourceId=uid(),key=uid(),enabled=False),409)
def cur():
    return {k:cashier.call(root+"/current-shift")[k] for k in ["shiftId","terminalId","epoch","version"]}
def row():
    return next(o for o in cashier.call(root+"/orders") if o["saleId"]==order)
assert sale(cashier,"confirm-cart",{"custody":cur(),"saleId":order,"lines":[{"variantId":variant,"revision":revision,"quantity":2}]})["totalCentavos"]==20000
assert row()["paidCentavos"]==0 and kitchen.call(root+"/kitchen-queue")==[]
sale(kitchen,"prepare",{"saleId":order,"version":row()["version"]},409)
intent=sale(cashier,"cash-intent",{"custody":cur(),"saleId":order,"saleVersion":row()["version"],"exchangeId":exchange,"receivedCentavos":22000})
assert intent["changeCentavos"]==2000
sale(cashier,"count",{"custody":cur(),"actualCentavos":30000},409)
assert row()["pendingExchange"]["exchangeId"]==exchange and kitchen.call(root+"/kitchen-queue")==[]
complete=env({"custody":cur(),"saleId":order,"saleVersion":row()["version"],"exchangeId":exchange})
# Transmit the exact HTTP request, never read its response. Observe the independent
# committed receipt, discard the connection, restart the actual server, then replay.
conn=http.client.HTTPSConnection("localhost",5443,context=ssl.create_default_context(cafile=os.environ["STAGE_CA"]),timeout=10)
headers={"Content-Type":"application/json","X-CSRF-TOKEN":cashier.token,"Cookie":"; ".join(f"{c.name}={c.value}" for c in cashier.jar)}
conn.request("POST",root+"/cash-complete",body=json.dumps(complete).encode(),headers=headers)
key=complete["request"]["key"]
for _ in range(60):
    if db(f"""SELECT count(*) FROM mutation_receipts WHERE "BranchId"='{branch}' AND "Key"='{key}' AND "Operation"='sales.cash-complete.cash-complete'""")=="1":break
    time.sleep(.25)
else:raise AssertionError("Lost-response request did not commit")
conn.close()
os.kill(int(os.environ["STAGE_SERVER_PID"]),signal.SIGTERM)
for _ in range(80):
    try:
        with socket.create_connection(("127.0.0.1",5443),timeout=.2):pass
    except OSError:break
    time.sleep(.25)
else:raise AssertionError("Old server did not stop")
server_env=dict(os.environ);server_env.pop("CAFE_BOOTSTRAP_PASSWORD",None)
with open(os.environ["STAGE_HOST_LOG"],"a") as log:
    restarted=subprocess.Popen(["dotnet",os.environ["STAGE_SERVER_DLL"]],stdout=log,stderr=subprocess.STDOUT,env=server_env)
def stop():
    if restarted.poll() is None:
        restarted.terminate()
        restarted.wait(timeout=10)
atexit.register(stop)
for _ in range(80):
    if restarted.poll() is not None:raise AssertionError("Restarted server exited")
    try:
        with urllib.request.urlopen("https://localhost:5443/health/ready",context=ssl.create_default_context(cafile=os.environ["STAGE_CA"]),timeout=1) as res:
            if res.status==200:break
    except OSError:time.sleep(.25)
else:raise AssertionError("Restarted server not ready")
second=cashier.call(root+"/cash-complete","POST",complete)
third=cashier.call(root+"/cash-complete","POST",complete)
assert second["replayed"] and third["replayed"] and second["result"]==third["result"]
print("Committed response discarded; same named session, paired device and exact receipt replay after actual server restart PASS")
assert row()["paidCentavos"]==20000
ticket=kitchen.call(root+"/kitchen-queue")[0]
sale(kitchen,"kitchen-ack",{"saleId":order,"version":row()["version"],"outboxId":ticket["outboxId"]})
sale(kitchen,"prepare",{"saleId":order,"version":row()["version"]})
sale(kitchen,"ready",{"saleId":order,"version":row()["version"]})
sale(cashier,"fulfill",{"saleId":order,"version":row()["version"]})
sale(cashier,"count",{"custody":cur(),"actualCentavos":29900})
count=cur();approval=uid()
assert manager.call(root+"/close-review/"+shift)["varianceCentavos"]==-100
cashier.call(root+"/close-review/"+shift,expect=403)
sale(cashier,"close",{"custody":count,"approvalId":None,"reason":"Short 100"},409)
sale(manager,"approve-close",{"shiftId":shift,"countVersion":count["version"],"approvalId":approval,"reason":"Short 100"})
assert sale(cashier,"close",{"custody":count,"approvalId":approval,"reason":"Short 100"})["state"]=="Closed"
assert db(f"SELECT quantity::text||'|'||reserved::text||'|'||value_centavos FROM erp_stock_balance WHERE branch_id='{branch}'")=="8.000000|0.000000|800"
assert db(f"SELECT expected_centavos||'|'||actual_centavos FROM sales_count WHERE branch_id='{branch}'")=="30000|29900"
assert db(f"SELECT approved_by FROM sales_close WHERE branch_id='{branch}'")==manager_id
assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND amount_centavos=20000 AND direction=1")=="1"
assert db(f"SELECT sum(l.debit_centavos) FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id) WHERE j.branch_id='{branch}' AND j.posting_type='tender_cash' AND l.account_id='{accounts['cash']}'")=="20000"
assert db(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND posting_type IN ('tender_cash','cost_of_goods')")=="2"
assert db(f"SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id='{branch}' GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x")=="0"
assert cashier.call(root+"/current-shift") is None and kitchen.call(root+"/kitchen-queue")==[]
# Execute exact existing finance and fulfillment oracles on business URLs, not qualification URLs.
class BusinessClient:
    def __init__(self,client):self.client=client
    def __getattr__(self,name):return getattr(self.client,name)
    def call(self,path,*args,**kwargs):
        return self.client.call(path.replace("/api/v1/qualification/branches/","/api/v1/business/branches/"),*args,**kwargs)
base=Path(__file__).resolve().parents[2]
day=db("SELECT (now() AT TIME ZONE 'Asia/Manila')::date")
finance=runpy.run_path(str(base/"tests/Cafe.Sales.Tests/qualification-finance.py"))["finance_oracle"]
finance(BusinessClient(cashier),BusinessClient(manager),db,branch,actor,drawer,terminal,variant,revision,day)
fulfillment=runpy.run_path(str(base/"deploy/qualification-fulfillment.py"))["verify"]
fulfillment(*map(BusinessClient,(owner,cashier,manager,kitchen)),db,branch,manager_id,drawer,terminal,variant,revision)
erp_root=root.rsplit("/",1)[0]+"/erp"
def erp(c,a,b,expect=200):
    return c.call(erp_root+"/"+a,"POST",q.erp_env(b),expect)
pr,po,rr,invoice=[uid() for _ in range(4)]
stock_key={"locationId":location,"itemId":item}
erp(buyer,"purchase-request",{"requestId":pr,"supplierId":supplier,"key":stock_key,"quantity":4,"approvedCeilingCentavos":400})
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
print("Packaged named PR/PO/partial RR/AP allocation and refusal PASS")
customer=uid()
setup("party",{"partyId":customer,"name":"Synthetic named customer","supplier":False,"customer":True,"active":True,"expected":None})
cmd={"sourceId":uid(),"documentId":uid(),"customerId":customer,"reference":"SYNTHETIC-AR-01","amountCentavos":600,"expectedPolicyVersion":1,"approvalId":uid(),"reason":"Synthetic documented non-fiscal obligation","businessDate":day}
assert owner.call(erp_root+"/credit-policy") is None
erp(buyer,"request-receivable",{"command":cmd},409)
# Explicit synthetic approved policy setup only; no ordinary runtime policy mutation.
db(f"INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES('{branch}',true,1000,1,'Synthetic qualification policy','{manager_id}',now())")
assert owner.call(erp_root+"/credit-policy")["version"]==1
erp(buyer,"request-receivable",{"command":cmd})
request=buyer.call(erp_root+"/credit-requests")[0]
assert request["state"]=="pending" and request["command"]["documentId"]==cmd["documentId"]
assert manager.call(erp_root+"/credit-approval-queue")[0]["requestedBy"]==buyer_id
cashier.call(erp_root+"/credit-requests",expect=403)
buyer.call(erp_root+"/credit-approval-queue",expect=403)
erp(buyer,"approve-receivable",{"requesterId":buyer_id,"command":cmd},403)
erp(manager,"approve-receivable",{"requesterId":buyer_id,"command":dict(cmd,amountCentavos=601)},403)
erp(manager,"approve-receivable",{"requesterId":buyer_id,"command":cmd})
approved=buyer.call(erp_root+"/credit-requests")[0]
assert approved["state"]=="approved"
erp(buyer,"originate-receivable",dict(cmd,amountCentavos=601),403)
payload={"key":uid(),"command":cmd}
result=buyer.call(erp_root+"/originate-receivable","POST",payload)
assert result["result"]["journalId"] and not result["replayed"]
assert buyer.call(erp_root+"/originate-receivable","POST",payload)["replayed"]
assert buyer.call(erp_root+"/credit-requests")[0]["state"]=="originated"
invoice=owner.call(erp_root+"/credit-invoices")[0]
assert invoice["principalCentavos"]==600 and invoice["outstandingCentavos"]==600
erp(buyer,"allocate",{"allocationId":uid(),"documentId":cmd["documentId"],"partyId":customer,"kind":2,"amountCentavos":250,"expectedVersion":0,"actualPaidDate":day})
assert owner.call(erp_root+"/credit-invoices")[0]["outstandingCentavos"]==350
assert db(f"SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id='{branch}' AND account_id='{accounts['receivable']}'")=="350"
erp(buyer,"request-receivable",{"command":dict(cmd,sourceId=uid(),documentId=uid(),approvalId=uid(),reference="OVER-CAP",amountCentavos=651)},409)
print("Named AR request, independent approval, exact origin/replay, cap and partial collection PASS")
# Same W04 ERP oracle, isolated DB selector explicit, no route alias in host.
os.environ["CAFE_ORACLE_DATABASE"]="cafe_beta_stage"
ops=runpy.run_path(str(base/"deploy/qualification-erp-operations.py"))["verify"]
ops(*map(BusinessClient,(owner,buyer,manager,cashier)),db,branch,buyer_id,stock_key,day,supplier,setup,customer)
def provision_business(*args,**kwargs):
    c,a=q.provision(*args,**kwargs)
    return BusinessClient(c),a
people=runpy.run_path(str(base/"deploy/qualification-people.py"))["verify"]
people(*map(BusinessClient,(owner,cashier,manager)),db,branch,actor,rr,provision_business)
report=owner.call(root+"/report")
assert len(report["closedShifts"])==3 and all(j["debitCentavos"]==j["creditCentavos"] for j in report["journals"])
cashier.call(root+"/report",expect=403)
assert db(f"SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id='{branch}' GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x")=="0"
print("Expanded packaged owner report and balanced GL PASS")
owner.call(p+"/devices/"+device+"/revoke","POST",{},204)
cashier.call(root+"/registers",expect=403)
cashier.call(root+"/cash-complete","POST",complete,403)
print("EXPANDED STAGING JOURNEY PASS: named device, paid-before-prep, pending close refusal, exact replay, stock 8/value 800, cash 20000, blind 30000/29900, 2 balanced journals, revoked replay and historical route denial. No actual physical cash or full beta acceptance.")
