import {useState} from 'react';
import {erp,uid,id,cents,money,type Row} from '../qualification-api';
import {iam,type Member} from '../iam';
import {useRead,Panel,Freshness,Loading,EmptyState,Table,Input,Pick,Btn,bounded,str,registerName,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';
import {shortCode} from '../ui/Humanize';

export function CustodyGovernance(c:Context){
 const shifts=useRead<Row[]>(c,'sales','close-queue','close-review',true);
 const registers=useRead<Row[]>(c,'erp','opening-registers','approve-cash-operation',false,'sales');
 const drops=useRead<Row[]>(c,'erp','closing-drop-queue','approve-cash-operation',true,'sales');
 const funding=useRead<Row[]>(c,'erp','opening-additional-fundings','approve-cash-operation',true,'sales');
 const [action,setAction]=useState(''),[evidence,setEvidence]=useState(''),[amount,setAmount]=useState(''),[drawer,setDrawer]=useState(''),[cashier,setCashier]=useState(''),[members,setMembers]=useState<Member[]|null>(null),[directoryError,setDirectoryError]=useState('');
 async function fundingForm(){setAction('opening-additional-funding');setMembers(null);setDirectoryError('');setAmount('');setEvidence('');setDrawer('');setCashier('');try{if(c.grant('iam','admin'))setMembers((await iam.admin(c.branch)).members.filter(m=>m.actorId!==c.actor));else setDirectoryError('Named staff directory access is required to authorize future opening funding. Ask a branch administrator.');}catch{setDirectoryError('Staff discovery unavailable. Refresh authorized access before continuing.');}}
 let amountOk=false;try{amountOk=cents(amount)>0;}catch{}
 const fundingReady=action==='opening-additional-funding'&&registers.current&&!registers.error&&!!members?.some(m=>m.actorId===cashier&&m.actorId!==c.actor)&&!!drawer&&amountOk&&!!evidence.trim();
 function command(){
  if(!fundingReady)throw Error('Verify named staff, register and positive funding amount.');
  return {approvalId:uid(),drawerId:id(drawer),cashierId:id(cashier),amountCentavos:cents(amount),reason:bounded(evidence,160)};
 }
 if(!c.grant('sales','approve-cash-operation'))return null;
 return <div className="thermal-stack"><Panel title="Opening funding authorizations"><p>Independent named authorization for future opening cash only. This does not open a shift or record physical receipt. Only the designated cashier may consume the original approval under an enabled opening policy.</p><Freshness q={funding}/><button type="button" className="secondary" disabled={c.busy} onClick={()=>void fundingForm()}>Authorize additional opening funding</button>{funding.data?<Table rows={funding.data.map(r=>({...r,reference:shortCode(r.approvalId,'#'),status:r.consumedByShiftId?'Consumed by opening shift':'Available subject to server eligibility'}))} cols={[["reference","Authorization"],["amountCentavos","PHP",true],["reason","Reason"],["status","Status"]]}/>:<Loading q={funding}/>}</Panel>
 <Panel title="Independent counted-shift custody review"><p>Submitted counts are read-only. The closing queue does not identify the register and responsible cashier together. Transfer verification, deposit verification and discrepancy investigation are paused until the matching policy and original custody can be checked. Do not move cash again.</p>
 <Freshness q={shifts}/><Freshness q={drops}/>
 {!shifts.allowed?<p>Independent submitted-count read access is required.</p>:shifts.current&&!shifts.error&&shifts.data?shifts.data.length?
 <Table rows={shifts.data.map(r=>({...r,reference:shortCode(r.shiftId,'#'),
 receipts:drops.current&&!drops.error&&drops.data?drops.data.filter(d=>d.shiftId===r.shiftId&&d.countVersion===r.countVersion&&d.acknowledged===true)
 .map(d=>shortCode(d.operationId,'#')+' · '+money(d.amountCentavos)).join(', ')||'None acknowledged':'Unavailable'}))}
 cols={[["reference","Shift"],["actualCentavos","Submitted count (PHP)",true],["varianceCentavos","Difference (PHP)",true],["receipts","Individual acknowledged drops"]]}/>:
 <EmptyState title="No independent submitted counts" message="Open-shift expected balances are never exposed by this workspace."/>:<Loading q={shifts}/>}
 <p>Individual drops are separate from the submitted count. The verified treasury amount is unavailable.</p>
 </Panel><Dialog open={!!action} onClose={()=>setAction('')} title="Authorize additional opening funding" variant="drawer-right"><div className="form-stack">
 {directoryError&&<p role="alert">{directoryError}</p>}<Pick label="Funding cashier" rows={members??[]} field="actorId" display={r=>str(r.displayName)+' (@'+str(r.username)+')'} value={cashier} set={setCashier}/><Pick label="Funding register" rows={(registers.data??[]).filter(r=>r.enabled===true)} field="drawerId" display={registerName} value={drawer} set={setDrawer}/><Input label="Additional opening amount (PHP)" value={amount} set={setAmount}/>
 <Input label="Opening funding reason" value={evidence} set={setEvidence}/>
 <Btn disabled={c.busy||!fundingReady} onClick={()=>void c.run(()=>erp('opening-additional-funding',command()),{title:'Record independent custody evidence',critical:true,confirmTitle:'Record this independent custody decision?',confirmBody:'Authorize funding for a future opening only. This neither repeats a physical movement nor closes or opens a shift.',confirmLabel:'Record custody decision',onSuccess:()=>setAction('')})}>Review custody decision</Btn>
 </div></Dialog></div>;
}
