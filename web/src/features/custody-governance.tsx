import {useState} from 'react';
import {erp,uid,id,cents,money,version,type Row} from '../qualification-api';
import {useRead,Panel,Freshness,Loading,EmptyState,Table,Input,Pick,Btn,bounded,str,registerName,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';
import {humanStatus,shortCode} from '../ui/Humanize';

export function CustodyGovernance(c:Context){
 const [action,setAction]=useState<''|'opening-additional-funding'|'transfer'|'deposit'|'investigation'>('');
 const [selectedRow,setSelectedRow]=useState<Row|null>(null);
 const [evidence,setEvidence]=useState(''),[findings,setFindings]=useState(''),[amount,setAmount]=useState(''),[drawer,setDrawer]=useState(''),[cashier,setCashier]=useState('');
 const custodyQueue=useRead<Row[]>(c,'erp','closing-custody-review','approve-cash-operation',true,'sales');
 const registers=useRead<Row[]>(c,'erp','opening-registers','approve-cash-operation',false,'sales');
 const eligibleCashiers=useRead<Row[]>(c,'erp',drawer?'opening-eligible-cashiers?drawerId='+encodeURIComponent(drawer):'','approve-cash-operation',false,'sales');
 const drops=useRead<Row[]>(c,'erp','closing-drop-queue','approve-cash-operation',true,'sales');
 const funding=useRead<Row[]>(c,'erp','opening-additional-fundings','approve-cash-operation',true,'sales');

 function fundingForm(){
  setAction('opening-additional-funding');setSelectedRow(null);
  setAmount('');setEvidence('');setDrawer('');setCashier('');
 }
 function openCustodyAction(kind:'transfer'|'deposit'|'investigation',row:Row){
  setAction(kind);setSelectedRow(row);setEvidence('');setFindings('');
 }

 const cashierOptions=(eligibleCashiers.data??[]).filter(m=>m.cashierId!==c.actor);
 let amountOk=false;try{amountOk=cents(amount)>0;}catch{}
 const fundingReady=action==='opening-additional-funding'&&registers.current&&!registers.error&&eligibleCashiers.current&&!eligibleCashiers.error&&cashierOptions.some(m=>m.cashierId===cashier)&&!!drawer&&amountOk&&!!evidence.trim();

 function fundingCommand(){
  if(!fundingReady)throw Error('Verify eligible cashier, register and positive funding amount.');
  return {approvalId:uid(),drawerId:id(drawer),cashierId:id(cashier),amountCentavos:cents(amount),reason:bounded(evidence,160)};
 }

 if(!c.grant('sales','approve-cash-operation'))return null;
 return (
  <div className="thermal-stack">
   <Panel title="Opening funding authorizations">
    <p>Independent named authorization for future opening cash only. This does not open a shift or record physical receipt. Only the designated cashier may consume the original approval under an enabled opening policy.</p>
    <Freshness q={funding}/>
    <button type="button" className="secondary" disabled={c.busy} onClick={fundingForm}>Authorize additional opening funding</button>
    {funding.data?<Table rows={funding.data.map(r=>({...r,reference:shortCode(r.approvalId,'#'),status:r.consumedByShiftId?'Consumed by opening shift':'Available subject to server eligibility'}))} cols={[['reference','Authorization'],['amountCentavos','PHP',true],['reason','Reason'],['status','Status']]}/>:<Loading q={funding}/>}
   </Panel>

   <Panel title="Independent counted-shift custody review" subtitle="Verify next-shift transfers, closing treasury deposits, and discrepancy investigations bound to exact server custody and policy revisions.">
    <Freshness q={custodyQueue}/>
    <Freshness q={drops}/>
    {custodyQueue.current&&!custodyQueue.error&&custodyQueue.data?(
     custodyQueue.data.length?(
      <Table
       rows={custodyQueue.data.map(r=>{
        const variance=(typeof r.countedCentavos==='number'&&typeof r.expectedCentavos==='number')?r.countedCentavos-r.expectedCentavos:0;
        return {
         ...r,
         reference:shortCode(r.shiftId,'#'),
         registerText:typeof r.registerLabel==='string'&&r.registerLabel.trim()?r.registerLabel:shortCode(r.drawerId,'REG-'),
         modeLabel:humanStatus(r.mode),
         varianceCentavos:variance,
         dropSummary:`${money(r.acknowledgedDropCentavos)} / ${money(r.appliedDropCentavos)}${Number(r.unacknowledgedDropCount)>0?` (${str(r.unacknowledgedDropCount)} unack)`:''}`,
        };
       })}
       cols={[
        ['reference','Shift'],
        ['registerText','Register'],
        ['modeLabel','Closing mode'],
        ['countedCentavos','Counted (PHP)',true],
        ['varianceCentavos','Variance (PHP)',true],
        ['dropSummary','Ack / Applied drops'],
       ]}
       action={r=>(
        <div className="action-row">
         {r.mode==='NextShiftTransfer'&&Number(r.countedCentavos)>0&&!r.transferId&&(
          <button type="button" className="primary compact-btn" disabled={c.busy||Number(r.unacknowledgedDropCount)>0} onClick={()=>openCustodyAction('transfer',r)}>
           Verify transfer
          </button>
         )}
         {r.mode==='TreasuryDeposit'&&Number(r.acknowledgedDropCentavos)>0&&!r.depositId&&(
          <button type="button" className="primary compact-btn" disabled={c.busy||Number(r.unacknowledgedDropCount)>0} onClick={()=>openCustodyAction('deposit',r)}>
           Record deposit
          </button>
         )}
         {!!r.discrepancyPolicyRevisionId&&Number(r.countedCentavos)!==Number(r.expectedCentavos)&&(
          <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>openCustodyAction('investigation',r)}>
           Log investigation
          </button>
         )}
         {!!r.transferId&&<span className="pill status-delivered">Transfer verified</span>}
         {!!r.depositId&&<span className="pill status-delivered">Deposit recorded</span>}
        </div>
       )}
      />
     ):<EmptyState title="No independent counted shifts pending custody review" message="Shifts in Counted or Variance Authorization with an enabled closing disposition policy appear here."/>
    ):<Loading q={custodyQueue}/>}
   </Panel>

   <Dialog open={action==='opening-additional-funding'} onClose={()=>setAction('')} title="Authorize additional opening funding" variant="drawer-right">
    <div className="form-stack">
     {eligibleCashiers.error&&<p role="alert">{eligibleCashiers.error}</p>}
     <Pick label="Funding register" rows={(registers.data??[]).filter(r=>r.enabled===true)} field="drawerId" display={registerName} value={drawer} set={v=>{setDrawer(v);setCashier('');}}/>
     {drawer?(
      <Pick label="Eligible cashier" rows={cashierOptions} field="cashierId" display={r=>str(r.displayName)} value={cashier} set={setCashier}/>
     ):(
      <p className="muted">Select a funding register first to load eligible cashiers.</p>
     )}
     <Input label="Additional opening amount (PHP)" value={amount} set={setAmount}/>
     <Input label="Opening funding reason" value={evidence} set={setEvidence}/>
     <Btn disabled={c.busy||!fundingReady} onClick={()=>void c.run(()=>erp('opening-additional-funding',fundingCommand()),{title:'Record independent custody evidence',critical:true,confirmTitle:'Record this independent custody decision?',confirmBody:'Authorize funding for a future opening only. This neither repeats a physical movement nor closes or opens a shift.',confirmLabel:'Record custody decision',onSuccess:()=>setAction('')})}>Review custody decision</Btn>
    </div>
   </Dialog>

   <Dialog open={action==='transfer'&&!!selectedRow} onClose={()=>setAction('')} title="Verify next-shift cash transfer" subtitle="Binds verified transfer to exact shift count and closing policy revision" variant="drawer-right">
    {selectedRow&&(
     <div className="form-stack">
      <dl className="report-detail">
       <div><dt>Shift</dt><dd>{shortCode(selectedRow.shiftId,'#')}</dd></div>
       <div><dt>Register</dt><dd>{str(selectedRow.registerLabel)||shortCode(selectedRow.drawerId,'REG-')}</dd></div>
       <div><dt>Verified transfer amount</dt><dd className="mono-num"><strong>{money(selectedRow.countedCentavos)}</strong></dd></div>
      </dl>
      <Input label="Handover evidence reference" value={evidence} set={setEvidence} placeholder="e.g. Sealed pouch #04 verified at counter"/>
      <Btn disabled={c.busy||!evidence.trim()} onClick={()=>void c.run(()=>erp('verify-next-shift-transfer',{transferId:uid(),shiftId:id(selectedRow.shiftId),countVersion:version(selectedRow.countVersion),evidenceReference:bounded(evidence,160),policyRevisionId:id(selectedRow.policyRevisionId),expectedCountedCentavos:version(selectedRow.countedCentavos)}),{title:'Verify next-shift transfer',critical:true,confirmTitle:`Verify next-shift transfer of ${money(selectedRow.countedCentavos)}?`,confirmBody:'Certifies physical cash handover for the successor shift under the current NextShiftTransfer policy.',confirmLabel:'Verify transfer',onSuccess:()=>{setAction('');setSelectedRow(null);}})}>Verify transfer</Btn>
     </div>
    )}
   </Dialog>

   <Dialog open={action==='deposit'&&!!selectedRow} onClose={()=>setAction('')} title="Record closing treasury deposit" subtitle="Binds deposit reference to exact acknowledged shift drops" variant="drawer-right">
    {selectedRow&&(
     <div className="form-stack">
      <dl className="report-detail">
       <div><dt>Shift</dt><dd>{shortCode(selectedRow.shiftId,'#')}</dd></div>
       <div><dt>Acknowledged drops total</dt><dd className="mono-num"><strong>{money(selectedRow.acknowledgedDropCentavos)}</strong></dd></div>
      </dl>
      <Input label="Treasury / bank deposit reference" value={evidence} set={setEvidence} placeholder="e.g. Safe bag #12 / Deposit slip #8831"/>
      <Btn disabled={c.busy||!evidence.trim()} onClick={()=>void c.run(()=>erp('closing-treasury-deposit',{depositId:uid(),shiftId:id(selectedRow.shiftId),countVersion:version(selectedRow.countVersion),treasuryReference:bounded(evidence,160),policyRevisionId:id(selectedRow.policyRevisionId),expectedAcknowledgedDropCentavos:version(selectedRow.acknowledgedDropCentavos)}),{title:'Record closing treasury deposit',critical:true,confirmTitle:`Record treasury deposit of ${money(selectedRow.acknowledgedDropCentavos)}?`,confirmBody:'Records independent verification of all acknowledged drops for this shift closeout.',confirmLabel:'Record deposit',onSuccess:()=>{setAction('');setSelectedRow(null);}})}>Record deposit</Btn>
     </div>
    )}
   </Dialog>

   <Dialog open={action==='investigation'&&!!selectedRow} onClose={()=>setAction('')} title="Record cash discrepancy investigation" subtitle="Required for variances exceeding the branch discrepancy investigation threshold" variant="drawer-right">
    {selectedRow&&(
     <div className="form-stack">
      <dl className="report-detail">
       <div><dt>Shift</dt><dd>{shortCode(selectedRow.shiftId,'#')}</dd></div>
       <div><dt>Expected cash</dt><dd className="mono-num">{money(selectedRow.expectedCentavos)}</dd></div>
       <div><dt>Counted cash</dt><dd className="mono-num">{money(selectedRow.countedCentavos)}</dd></div>
       <div><dt>Variance</dt><dd className="mono-num"><strong>{money(Number(selectedRow.countedCentavos)-Number(selectedRow.expectedCentavos))}</strong></dd></div>
      </dl>
      <Input label="Root cause" value={evidence} set={setEvidence} placeholder="e.g. Unrecorded coin roll / miscounted change"/>
      <Input label="Investigation findings" value={findings} set={setFindings} placeholder="Independent count check and verification notes"/>
      <Btn disabled={c.busy||!evidence.trim()||!findings.trim()} onClick={()=>void c.run(()=>erp('discrepancy-investigation',{investigationId:uid(),shiftId:id(selectedRow.shiftId),countVersion:version(selectedRow.countVersion),rootCause:bounded(evidence,160),findings:bounded(findings,500),discrepancyPolicyRevisionId:id(selectedRow.discrepancyPolicyRevisionId)}),{title:'Record discrepancy investigation',critical:true,confirmTitle:'Record independent discrepancy investigation?',confirmBody:'Logs permanent investigation findings so shift variance approval can proceed.',confirmLabel:'Record investigation',onSuccess:()=>{setAction('');setSelectedRow(null);}})}>Record investigation</Btn>
     </div>
    )}
   </Dialog>
  </div>
 );
}
