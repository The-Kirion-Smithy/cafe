"""Executable synthetic HTTP oracle for Dispatch 09. Called by W04's named HTTPS
qualification harness after provisioning the paired cashier/manager, approved
posting maps, register and stock; never a production payment provider.
The clients must be real authenticated HTTP clients and db must query the same
disposable qualification database. No mocked mutation responses.
"""
from uuid import UUID, uuid4

def uid():
    return str(uuid4())

def finance_oracle(cashier, manager, db, branch, actor, drawer, terminal, variant, revision, business_date):
    branch, actor, drawer, terminal, variant, revision = map(lambda v: str(UUID(str(v))), (branch, actor, drawer, terminal, variant, revision))
    q = "/api/v1/qualification/branches/" + branch
    def env(command):
        return {"request":{"sourceId":uid(),"key":uid()},"command":command}
    def post(client, action, command, expect=200, envelope=None):
        result=client.call(q+"/sales/"+action,"POST",envelope or env(command),expect=expect)
        return result
    def shift():
        return cashier.call(q+"/sales/current-shift")
    def custody():
        row=shift()
        return {k:row[k] for k in ("shiftId","terminalId","epoch","version")}
    def order(sale):
        return next(x for x in cashier.call(q+"/sales/orders") if x["saleId"]==sale)
    def scalar(sql):
        return db(sql)
    shift_id=uid()
    post(cashier,"open",{"shiftId":shift_id,"drawerId":drawer,"terminalId":terminal,"openingCentavos":10000})
    for action in ("mixed-reversal-intent","mixed-reversal-complete"):
        post(cashier,action,{"custody":custody(),"reversal":None},expect=400)
    expense, approval = uid(), uid()
    reason="Synthetic approved supplies"
    post(manager,"approve-cash-operation",{"shiftId":shift_id,"shiftVersion":custody()["version"],"operationId":expense,"kind":"Expense","amountCentavos":250,"approvalId":approval,"reason":reason})
    post(cashier,"drawer-operation-intent",{"custody":custody(),"operationId":expense,"kind":"Expense","amountCentavos":250,"approvalId":approval,"reason":reason})
    finish={"custody":custody(),"operationId":expense}
    envelope=env(finish)
    # Lock only the synthetic fixture period; prove failure does not seal custody.
    scalar(f"UPDATE erp_period SET locked=true WHERE branch_id='{branch}'")
    try:
        post(cashier,"drawer-operation-complete",finish,expect=409,envelope=envelope)
        assert scalar(f"SELECT state FROM sales_drawer_operation WHERE branch_id='{branch}' AND operation_id='{expense}'")=="Pending"
        assert scalar(f"SELECT count(*) FROM sales_cash_movement WHERE branch_id='{branch}' AND source_id='{expense}'")=="0"
        assert scalar(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{expense}'")=="0"
        post(cashier,"count",{"custody":custody(),"actualCentavos":9750},expect=409)
    finally:
        scalar(f"UPDATE erp_period SET locked=false WHERE branch_id='{branch}'")
    out=post(cashier,"drawer-operation-complete",finish,envelope=envelope)
    assert out["result"]["state"]=="Applied" and out["result"]["journalId"]
    assert post(cashier,"drawer-operation-complete",finish,envelope=envelope)["replayed"]
    assert scalar(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{expense}' AND posting_type='cash_expense'")=="1"
    def refund(sale, cash_amount, clearing_amount, original_cash, original_clearing):
        lines=[]
        for tender,amount,is_cash in [(original_cash,cash_amount,True),(original_clearing,clearing_amount,False)]:
            if not amount:
                continue
            journal=scalar(f"SELECT journal_id FROM erp_journal WHERE branch_id='{branch}' AND source_event_id='{tender}'")
            lines.append({"tenderId":tender,"originalJournalId":journal,"amountCentavos":amount,"evidenceId":uid(),"cashExchangeId":uid() if is_cash else None,"externalReference":None if is_cash else "SYNTHETIC-REFUND-"+uid()})
        cmd={"sourceId":uid(),"saleId":sale,"expectedSaleVersion":order(sale)["version"],"approvalId":uid(),"lines":lines,"reason":"Synthetic pre-prep abandonment","businessDate":business_date}
        manager.call(q+"/erp/approve-mixed-reversal","POST",{"key":uid(),"command":{"sourceId":uid(),"requesterId":actor,"command":cmd}})
        post(cashier,"mixed-reversal-intent",{"custody":custody(),"reversal":dict(cmd,reason="Changed approved reason")},expect=403)
        post(cashier,"mixed-reversal-intent",{"custody":custody(),"reversal":cmd})
        finish={"custody":custody(),"reversal":cmd}
        envelope=env(finish)
        scalar(f"UPDATE erp_period SET locked=true WHERE branch_id='{branch}'")
        try:
            post(cashier,"mixed-reversal-complete",finish,expect=409,envelope=envelope)
            assert scalar(f"SELECT state FROM sales_mixed_intent WHERE branch_id='{branch}' AND approval_id='{cmd['approvalId']}'")=="Pending"
            assert scalar(f"SELECT count(*) FROM sales_tender_reversal_evidence WHERE branch_id='{branch}' AND sale_id='{sale}'")=="0"
            assert scalar(f"SELECT state FROM erp_reservation_order WHERE branch_id='{branch}' AND order_id='{sale}'")=="reserved"
        finally:
            scalar(f"UPDATE erp_period SET locked=false WHERE branch_id='{branch}'")
        out=post(cashier,"mixed-reversal-complete",finish,envelope=envelope)["result"]
        assert out["state"]=="Applied" and out["cashCentavos"]==cash_amount and out["clearingCentavos"]==clearing_amount
        assert len(out["journalIds"])==len(lines)
        for line in lines:
            original=line["originalJournalId"]
            assert scalar(f"SELECT count(*) FROM erp_journal WHERE branch_id='{branch}' AND reversal_of='{original}'")=="1"
        assert post(cashier,"mixed-reversal-complete",finish,envelope=envelope)["replayed"]
        assert scalar(f"SELECT state FROM sales_order WHERE branch_id='{branch}' AND sale_id='{sale}'")=="Voided"
        assert scalar(f"SELECT state FROM erp_reservation_order WHERE branch_id='{branch}' AND order_id='{sale}'")=="released"
        assert scalar(f"SELECT count(*) FROM sales_tender_reversal_evidence WHERE branch_id='{branch}' AND sale_id='{sale}'")==str(len(lines))
        assert scalar(f"SELECT count(*) FROM sales_exchange WHERE branch_id='{branch}' AND sale_id='{sale}' AND kind='Refund'")==str(1 if cash_amount else 0)
    for full in (True,False):
        sale,tender=uid(),uid()
        result=post(cashier,"confirm-cart",{"custody":custody(),"saleId":sale,"lines":[{"variantId":variant,"revision":revision,"quantity":2}]})["result"]
        total=result["totalCentavos"]
        assert total>1
        clearing_amount=total//2
        post(cashier,"evidence-submit",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"tenderId":tender,"channel":"GCASH","evidenceReference":"SYNTHETIC-"+uid(),"amountCentavos":clearing_amount})
        post(manager,"evidence-resolve",{"saleId":sale,"saleVersion":order(sale)["version"],"tenderId":tender,"confirm":True,"reason":"Verified synthetic evidence"})
        cash_amount=total-clearing_amount if full else 0
        original_cash=uid()
        if full:
            post(cashier,"cash-intent",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":original_cash,"receivedCentavos":cash_amount})
            post(cashier,"cash-complete",{"custody":custody(),"saleId":sale,"saleVersion":order(sale)["version"],"exchangeId":original_cash})
        refund(sale,cash_amount,clearing_amount,original_cash,tender)
    post(cashier,"count",{"custody":custody(),"actualCentavos":9750})
    review=manager.call(q+"/sales/close-review/"+shift_id)
    assert review["expectedCentavos"]==9750 and review["actualCentavos"]==9750 and review["varianceCentavos"]==0
    post(cashier,"close",{"custody":custody(),"approvalId":None,"reason":""})
    assert scalar(f"SELECT state FROM sales_shift WHERE branch_id='{branch}' AND shift_id='{shift_id}'")=="Closed"
    print("Dispatch 09 named HTTP expense, mixed full reversal, partial clearing abandonment, replay and blind close PASS")
