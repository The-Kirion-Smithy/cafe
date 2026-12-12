import {useState} from 'react';
import {sales,uid,id,version,cents,money,type Row,type Operation} from '../qualification-api';
import {useRead,Panel,Freshness,Loading,EmptyState,Table,Pick,Input,Btn,bounded,str,manilaDate,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';
import {shortCode} from '../ui/Humanize';

// These two contracts require request.SourceId == command.ReviewId. Do not use
// the generic sales() builder, which deliberately creates an unrelated source.
export function evidenceReview(path:'drawer-recovery-review'|'delivery-custody-review',command:Row):Operation{
 return {module:'sales',path,method:'POST',body:{request:{sourceId:id(command.reviewId),key:uid()},command}};
}
const observations=[['Unknown','Outcome unknown'],['NoEffect','No physical effect'],['Applied','Original effect occurred'],['Discrepancy','Observed difference']];
const kind=(v:unknown)=>v==='Drawer'?'Drawer movement':v==='Exchange'?'Payment or refund exchange':v==='Mixed'?'Mixed-payment reversal':'Unknown intent';
export function RecoveryReviews(c:Context){
 const physical=useRead<Row[]>(c,'sales','physical-recovery','physical-recovery-review',true);
 const deliveries=useRead<Row[]>(c,'sales','deliveries','delivery.read',true),drivers=useRead<Row[]>(c,'sales','delivery-assignees','delivery-assign',true);
 const [selected,setSelected]=useState<Row|null>(null),[mode,setMode]=useState<'physical'|'drawer'|'delivery'>('physical');
 const [observation,setObservation]=useState('Unknown'),[amount,setAmount]=useState(''),[direction,setDirection]=useState(''),[observedAt,setObservedAt]=useState(''),[evidence,setEvidence]=useState(''),[why,setWhy]=useState('');
 const drawerPath=selected&&mode==='drawer'&&Number.isSafeInteger(selected.shiftVersion)?'drawer-recovery-intent/'+encodeURIComponent(str(selected.shiftId))+'/'+encodeURIComponent(str(selected.intentId))+'?expectedVersion='+str(selected.shiftVersion):'';
 const intent=useRead<Row>(c,'sales',drawerPath,'drawer-recovery-review');
 const currentPhysical=selected?(physical.data??[]).find(r=>r.intentId===selected.intentId&&r.shiftId===selected.shiftId&&r.shiftVersion===selected.shiftVersion):null;
 const currentDelivery=selected?(deliveries.data??[]).find(r=>r.saleId===selected.saleId&&r.version===selected.version&&r.saleVersion===selected.saleVersion&&r.assigneeId===selected.assigneeId):null;
 const deliveryReady=deliveries.current&&!deliveries.error&&drivers.current&&!drivers.error;
 const candidates=deliveryReady?(deliveries.data??[]).filter(r=>r.state==='Dispatched'&&r.saleState==='Ready'&&r.assigneeId&&r.assigneeId!==c.actor&&!(drivers.data??[]).some(d=>d.actorId===r.assigneeId)):[];
 function choose(row:Row,next:typeof mode){setSelected(row);setMode(next);setObservation('Unknown');setAmount('');setDirection('');setObservedAt('');setEvidence('');setWhy('');}
 const ready=mode==='delivery'?deliveryReady&&!!currentDelivery&&candidates.some(r=>r.saleId===currentDelivery.saleId):physical.current&&!physical.error&&!!currentPhysical&&(mode!=='drawer'||intent.current&&!intent.error&&!!intent.data);
 const hasAmount=observation==='Applied'||observation==='Discrepancy';
 let observedAmount:number|null=null;try{if(hasAmount&&amount.trim())observedAmount=cents(amount);}catch{/* Invalid input stays blocked. */}
 const exactAmount=mode==='drawer'?intent.data?.amountCentavos:currentPhysical?.expectedCashCentavos;
 const exactEffect=observation!=='Applied'||observedAmount===exactAmount&&(mode!=='drawer'||direction===intent.data?.direction);
 const canSubmit=ready&&!!evidence.trim()&&!!why.trim()&&(!hasAmount||observedAmount!==null)&&exactEffect;
 const permission=mode==='drawer'?'drawer-recovery-review':mode==='delivery'?'delivery-custody-review':'physical-recovery-review';
 function command(){
  if(!selected||!ready)throw Error('Source custody changed or could not be verified. Refresh and review again.');
  const common={observation,evidenceReference:bounded(evidence,160),reason:bounded(why,500)};
  if(mode==='delivery')return evidenceReview('delivery-custody-review',{...common,reviewId:uid(),saleId:id(selected.saleId),deliveryVersion:version(selected.version),saleVersion:version(selected.saleVersion),originalAssigneeId:id(selected.assigneeId)});
  const value=observation==='Unknown'?null:observation==='NoEffect'?0:cents(amount);
  if(mode==='physical')return sales('physical-recovery-review',{...common,shiftId:id(selected.shiftId),shiftVersion:version(selected.shiftVersion),intentId:id(selected.intentId),kind:str(selected.kind),observedCashCentavos:value});
  const source=intent.data!;if(source.operationId!==selected.intentId||source.shiftId!==selected.shiftId||source.shiftVersion!==selected.shiftVersion)throw Error('Original drawer intent changed. Reload before recording evidence.');
  const time=hasAmount&&observedAt?new Date(observedAt+'+08:00'):null;if(time&&!Number.isFinite(time.getTime()))throw Error('Enter a valid observed Manila time.');
  return evidenceReview('drawer-recovery-review',{...common,reviewId:uid(),operationId:id(source.operationId),shiftId:id(source.shiftId),expectedShiftVersion:version(source.shiftVersion),intentDigest:str(source.intentDigest),observedDirection:hasAmount?(direction||null):null,observedCentavos:value,observedEffectAt:time?.toISOString()??null});
 }
 return <div className="thermal-stack">
  {(c.grant('sales','delivery-custody-approve')||c.grant('sales','delivery-custody-resolve'))&&<p role="status">Delivery recovery approval and resolution are unavailable in this workspace. Ask the system owner for a supported shared review and approval journey. Do not repeat the delivery or substitute an ordinary failure action.</p>}
  <Panel title="Pending physical recovery"><p>Independent evidence only. These reviews never complete a payment, move cash, post a journal, cancel an intent or release custody.</p><Freshness q={physical}/>
   {!physical.allowed?<p>Physical recovery read/review access is required to discover original pending intents.</p>:physical.data?(physical.data.length?<Table rows={physical.data.map(r=>({...r,reference:shortCode(r.intentId,'#'),kindLabel:kind(r.kind)}))} cols={[["reference","Intent"],["kindLabel","Original work"],["expectedCashCentavos","Original amount (PHP)",true]]} action={r=><div className="action-row"><button type="button" className="secondary" disabled={c.busy||!physical.current||!!physical.error} onClick={()=>choose(r,'physical')}>Review physical evidence</button>{r.kind==='Drawer'&&c.grant('sales','drawer-recovery-review')&&<button type="button" className="secondary" disabled={c.busy||!physical.current||!!physical.error} onClick={()=>choose(r,'drawer')}>Review exact drawer effect</button>}</div>}/>:<EmptyState title="No independent physical reviews waiting" message="Only current open-shift intents belonging to another operator are returned."/>):<Loading q={physical}/>}
  </Panel>
  {c.grant('sales','delivery-custody-review')&&<Panel title="Dispatched custody observations"><p>Review original goods only after the assigned driver's delivery eligibility is removed. Recorded observations do not approve or release custody; separate independent approval and resolution are required.</p><Freshness q={deliveries}/><Freshness q={drivers}/>
   {!deliveries.allowed||!drivers.allowed?<p>Delivery read and assignment read access are required to discover dispatched custody and current eligible drivers.</p>:!deliveryReady?<p role="status">Refresh delivery and driver eligibility records before reviewing custody.</p>:candidates.length?<Table rows={candidates.map(r=>({...r,reference:shortCode(r.saleId,'#')}))} cols={[["reference","Order"]]} action={r=><button type="button" className="secondary" disabled={c.busy} onClick={()=>choose(r,'delivery')}>Review original delivery custody</button>}/>:<EmptyState title="No revoked-driver dispatches available for review" message="The server rechecks original versions, paid order, open shift, actor independence and driver eligibility on submission."/>}
  </Panel>}
  <Dialog open={!!selected} onClose={()=>setSelected(null)} title={mode==='drawer'?'Independent drawer effect review':mode==='delivery'?'Original delivery custody review':'Physical recovery evidence'} variant="drawer-right">
   <div className="form-stack"><p>Review {shortCode(mode==='delivery'?selected?.saleId:selected?.intentId,'#')}</p><p>Record what you independently verified. An unknown or disputed effect must remain unresolved. Do not perform the original physical action again.</p>
    {mode==='drawer'&&<><Freshness q={intent}/>{intent.data&&<p>Original {intent.data.direction==='In'?'cash in':'cash out'} · {money(intent.data.amountCentavos)}. The original intent digest is bound by the server.</p>}</>}
    <label>Observed outcome<select aria-label="Observed outcome" value={observation} onChange={e=>{setObservation(e.target.value);setAmount('');setDirection('');setObservedAt('');}}>{(mode==='delivery'?[['Unknown','Custody unknown'],['Disputed','Custody disputed'],['ReturnedOriginalSuitable','Original goods returned and suitable']]:observations).map(([v,label])=><option key={v} value={v}>{label}</option>)}</select></label>
    {mode!=='delivery'&&hasAmount&&<Input label="Independently observed amount (PHP)" value={amount} set={setAmount} inputMode="decimal"/>}
    {mode==='drawer'&&hasAmount&&<><label>Observed direction<select aria-label="Observed direction" value={direction} onChange={e=>setDirection(e.target.value)}><option value="">Unknown direction</option><option value="In">Cash in</option><option value="Out">Cash out</option></select></label><Input label="Observed effect time (Manila, optional)" value={observedAt} set={setObservedAt} type="datetime-local"/></>}
    {observation==='Applied'&&!exactEffect&&<p role="status">To record the original effect, independently enter its exact amount{mode==='drawer'?' and direction':''}. Choose Observed difference if the evidence differs.</p>}
    {mode!=='delivery'&&currentPhysical&&Array.isArray(currentPhysical.reviews)&&currentPhysical.reviews.length>0&&<section aria-label="Earlier physical observations"><h3>Earlier physical observations</h3>{(currentPhysical.reviews as Row[]).map((r,i)=>{const e=r.evidence as Row;return <p key={i}>{manilaDate(r.reviewedAt)} · {observations.find(([v])=>v===e?.observation)?.[1]??'Observation unavailable'} · {str(e?.evidence)} · {str(e?.reason)}</p>;})}</section>}
    <p>An independent evidence reference and reason are required.</p>
    <Input label="Independent evidence reference" value={evidence} set={setEvidence}/><Input label="Recovery review reason" value={why} set={setWhy}/>
    <details className="audit-disclosure" style={{overflowWrap:'anywhere'}}><summary>Technical audit details</summary><p>Source: {str(mode==='delivery'?selected?.saleId:selected?.intentId)} · Shift: {str(selected?.shiftId)} · Source version: {str(mode==='delivery'?selected?.version:selected?.shiftVersion)}{mode==='delivery'?' · Order version: '+str(selected?.saleVersion)+' · Original driver: '+str(selected?.assigneeId):''}</p>{mode==='drawer'&&intent.data&&<p>Original intent digest: {str(intent.data.intentDigest)} · Original operator: {str(intent.data.originalActorId)} · Terminal: {str(intent.data.terminalId)} · Custody epoch: {str(intent.data.custodyEpoch)}</p>}</details>
    {!ready&&<p role="status">Source records are stale, missing or changed. Refresh and select the original record again.</p>}
    {c.busy&&<p role="status">Close this drawer to review or recheck the retained request before submitting another observation.</p>}
    <Btn disabled={c.busy||!canSubmit||!c.grant('sales',permission)} onClick={()=>void c.run(command,{title:'Record independent recovery evidence',critical:true,confirmTitle:'Record this independent observation?',confirmBody:'Records immutable evidence only. Custody remains pending. This does not authorize cash movement, completion, payout, approval or release.',confirmLabel:'Record observation',onSuccess:()=>setSelected(null)})}>Review observation</Btn>
   </div>
  </Dialog>
 </div>;
}
