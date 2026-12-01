"""Disposable D27 staging, actual HTTPS named operators and independent DB oracles."""
import importlib.util, os, ssl, urllib.request, http.cookiejar, subprocess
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
cashier,actor=q.provision(owner,branch,"ci-cashier",[("sales",a) for a in ["menu.read","shift.read","orders.read","open","confirm-cart","cash-intent","cash-complete","fulfill","blind-view","count","close"]]+[("platform","device.pair")])
kitchen,_=q.provision(owner,branch,"ci-kitchen",[("sales",a) for a in ["kitchen.read","kitchen-ack","prepare","ready"]])
manager,manager_id=q.provision(owner,branch,"ci-manager",[("sales",a) for a in ["close-review","approve-close","evidence-resolve"]])
terminal,drawer,location,item,variant,revision=[uid() for _ in range(6)]
accounts={n:uid() for n in ["inventory","receipt","cogs","cash","tender","clearing"]}
# Offline fabricated setup. No runtime setup API or fixture auth.
db(f"""BEGIN;
INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled,label) VALUES('{branch}','{drawer}','{terminal}',true,'Synthetic');
INSERT INTO erp_location VALUES('{branch}','{location}','Synthetic stock',true,0);
INSERT INTO erp_item VALUES('{branch}','{item}','Synthetic coffee','each',true,0);
INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES('{branch}','{location}','{item}',10,0,0,1000,0);
INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES('{branch}','{variant}','{revision}','Synthetic coffee',10000,'{location}','{item}',1,true);
INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES {",".join(f"('{branch}','{v}','{k}',true,'synthetic')" for k,v in accounts.items())};
INSERT INTO erp_posting_map VALUES {",".join(f"('{branch}','{k}','{accounts[d]}','{accounts[c]}',true)" for k,d,c in [("inventory_receipt","inventory","receipt"),("cost_of_goods","cogs","inventory"),("tender_cash","cash","tender"),("tender_clearing","clearing","tender")])};
INSERT INTO erp_period VALUES ('{branch}','{uid()}',(now() AT TIME ZONE 'Asia/Manila')::date-1,(now() AT TIME ZONE 'Asia/Manila')::date+1,false,0);
COMMIT;""")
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
first=cashier.call(root+"/cash-complete","POST",complete)
second=cashier.call(root+"/cash-complete","POST",complete)
assert not first["replayed"] and second["replayed"] and first["result"]==second["result"]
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
assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}'")=="1"
assert db(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND posting_type IN ('tender_cash','cost_of_goods')")=="2"
assert db(f"SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id='{branch}' GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x")=="0"
assert cashier.call(root+"/current-shift") is None and kitchen.call(root+"/kitchen-queue")==[]
owner.call(p+"/devices/"+device+"/revoke","POST",{},204)
cashier.call(root+"/registers",expect=403)
cashier.call(root+"/cash-complete","POST",complete,403)
print("STAGING FIRST SLICE PASS: named device, paid-before-prep, pending close refusal, exact replay, stock 8/value 800, cash 20000, blind 30000/29900, 2 balanced journals, revoked replay and historical route denial. No actual physical cash or full beta acceptance.")
