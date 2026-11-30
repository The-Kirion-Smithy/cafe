"""Synthetic loopback recovery oracle, using the existing named HTTP fixture."""
from uuid import uuid4
import subprocess, os
def uid():return str(uuid4())
def verify(owner,cashier,manager,kitchen,driver,executor,buyer,db,branch,driver_id,drawer,terminal,variant,revision,key,day):
    q=f"/api/v1/qualification/branches/{branch}/sales"
    def env(c,source=None):return {"request":{"sourceId":source or uid(),"key":uid()},"command":c}
    def post(c,a,cmd,expect=200,payload=None):return c.call(q+"/"+a,"POST",payload or env(cmd),expect)
    def get(c,a,expect=200):return c.call(q+"/"+a,expect=expect)
    def custody():
        r=get(cashier,"current-shift");return {k:r[k] for k in ("shiftId","terminalId","epoch","version")}
    def order(s):return next(x for x in get(cashier,"orders") if x["saleId"]==s)
    def reject(sql,msg):
        p=subprocess.run(["psql","-XqAt","-h","127.0.0.1","-U","cafe","-d","cafe_qualification","-v","ON_ERROR_STOP=1","-c",sql],env=dict(os.environ,PGPASSWORD="synthetic_ci_only"),capture_output=True,text=True)
        assert p.returncode!=0 and msg in p.stderr,p.stderr
    def snapshot(tables):
        return [db(f"SELECT row_to_json(t)::text FROM {t} t WHERE branch_id='{branch}' ORDER BY row_to_json(t)::text") for t in tables]
    financial=("sales_order","sales_tender","sales_cash_movement","erp_stock_balance","erp_stock_movement","erp_journal","erp_journal_line")
    recovery=("sales_delivery","sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","sales_drawer_recovery_review")
    def refused(sql,msg):
        before=snapshot(financial+recovery)
        reject(sql,msg)
        assert snapshot(financial+recovery)==before
    v=int(db(f"SELECT version FROM erp_stock_balance WHERE branch_id='{branch}' AND location_id='{key['locationId']}' AND item_id='{key['itemId']}'"))
    buyer.call(f"/api/v1/qualification/branches/{branch}/erp/receive","POST",{"key":uid(),"command":{"sourceId":uid(),"key":key,"quantity":2,"costCentavos":200,"expectedVersion":v,"businessDate":day}})
    rate,sale,shift,exchange=uid(),uid(),uid(),uid()
    post(owner,"delivery-rate-publish",{"revisionId":rate,"description":"Synthetic supervised custody","feeCentavos":500})
    post(cashier,"open",{"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000})
    total=post(cashier,"confirm-delivery",{"custody":custody(),"saleId":sale,"lines":[{"variantId":variant,"revision":revision,"quantity":1}],"rateRevisionId":rate,"recipient":"Synthetic recipient","contact":"Synthetic contact","address":"Synthetic location"})["result"]["totalCentavos"]
    post(cashier,"cash-intent",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange,"receivedCentavos":total})
    post(cashier,"cash-complete",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":exchange})
    ticket=next(x for x in get(kitchen,"kitchen-queue") if x["saleId"]==sale)
    post(kitchen,"kitchen-ack",{"saleId":sale,"version":ticket["version"],"outboxId":ticket["outboxId"]})
    for action in ("prepare","ready"):post(kitchen,action,{"saleId":sale,"version":order(sale)["version"]})
    post(manager,"delivery-assign",{"saleId":sale,"version":1,"assigneeId":driver_id})
    sv=order(sale)["version"]
    post(driver,"delivery-dispatch",{"saleId":sale,"version":2,"saleVersion":sv,"reason":"Original dispatch"})
    role=db(f"""SELECT "RoleId" FROM role_assignments WHERE "BranchId"='{branch}' AND "ActorId"='{driver_id}'""")
    owner.call(f"/api/v1/platform/branches/{branch}/iam/roles/{role}","PUT",{"name":"ci-driver","permissions":[{"feature":"sales","action":a} for a in ("delivery.read","delivery-dispatch","delivery-deliver")]},204)
    post(driver,"delivery-fail",{"saleId":sale,"version":3,"saleVersion":sv,"reason":"Revoked failure"},403)
    refused(f"UPDATE sales_delivery SET state='Failed',version=version+1,reason='No proof' WHERE branch_id='{branch}' AND sale_id='{sale}'","Revoked driver requires supervised recovery")
    review={"reviewId":uid(),"saleId":sale,"deliveryVersion":3,"saleVersion":sv,"originalAssigneeId":driver_id,"observation":"ReturnedOriginalSuitable","evidenceReference":"SYNTHETIC-D17","reason":"Independently observed original goods"}
    payload=env(review,review["reviewId"]);rid=review["reviewId"]
    post(cashier,"delivery-custody-review",review,403,payload)
    observed=post(owner,"delivery-custody-review",review,payload=payload)["result"]
    assert post(owner,"delivery-custody-review",review,payload=payload)["replayed"]
    refused(f"""INSERT INTO sales_delivery_recovery_review(branch_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,created_at)
    SELECT branch_id,'{uid()}',sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,now() FROM sales_delivery_recovery_review WHERE branch_id='{branch}' AND review_id='{rid}'""","Recovery review requires same-transaction receipt and audit")
    executor_id=executor.call("/api/v1/auth/session")["actorId"]
    cmd={"resolutionId":uid(),"saleId":sale,"deliveryVersion":3,"saleVersion":sv,"originalAssigneeId":driver_id,"reviewId":rid,"evidenceDigest":observed["evidenceDigest"],"recoveryApprovalId":uid()}
    aid=cmd["recoveryApprovalId"];approval={"approvalId":aid,"executorId":executor_id,"command":cmd}
    post(owner,"delivery-custody-approve",approval,403,env(approval,aid))
    post(manager,"delivery-custody-approve",approval,payload=env(approval,aid))
    refused(f"UPDATE sales_delivery_recovery_approval SET consumed_at=now() WHERE branch_id='{branch}' AND approval_id='{aid}'","Recovery approval consumed without exact resolution")
    refused(f"""INSERT INTO sales_delivery_recovery_resolution(branch_id,resolution_id,approval_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,executor_id,created_at)
    VALUES('{branch}','{cmd['resolutionId']}','{aid}','{rid}','{sale}',3,{sv},'{driver_id}','{executor_id}',now())""","Recovery resolution requires exact current consumed approval")
    fin=snapshot(financial);payload=env(cmd,cmd["resolutionId"])
    post(cashier,"delivery-custody-resolve",cmd,403,payload)
    result=post(executor,"delivery-custody-resolve",cmd,payload=payload)["result"]
    assert result["state"]=="Failed" and result["deliveryVersion"]==4
    assert post(executor,"delivery-custody-resolve",cmd,payload=payload)["replayed"] and snapshot(financial)==fin
    refused(f"UPDATE sales_delivery_recovery_review SET reason='Changed' WHERE branch_id='{branch}' AND review_id='{rid}'","Recovery evidence immutable")
    refused(f"UPDATE sales_delivery_recovery_resolution SET sale_version=sale_version+1 WHERE branch_id='{branch}' AND resolution_id='{cmd['resolutionId']}'","Recovery resolution immutable")
    manager_id=manager.call("/api/v1/auth/session")["actorId"]
    post(manager,"delivery-recover",{"saleId":sale,"version":4,"saleVersion":sv,"assigneeId":manager_id,"reason":"Verified retry","returnEvidenceReference":"SYNTHETIC-D17"})
    post(manager,"delivery-dispatch",{"saleId":sale,"version":5,"saleVersion":sv,"reason":"Redispatch"})
    post(manager,"delivery-deliver",{"saleId":sale,"version":6,"saleVersion":sv,"reason":"Handoff"})
    post(cashier,"count",{"custody":custody(),"actualCentavos":10000+total})
    post(cashier,"close",{"custody":custody(),"approvalId":None,"reason":""})
    print("D17 recovery: real named independent review/approval/resolve/replay, direct SQL no-proof and forged lineage refusals, atomic rollback, immutable evidence and unchanged finance PASS")
    shift,op,aid=uid(),uid(),uid()
    post(cashier,"open",{"shiftId":shift,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000})
    c={"shiftId":shift,"shiftVersion":custody()["version"],"operationId":op,"kind":"Expense","amountCentavos":250,"approvalId":aid,"reason":"Synthetic pending evidence"}
    post(manager,"approve-cash-operation",c)
    post(cashier,"drawer-operation-intent",{"custody":custody(),"operationId":op,"kind":"Expense","amountCentavos":250,"approvalId":aid,"reason":c["reason"]})
    v=custody()["version"];path=f"drawer-recovery-intent/{shift}/{op}?expectedVersion={v}"
    get(cashier,path,403);intent=get(owner,path)
    c={"reviewId":uid(),"operationId":op,"shiftId":shift,"expectedShiftVersion":v,"intentDigest":intent["intentDigest"],"observation":"Applied","observedDirection":"Out","observedCentavos":250,"observedEffectAt":None,"evidenceReference":"SYNTHETIC-D17-DRAWER","reason":"Exact effect evidence only"}
    payload=env(c,c["reviewId"])
    assert post(owner,"drawer-recovery-review",c,payload=payload)["result"]["state"]=="Pending"
    assert post(owner,"drawer-recovery-review",c,payload=payload)["replayed"]
    assert db(f"SELECT state FROM sales_drawer_operation WHERE branch_id='{branch}' AND operation_id='{op}'")=="Pending"
    assert db(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{op}'")=="0"
    assert db(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{op}'")=="0"
    post(cashier,"count",{"custody":custody(),"actualCentavos":9750},409)
    refused(f"UPDATE sales_drawer_recovery_review SET reason='Changed' WHERE branch_id='{branch}' AND review_id='{c['reviewId']}'","Recovery evidence immutable")
    print("D17 drawer evidence: pending, exact replay, no money movement/journal/close PASS")
