"""Synthetic loopback recovery oracle, using the existing named HTTP fixture."""
from uuid import uuid4
import subprocess, os, json, hashlib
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
    recovery=("platform_recovery_proof","sales_delivery","sales_delivery_recovery_review","sales_delivery_recovery_approval","sales_delivery_recovery_resolution","sales_drawer_recovery_review")
    def stamp():
        return snapshot(financial+recovery+("branch_sequences",))+[db(f"""SELECT row_to_json(t)::text FROM {t} t WHERE "BranchId"='{branch}' ORDER BY row_to_json(t)::text""") for t in ("mutation_receipts","audit_entries","outbox")]
    def refused(sql,msg):
        before=stamp()
        reject(sql,msg)
        assert stamp()==before
    def compact(v):return json.dumps(v,separators=(",",":"),ensure_ascii=True)
    def hashtext(v):return hashlib.sha256(v.encode()).hexdigest().upper()
    def literal(v):return "'"+str(v).replace("'","''")+"'"
    def session(actor):
        return db(f"""SELECT "Id" FROM sessions WHERE "ActorId"='{actor}' AND NOT "Revoked" ORDER BY "ExpiresAt" DESC LIMIT 1""")
    def tags(actor,action,src,resource,k,digest,result):
        op="sales."+action+"."+action
        return f"""
        INSERT INTO mutation_receipts("BranchId","Operation","Key","Digest","Result","ActorId","Resource","SourceId") VALUES('{branch}','{op}','{k}','{digest}',{literal(result)},'{actor}','{resource}','{src}');
        INSERT INTO audit_entries("Id","ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation","OccurredAt") VALUES('{uid()}','{actor}','{branch}','sales','{action}','sales.{action}','{resource}','Authoritative transition','{src}',now()),('{uid()}','{actor}','{branch}','sales','{action}','mutation','{resource}','{digest}','{k}',now());
        """
    def proof(actor,action,src,resource,k,command,digest,evidence,result):
        return f"""INSERT INTO platform_recovery_proof(branch_id,action,source_id,actor_id,session_id,resource,key,command_json,command_digest,evidence_json,result_json)
        VALUES('{branch}','{action}','{src}','{actor}','{session(actor)}','{resource}','{k}',{literal(command)},'{digest}',{literal(evidence)},{literal(result)});"""
    def old_check(actor,action,src,resource):
        return f"""DO $$ BEGIN IF NOT platform_recovery_receipt('{branch}','{actor}','{src}','{resource}','{action}') THEN RAISE EXCEPTION 'RF01 fixture did not reach 02400 identity gate'; END IF; END $$;"""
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
    observer=owner.call("/api/v1/auth/session")["actorId"]
    for mode,msg in (("digest","RF01 canonical command digest mismatch"),("result","RF01 canonical result mismatch"),("version","RF01 dispatch review canonical lineage mismatch"),("branch","RF01 dispatch review canonical lineage mismatch"),("evidence","RF01 dispatch review canonical lineage mismatch"),("actor","RF01 dispatch review canonical lineage mismatch")):
        fake=uid();k=uid();raw=dict(review,reviewId=fake);canonical=dict(raw)
        if mode=="version":raw["deliveryVersion"]=canonical["deliveryVersion"]=4
        e=compact(dict(branch=uid() if mode=="branch" else branch,observer=driver_id if mode=="actor" else observer,command=canonical))
        digest=hashtext(compact(raw)) if mode!="digest" else "A"*64
        ed=hashtext(e) if mode!="evidence" else "B"*64
        result=compact(dict(reviewId=fake,saleId=sale,deliveryVersion=3,observation=review["observation"],evidenceDigest=ed,**({"forged":True} if mode=="result" else {})))
        action="delivery-custody-review"
        row=f"""INSERT INTO sales_delivery_recovery_review(branch_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,created_at)
        SELECT branch_id,'{fake}',sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,'{ed}',now() FROM sales_delivery_recovery_review WHERE branch_id='{branch}' AND review_id='{rid}';"""
        refused("BEGIN;"+row+tags(observer,action,fake,sale,k,digest,result)+old_check(observer,action,fake,sale)+proof(observer,action,fake,sale,k,compact(raw),digest,e,result)+"SET CONSTRAINTS ALL IMMEDIATE; COMMIT;",msg)
    fake=uid();k=uid();action="delivery-custody-review"
    refused("BEGIN;"+tags(observer,action,fake,sale,k,"A"*64,"{}")+old_check(observer,action,fake,sale)+"SET CONSTRAINTS ALL IMMEDIATE; COMMIT;","RF01 orphan or prior-transaction recovery lineage")
    assert db(f"SELECT platform_recovery_receipt('{branch}','{observer}','{rid}','{sale}','delivery-custody-review')")=="f"
    assert db(f"SELECT count(*) FROM platform_recovery_proof WHERE branch_id='{branch}' AND source_id='{rid}' AND created_xid=pg_current_xact_id()")=="0"
    executor_id=executor.call("/api/v1/auth/session")["actorId"]
    cmd={"resolutionId":uid(),"saleId":sale,"deliveryVersion":3,"saleVersion":sv,"originalAssigneeId":driver_id,"reviewId":rid,"evidenceDigest":observed["evidenceDigest"],"recoveryApprovalId":uid()}
    aid=cmd["recoveryApprovalId"];approval={"approvalId":aid,"executorId":executor_id,"command":cmd}
    manager_id=manager.call("/api/v1/auth/session")["actorId"]
    fake=uid();fakecmd=dict(cmd,recoveryApprovalId=fake,resolutionId=uid())
    fakeapproval=dict(approval,approvalId=fake,command=fakecmd)
    raw=compact(fakeapproval);e=compact(dict(branch=branch,executor=executor_id,command=fakecmd));k=uid();digest=hashtext(raw)
    result=compact(dict(approvalId=fake,action="delivery-custody-resolve"))
    action="delivery-custody-approve";bad="C"*64
    row=f"""INSERT INTO sales_delivery_recovery_approval(branch_id,approval_id,review_id,resolution_id,executor_id,approver_id,approver_session_id,command_digest,expires_at,created_at)
    VALUES('{branch}','{fake}','{rid}','{fakecmd['resolutionId']}','{executor_id}','{manager_id}','{session(manager_id)}','{bad}',now()+interval '10 minutes',now());"""
    refused("BEGIN;"+row+tags(manager_id,action,fake,sale,k,digest,result)+old_check(manager_id,action,fake,sale)+proof(manager_id,action,fake,sale,k,raw,digest,e,result)+"SET CONSTRAINTS ALL IMMEDIATE; COMMIT;","RF01 approval canonical digest or branch/version lineage mismatch")
    post(owner,"delivery-custody-approve",approval,403,env(approval,aid))
    post(manager,"delivery-custody-approve",approval,payload=env(approval,aid))
    refused(f"UPDATE sales_delivery_recovery_approval SET consumed_at=now() WHERE branch_id='{branch}' AND approval_id='{aid}'","Recovery approval consumed without exact resolution")
    refused(f"""INSERT INTO sales_delivery_recovery_resolution(branch_id,resolution_id,approval_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,executor_id,created_at)
    VALUES('{branch}','{cmd['resolutionId']}','{aid}','{rid}','{sale}',3,{sv},'{driver_id}','{executor_id}',now())""","Recovery resolution requires exact current consumed approval")
    # Coherent 02400 resolution rows with deliberately wrong result, audit or outbox.
    src=cmd["resolutionId"];action="delivery-custody-resolve"
    raw=compact(cmd);e=compact(dict(branch=branch,executor=executor_id,command=cmd));digest=hashtext(raw)
    for mode,msg in (("outbox","RF01 exact resolution audit and outbox lineage required"),("audit","RF01 exact resolution audit and outbox lineage required"),("result","RF01 canonical result mismatch")):
        k=uid()
        result=compact(dict(resolutionId=src,saleId=sale,deliveryVersion=4,saleVersion=sv,state="Delivered" if mode=="result" else "Failed"))
        detail=compact(dict(resolutionId=src,reviewId=rid,recoveryApprovalId=aid,originalAssignee=driver_id,executor=executor_id,priorVersion=4 if mode=="audit" else 3))
        event=compact(dict(saleId=sale,state="Delivered" if mode=="outbox" else "Failed",resolutionId=src))
        rows=f"""
        UPDATE sales_delivery_recovery_approval SET consumed_at=now() WHERE branch_id='{branch}' AND approval_id='{aid}';
        INSERT INTO sales_delivery_recovery_resolution(branch_id,resolution_id,approval_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,executor_id,created_at)
        VALUES('{branch}','{src}','{aid}','{rid}','{sale}',3,{sv},'{driver_id}','{executor_id}',now());
        UPDATE sales_delivery SET state='Failed',version=version+1,reason='Supervised original suitable goods returned' WHERE branch_id='{branch}' AND sale_id='{sale}';
        INSERT INTO audit_entries("Id","ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation","OccurredAt") VALUES('{uid()}','{executor_id}','{branch}','sales','{action}','sales.delivery-custody-resolved','{sale}',{literal(detail)},'{src}',now());
        WITH seq AS (UPDATE branch_sequences SET last_sequence=last_sequence+1 WHERE branch_id='{branch}' RETURNING last_sequence)
        INSERT INTO outbox("Id","BranchId","Sequence","Type","Payload","OccurredAt") SELECT '{uid()}','{branch}',last_sequence,'sales.delivery-failed',{literal(event)},now() FROM seq;
        """
        refused("BEGIN;"+rows+tags(executor_id,action,src,sale,k,digest,result)+old_check(executor_id,action,src,sale)+proof(executor_id,action,src,sale,k,raw,digest,e,result)+"SET CONSTRAINTS ALL IMMEDIATE; COMMIT;",msg)
    fin=snapshot(financial);payload=env(cmd,cmd["resolutionId"])
    post(cashier,"delivery-custody-resolve",cmd,403,payload)
    post(executor,"delivery-custody-resolve",dict(cmd,evidenceDigest="D"*64),409)
    post(executor,"delivery-custody-resolve",dict(cmd,deliveryVersion=4),409)
    result=post(executor,"delivery-custody-resolve",cmd,payload=payload)["result"]
    assert result["state"]=="Failed" and result["deliveryVersion"]==4
    assert post(executor,"delivery-custody-resolve",cmd,payload=payload)["replayed"] and snapshot(financial)==fin
    assert db(f"SELECT platform_recovery_receipt('{branch}','{executor_id}','{src}','{sale}','{action}')")=="f"
    # Reusing actual committed audit/outbox identity in a new transaction cannot
    # create a fresh recovery token or advance the outbox sequence.
    refused(f"""INSERT INTO audit_entries("Id","ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation","OccurredAt")
      SELECT '{uid()}',"ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation",now() FROM audit_entries
      WHERE "BranchId"='{branch}' AND "Entity"='sales.delivery-custody-resolved' AND "Correlation"='{src}'""","RF01 orphan or prior-transaction recovery lineage")
    refused(f"""BEGIN; WITH seq AS (UPDATE branch_sequences SET last_sequence=last_sequence+1 WHERE branch_id='{branch}' RETURNING last_sequence)
      INSERT INTO outbox("Id","BranchId","Sequence","Type","Payload","OccurredAt") SELECT '{uid()}',o."BranchId",seq.last_sequence,o."Type",o."Payload",now()
      FROM outbox o CROSS JOIN seq WHERE o."BranchId"='{branch}' AND o."Type"='sales.delivery-failed' AND o."Payload"::jsonb->>'resolutionId'='{src}'; SET CONSTRAINTS ALL IMMEDIATE; COMMIT;""","RF01 orphan or prior-transaction recovery lineage")
    print("RF01 wrong observer and fully forged resolution result/audit/outbox rejected; prior-transaction committed audit/outbox reuse and sequence rollback PASS")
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

    assert db(f"SELECT count(*) FROM platform_recovery_proof WHERE branch_id='{branch}'")=="4"
    refused(f"DELETE FROM platform_recovery_proof WHERE branch_id='{branch}'","Recovery canonical proof immutable")
    print("RF01 complete same-tx 02400 identity forgery rejected by 02500 digest/result/version/branch/evidence/approval fences; orphan/prior-tx lineage refused and canonical proof immutable PASS")
