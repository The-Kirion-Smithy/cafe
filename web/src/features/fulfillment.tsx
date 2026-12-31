import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useOperationalRecovery} from '../operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {has,reason,ApiError,iam,request,change,withSessionLock,type Admin,type Effective} from '../iam';
import {read,execute,sales,erp,register,uid,id,version,cents,quantity,money,businessPath,type Operation,type Row,type Receipt} from '../qualification-api';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {Dialog} from '../ui/Dialog';
import {ExportBar} from '../ui/ExportBar';
import {AuditDisclosure,CheckCard} from '../ui/FormControls';
import {ShiftCloseThermalPanel} from '../ui/PrintControls';
import {humanActionName,humanStatus,shortCode} from '../ui/Humanize';
import { useRead, useErpPages, rowId, Panel, Freshness, Table, Loading, Pick, str, Input, Btn, useModifierSelection, MoreRecords, ModifierFields, bounded, manilaDate } from '../qualification-shared';
import type { Context } from '../qualification-shared';
import { MerchantSettlementAndGovernancePanel } from './owner';
import { PopUpStallsPanel } from './popup-stalls';


function manilaInput(v:unknown){if(typeof v!=='string'||!Number.isFinite(Date.parse(v)))return '';return new Date(Date.parse(v)+8*3600000).toISOString().slice(0,16);}

function bookingDate(v:string){if(!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(v)||!Number.isFinite(Date.parse(v+'+08:00')))throw Error('Choose a valid Asia/Manila date and time.');return v+':00+08:00';}

function whole(v:string,max:number){if(!/^\d{1,5}$/.test(v)||Number(v)<1||Number(v)>max)throw Error('Enter a whole number from 1 to '+max+'.');return Number(v);}

function BookingDepositsPanel(c:Context){
 const bookings=useRead<Row[]>(c,'sales','bookings','booking.read',true);
 const conversions=useErpPages(c,'booking-conversions','booking.read',rowId('bookingId'),false,'sales');
 const deposits=useRead<Row[]>(c,'erp','booking-deposits?limit=50&offset=0','booking.read',true,'sales');
 const [bookingId,setBookingId]=useState(''),[amount,setAmount]=useState(''),[method,setMethod]=useState('BANK_TRANSFER'),[evidence,setEvidence]=useState(''),[day,setDay]=useState(()=>new Date().toISOString().slice(0,10));
 const [refundDep,setRefundDep]=useState(''),[refundRef,setRefundRef]=useState(''),[refundWhy,setRefundWhy]=useState('');
 const selectedRefund=deposits.data?.find(d=>d.depositId===refundDep);
 if(!c.grant('sales','booking.read'))return null;
 return <Panel title="Booking deposits (liability, application and refund)"><p>Deposits post to the unearned-deposit liability account until applied to a converted booking sale or refunded after cancellation.</p><Freshness q={deposits}/>{deposits.data?<Table rows={deposits.data.map(r=>({...r,bookingCode:shortCode(r.bookingId),methodLabel:humanActionName(r.method),stateLabel:humanStatus(r.state),appliedCode:r.appliedSaleId?shortCode(r.appliedSaleId):'—',journalCode:r.journalId?shortCode(r.journalId):'—'}))} cols={[['bookingCode','Booking'],['amountCentavos','Deposit',true],['methodLabel','Method'],['evidenceReference','Reference'],['stateLabel','Status'],['appliedCode','Applied sale'],['journalCode','Journal ref']]} action={r=>{if(r.state!=='HeldLiability')return null;const conv=conversions.data?.find(x=>x.bookingId===r.bookingId);const bk=bookings.data?.find(b=>b.bookingId===r.bookingId);return <div className="form-stack">{conv&&c.grant('sales','confirm-cart')&&c.grant('erp','settle_document')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>c.run(()=>erp('booking-deposit-apply',{dispositionId:uid(),depositId:id(r.depositId),bookingId:id(r.bookingId),saleId:id(conv.saleId),expectedSaleVersion:version(conv.saleVersion)}))}>Apply to converted sale</button>}{bk?.state==='Cancelled'&&c.grant('erp','approve_finance')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setRefundDep(id(r.depositId))}>Refund deposit</button>}</div>;}}/>:<Loading q={deposits}/>}
 {c.grant('sales','booking-reserve')&&c.grant('erp','settle_document')&&<div className="form-stack"><h3>Record booking deposit</h3><Pick label="Reserved booking" rows={(bookings.data??[]).filter(r=>r.state==='Reserved')} field="bookingId" display={r=>str(r.customerName)+' · '+str(r.startsAt)} value={bookingId} set={setBookingId}/><Input label="Deposit amount (PHP)" value={amount} set={setAmount}/><Input label="Payment method" value={method} set={setMethod}/><Input label="Evidence reference" value={evidence} set={setEvidence}/><Input label="Business date" type="date" value={day} set={setDay}/><Btn disabled={c.busy||!bookingId||!amount.trim()||!method.trim()||!evidence.trim()||!day} onClick={()=>void c.run(()=>erp('booking-deposit-record',{depositId:uid(),bookingId:id(bookingId),amountCentavos:cents(amount),method:method.trim(),evidenceReference:evidence.trim(),businessDate:day}),{title:'Record booking deposit liability',critical:true,confirmTitle:`Record deposit liability of ${amount} PHP?`,confirmBody:'Deposits post to the unearned-deposit liability account until applied or refunded.',confirmLabel:'Record deposit',onSuccess:()=>{setAmount('');setEvidence('');}})}>Record deposit liability</Btn></div>}
 {selectedRefund&&c.grant('erp','approve_finance')&&<div className="form-stack"><h3>Approve cancelled booking deposit refund · {money(selectedRefund.amountCentavos)}</h3><Input label="Refund evidence reference" value={refundRef} set={setRefundRef}/><Input label="Refund reason" value={refundWhy} set={setRefundWhy}/><Btn disabled={c.busy||!refundRef.trim()||!refundWhy.trim()||!day} onClick={()=>void c.run(()=>erp('booking-deposit-refund',{dispositionId:uid(),depositId:id(selectedRefund.depositId),bookingId:id(selectedRefund.bookingId),businessDate:day,evidenceReference:refundRef.trim(),reason:refundWhy.trim()}),{title:'Approve deposit refund',critical:true,confirmTitle:`Refund ${money(selectedRefund.amountCentavos)} deposit?`,confirmBody:'Debits the unearned deposit liability and records cash or bank refund.',confirmLabel:'Approve refund',onSuccess:()=>{setRefundDep('');setRefundRef('');setRefundWhy('');}})}>Approve & post deposit refund</Btn></div>}</Panel>;
}


function BookingStockCommitments(c:Context){
 const bookings=useRead<Row[]>(c,'sales','bookings','booking.read',true),menu=useRead<Row[]>(c,'sales','menu','menu.read',true);

 const commitments=useErpPages(c,'booking-stock','booking.read',rowId('commitmentId'),true,'sales');
 const conversions=useErpPages(c,'booking-conversions','booking.read',rowId('bookingId'),true,'sales');
 const shift=useRead<Row|null>(c,'sales','current-shift','shift.read',true);
 const [bookingId,setBookingId]=useState(''),[variantId,setVariantId]=useState(''),[count,setCount]=useState('1'),[reasonText,setReason]=useState('');

 const modifierSelection=useModifierSelection(c,variantId);
 const booking=bookings.data?.find(r=>r.bookingId===bookingId),variant=menu.data?.find(r=>r.variantId===variantId);
 const active=commitments.data?.find(r=>r.bookingId===bookingId&&r.released===false);

 return <Panel title="Booking inventory commitments"><p>Reserve physical stock atomically against a confirmed booking using its published recipe and price snapshot. Stock reserves cleanly without creating a sale until conversion.</p><Freshness q={bookings}/><Freshness q={commitments}/><MoreRecords label="Booking stock promises" q={commitments} busy={c.busy}/><MoreRecords label="Booking sale links" q={conversions} busy={c.busy}/><div className="form-stack"><Pick label="Booking to reserve stock for" rows={(bookings.data??[]).filter(r=>r.state==='Reserved')} field="bookingId" display={r=>str(r.customerName)+' · '+str(r.startsAt)+' · '+shortCode(r.bookingId)} value={bookingId} set={setBookingId}/><Pick label="Booking sellable product" rows={menu.data??[]} field="variantId" display={r=>str(r.description)+' · '+money(r.unitCentavos)} value={variantId} set={setVariantId}/>{variantId&&<ModifierFields selection={modifierSelection}/>}<Input label="Booking product quantity" value={count} set={setCount}/><Btn disabled={c.busy||!booking||!variant||!!active||!c.grant('sales','booking-reserve')} onClick={()=>c.run(()=>{const amount=Number(count);if(!Number.isInteger(amount)||amount<1||amount>10000)throw Error('Enter an integer quantity from 1 to 10000 supported by the published recipe.');const selected=modifierSelection.selected();return erp('booking-stock',{bookingId:id(booking?.bookingId),expectedBookingVersion:version(booking?.version),commitmentId:uid(),variantId:id(variant?.variantId),revisionId:id(variant?.revisionId),quantity:amount,...(selected.modifierRevisionId?{modifierRevisionId:selected.modifierRevisionId,modifiers:selected.modifiers}:{})});})}>Reserve booking inventory</Btn><Input label="Booking stock release reason" value={reasonText} set={setReason}/><Btn disabled={c.busy||!active||!booking||!reasonText.trim()||!c.grant('sales','booking-revise')} onClick={()=>c.run(()=>erp('release-booking-stock',{bookingId:id(booking?.bookingId),expectedBookingVersion:version(booking?.version),reason:bounded(reasonText,500)}))}>Release booking inventory</Btn>{active&&<Btn disabled={c.busy||!booking||shift.data?.state!=='Open'||!shift.current||!c.grant('sales','confirm-cart')||!c.grant('sales','booking-revise')||conversions.data?.some(x=>x.bookingId===bookingId)} onClick={()=>c.run(()=>{const sh=shift.current?shift.data:null;if(!sh||!booking||!active)throw Error('Refresh booking and current shift before conversion.');return erp('booking-convert',{bookingId:id(booking.bookingId),expectedBookingVersion:version(booking.version),commitmentId:id(active.commitmentId),custody:{shiftId:id(sh.shiftId),terminalId:id(sh.terminalId),epoch:version(sh.epoch),version:version(sh.version)},saleId:uid(),releaseSourceId:uid(),reservationSourceId:uid()});})}>Convert promise to unpaid order</Btn>}</div><Table rows={(commitments.data??[]).map(r=>({...r,bookingCode:shortCode(r.bookingId),commitCode:shortCode(r.commitmentId),statusLabel:r.released===true?'Released':'Active reserve'}))} cols={[["bookingCode","Booking"],["commitCode","Commitment"],["statusLabel","Status"],["bookingVersion","Version"]]}/><Table rows={(conversions.data??[]).map(r=>({...r,bookingCode:shortCode(r.bookingId),saleCode:shortCode(r.saleId),saleLabel:humanStatus(r.saleState)}))} cols={[["bookingCode","Converted booking"],["saleCode","Linked order"],["saleLabel","Order status"],["totalCentavos","Frozen total",true]]}/></Panel>;
}


export function Fulfillment(c:Context){
 const rates=useRead<Row[]>(c,'sales','delivery-rates','delivery-rates.read',true),deliveries=useRead<Row[]>(c,'sales','deliveries','delivery.read',true),resources=useRead<Row[]>(c,'sales','booking-resources','booking-resources.read',true),bookings=useRead<Row[]>(c,'sales','bookings','booking.read',true);
 const memberDirectory=useRead<Row[]>(c,'sales','delivery-assignees','delivery-assign',true),members=memberDirectory.data,canAssign=c.grant('sales','delivery-assign');
 const [rateName,setRateName]=useState(''),[fee,setFee]=useState(''),[assignee,setAssignee]=useState(''),[deliveryReason,setDeliveryReason]=useState('');
 const [resourceEdit,setResourceEdit]=useState<Row|null>(null),[resourceName,setResourceName]=useState(''),[kind,setKind]=useState('Booking'),[capacity,setCapacity]=useState('1'),[enabled,setEnabled]=useState(true);
 const [bookingEdit,setBookingEdit]=useState<Row|null>(null),[resource,setResource]=useState(''),[customer,setCustomer]=useState(''),[contact,setContact]=useState(''),[start,setStart]=useState(''),[end,setEnd]=useState(''),[headcount,setHeadcount]=useState('1'),[venue,setVenue]=useState(''),[notes,setNotes]=useState(''),[cancelReason,setCancelReason]=useState(''),[problem,setProblem]=useState(''),[checking,setChecking]=useState(false);const guard=useRef(false);
 const [deliveryReview,setDeliveryReview]=useState<{row:Row;action:string;assignee:string;reason:string;evidence:string}|null>(null),[returnEvidence,setReturnEvidence]=useState(''),[returnAttested,setReturnAttested]=useState(false);
 const [selectedDeliveryId,setSelectedDeliveryId]=useState('');
 const [fulDrawer,setFulDrawer]=useState<''|'booking'|'cancel-booking'|'rate'|'resource'>('');
 const [cancelTarget,setCancelTarget]=useState<Row|null>(null);
 const [floorTab,setFloorTab]=useState<'tables'|'reservations'>('tables');
 const selectedDeliveryRow=deliveries.data?.find(r=>str(r.saleId)===selectedDeliveryId)??null;
 const canRecover=c.grant('sales','delivery-recover');
 const sameDelivery=(a:Row,b:Row)=>['saleId','version','saleVersion','state','saleState','assigneeId','feeCentavos'].every(k=>a[k]===b[k]);
 async function reviewDelivery(row:Row,action:string){if(guard.current||c.busy||!c.grant('sales',action))return;guard.current=true;c.clearLast();setChecking(true);setProblem('');setDeliveryReview(null);try{const current=(await read<Row[]>(c.branch,'sales','deliveries')).find(x=>x.saleId===row.saleId);if(!current)throw Error('Delivery no longer available. Refresh the authorized queue.');if(!sameDelivery(row,current)){setProblem('Delivery changed. Review the current displayed revisions and select the action again. No command sent.');c.refresh();return;}if(['delivery-assign','delivery-recover'].includes(action)){const eligible=await read<Row[]>(c.branch,'sales','delivery-assignees');if(!eligible.some(x=>x.actorId===assignee))throw Error('Selected driver is no longer eligible. Refresh and select an authorized operator.');}if(action==='delivery-recover'&&(!returnAttested||!returnEvidence.trim()))throw Error('Original goods return and evidence must be independently attested.');setDeliveryReview({row:current,action,assignee,reason:deliveryReason.trim(),evidence:returnEvidence.trim()});}catch(e){setProblem(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);}finally{guard.current=false;setChecking(false);}}
 async function confirmDelivery():Promise<boolean>{const reviewed=deliveryReview;if(!reviewed||guard.current||c.busy||!c.grant('sales',reviewed.action))return false;guard.current=true;c.clearLast();setChecking(true);setProblem('');try{const latest=(await read<Row[]>(c.branch,'sales','deliveries')).find(x=>x.saleId===reviewed.row.saleId);if(!latest||!sameDelivery(reviewed.row,latest)){setDeliveryReview(null);setProblem('Delivery changed after review. Review current revisions again. No command sent.');c.refresh();return false;}if(['delivery-assign','delivery-recover'].includes(reviewed.action)){const eligible=await read<Row[]>(c.branch,'sales','delivery-assignees');if(!eligible.some(x=>x.actorId===reviewed.assignee))throw Error('Driver is no longer eligible. Review again.');}const receipt=await c.run(()=>{const base={saleId:id(latest.saleId),version:version(latest.version)};return sales(reviewed.action,reviewed.action==='delivery-assign'?{...base,assigneeId:id(reviewed.assignee)}:reviewed.action==='delivery-recover'?{...base,saleVersion:version(latest.saleVersion),assigneeId:id(reviewed.assignee),reason:bounded(reviewed.reason,160),returnEvidenceReference:bounded(reviewed.evidence,160)}:{...base,saleVersion:version(latest.saleVersion),reason:bounded(reviewed.reason,160)});});if(!receipt)return false;setDeliveryReview(null);setReturnAttested(false);setReturnEvidence('');return true;}catch(e){setDeliveryReview(null);setProblem(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);return false;}finally{guard.current=false;setChecking(false);}}
 const selectedResource=resources.data?.find(r=>r.resourceId===resource);
 function resetBooking(){setBookingEdit(null);setResource('');setCustomer('');setContact('');setStart('');setEnd('');setHeadcount('1');setVenue('');setNotes('');}
 async function checkedAction(path:string,grant:string,row:Row,field:string,make:()=>Operation,meta?:Parameters<Context['run']>[1]){if(guard.current||c.busy||!c.grant('sales',grant))return;guard.current=true;setChecking(true);setProblem('');try{const current=await read<Row[]>(c.branch,'sales',path);const match=current.find(r=>r[field]===row[field]);if(!match||match.version!==row.version||('saleVersion'in row&&row.saleVersion!==match.saleVersion)||('state'in row&&row.state!==match.state)){setProblem('Record changed. Refresh and explicitly review the current version before trying again. No command sent.');c.refresh();return;}void c.run(make,meta);}catch(e){setProblem(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);}finally{guard.current=false;setChecking(false);}}
 function bookingBody(){if(!selectedResource||selectedResource.enabled!==true)throw Error('Select an enabled resource.');const begins=bookingDate(start),ends=bookingDate(end);if(Date.parse(begins)<=Date.now()||Date.parse(ends)<=Date.parse(begins)||Date.parse(ends)-Date.parse(begins)>31*86400000)throw Error('Choose a future interval up to 31 days.');const n=whole(headcount,10000);if(typeof selectedResource.capacity!=='number'||n>selectedResource.capacity)throw Error('Headcount exceeds resource capacity.');if(notes.length>500)throw Error('Notes maximum 500 characters.');return{bookingId:bookingEdit?id(bookingEdit.bookingId):uid(),resourceId:id(selectedResource.resourceId),resourceVersion:version(selectedResource.version),kind:str(selectedResource.kind),customerName:bounded(customer,160),contact:bounded(contact,100),startsAt:begins,endsAt:ends,headcount:n,location:bounded(venue,500),notes:notes.trim()};}
 const hasFloor=qualification&&(c.grant('sales','menu.read')||c.grant('sales','booking.read'));
 const hasPopups=qualification&&(c.grant('erp','stock_read')||c.grant('sales','shift.read'));
 const navCategories:SubnavCategory[]=[
  ...(hasPopups?[{id:'popups',label:'Pop-Up Stalls',items:[
   {id:'popups',label:'Stalls & sub-inventory'},
  ]}]:[]),
  {id:'dispatch',label:'Delivery dispatch',items:[
   ...(deliveries.allowed?[{id:'deliveries',label:'Daily deliveries',badge:deliveries.data?.length||undefined}]:[]),
   ...(rates.allowed?[{id:'rates',label:'Delivery rates'}]:[]),
  ]},
  {id:'bookings',label:'Bookings & events',items:[
   ...(bookings.allowed?[{id:'bookings',label:'Reservation calendar',badge:bookings.data?.length||undefined}]:[]),
   ...(qualification&&bookings.allowed?[
    {id:'commitments',label:'Stock commitments'},
    {id:'deposits',label:'Booking deposits'},
   ]:[]),
   ...(resources.allowed?[{id:'resources',label:'Booking resources'}]:[]),
  ]},
  ...(hasFloor?[{id:'floor',label:'Floor service',items:[
   {id:'floor',label:'Tables & dining reservations'},
  ]}]:[]),
 ].filter(cat=>cat.items.length>0);
 const validDests=new Set(navCategories.flatMap(cat=>cat.items.map(i=>i.id)));
 const defaultDest=deliveries.allowed?'deliveries':hasPopups?'popups':bookings.allowed?'bookings':rates.allowed?'rates':resources.allowed?'resources':'floor';
 const activeDest=c.subRoute&&validDests.has(c.subRoute)?c.subRoute:defaultDest;
 const selectDest=(dest:string)=>{window.location.hash='#/fulfillment/'+dest;};
 if(!rates.allowed&&!deliveries.allowed&&!resources.allowed&&!bookings.allowed&&!hasFloor&&!hasPopups){
  return <div className="thermal-stack">{problem&&<p role="alert">{problem}</p>}<Panel title="Fulfillment unavailable"><p>No effective fulfillment read grants.</p></Panel></div>;
 }
 return (
  <div className="thermal-stack">
   {problem&&<p role="alert">{problem}</p>}
   <Subnav categories={navCategories} activeId={activeDest} baseRoute="fulfillment" onSelect={selectDest} ariaLabel="Delivery and bookings sections"/>
   {activeDest==='popups'&&hasPopups&&<PopUpStallsPanel {...c}/>}
   {activeDest==='deliveries'&&deliveries.allowed&&(
    <Panel title="Delivery dispatch and assigned work" subtitle="Select a delivery order to assign a rider, dispatch, confirm completion, or handle supervised return recovery.">
     <Freshness q={deliveries}/>
     {deliveries.data?deliveries.data.length>0?(
      <div className="inbox-list" role="list" aria-label="Active delivery orders">
       {deliveries.data.map(r=>(
        <div key={id(r.saleId)} role="listitem" className={'inbox-row'+(selectedDeliveryId===str(r.saleId)?' selected':'')}>
         <div className="inbox-row-main">
          <div className="inbox-row-top">
           <span className={'pill '+(r.state==='Delivered'?'status-delivered':r.state==='Failed'?'status-failed':'status-pending')}>{humanStatus(r.state)}</span>
           <strong>{str(r.recipient)}</strong>
           <span className="muted" style={{fontSize:'12.5px'}}>· {shortCode(r.saleId,'DLV-')} · Order {humanStatus(r.saleState)}</span>
          </div>
          <div className="inbox-row-meta">{str(r.contact)} · {str(r.address)}</div>
         </div>
         <div className="inbox-row-right">
          <span className="inbox-amount">{money(r.feeCentavos)}</span>
          <button
           type="button"
           className="primary compact-btn"
           onClick={()=>{
            setSelectedDeliveryId(str(r.saleId));
            setDeliveryReason('');
            setDeliveryReview(null);
            setReturnEvidence('');
            setReturnAttested(false);
            setProblem('');
           }}
          >
           Manage
          </button>
         </div>
        </div>
       ))}
      </div>
     ):(
      <div className="donor-empty" role="status">
       <strong>No active deliveries right now</strong>
       <p>Delivery orders placed at Point of Sale appear here once ready for rider assignment and dispatch.</p>
      </div>
     ):<Loading q={deliveries}/>}
     <Dialog
      open={!!selectedDeliveryRow}
      onClose={()=>{setSelectedDeliveryId('');setDeliveryReview(null);}}
      title={selectedDeliveryRow?`Delivery · ${str(selectedDeliveryRow.recipient)}`:'Delivery detail'}
      subtitle={selectedDeliveryRow?`${shortCode(selectedDeliveryRow.saleId,'DLV-')} · ${humanStatus(selectedDeliveryRow.state)} · Order ${humanStatus(selectedDeliveryRow.saleState)}`:''}
      variant="drawer-right"
     >
      {selectedDeliveryRow&&(()=>{
       const r=selectedDeliveryRow;
       return (
        <div className="form-stack" style={{marginTop:0}}>
         <dl className="report-detail">
          <div><dt>Recipient</dt><dd>{str(r.recipient)}</dd></div>
          <div><dt>Contact</dt><dd>{str(r.contact)}</dd></div>
          <div><dt>Address</dt><dd>{str(r.address)}</dd></div>
          <div><dt>Frozen fee</dt><dd className="mono-num">{money(r.feeCentavos)}</dd></div>
          <div><dt>Delivery status</dt><dd>{humanStatus(r.state)}</dd></div>
          <div><dt>Order status</dt><dd>{humanStatus(r.saleState)}</dd></div>
         </dl>
         <AuditDisclosure summary="Delivery verification details" items={[{label:'Delivery ref',value:shortCode(r.saleId,'DLV-')},{label:'Delivery revision',value:str(r.version)},{label:'Order revision',value:str(r.saleVersion)}]}/>
         {canAssign&&['Pending','Assigned','Failed'].includes(str(r.state))&&(
          members?<Pick label="Delivery assignee" rows={members} field="actorId" display={m=>str(m.displayName)+' ('+str(m.username)+')'} value={assignee} set={setAssignee}/>:<p className="muted">{memberDirectory.error||'Loading eligible named delivery operators…'}</p>
         )}
         <Input label="Action reason / note" value={deliveryReason} set={setDeliveryReason} placeholder="e.g. Dispatched with rider / Confirmed handoff"/>
         <div className="action-row">
          {canAssign&&['Pending','Assigned'].includes(str(r.state))&&<Btn disabled={c.busy||checking||!assignee||!members?.some(m=>m.actorId===assignee)} onClick={()=>void reviewDelivery(r,'delivery-assign')}>Assign rider</Btn>}
          {r.assigneeId===c.actor&&r.saleState==='Ready'&&([{action:'delivery-dispatch',from:'Assigned',label:'Dispatch order'},{action:'delivery-deliver',from:'Dispatched',label:'Confirm delivered'},{action:'delivery-fail',from:'Dispatched',label:'Record failed delivery'}]).filter(x=>r.state===x.from&&c.grant('sales',x.action)).map(x=><Btn key={x.action} className={x.action==='delivery-fail'?'danger':'primary'} disabled={c.busy||checking||!deliveryReason.trim()} onClick={()=>void reviewDelivery(r,x.action)}>{x.label}</Btn>)}
         </div>
         {r.assigneeId===c.actor&&r.saleState!=='Ready'&&['Assigned','Dispatched'].includes(str(r.state))&&(
          <p className="muted" role="status">Waiting for Kitchen Board to mark this order Ready before rider dispatch/completion.</p>
         )}
         {canRecover&&r.state==='Failed'&&r.saleState==='Ready'&&r.assigneeId!==c.actor&&(
          <section className="form-stack" aria-label="Supervised failed delivery recovery" style={{paddingTop:'10px',borderTop:'1px solid var(--border-grid)'}}>
           <h3>Supervised returned-goods retry</h3>
           <p className="muted" style={{margin:0}}>Only retry the original paid, prepared goods if returned to controlled custody and suitable for delivery.</p>
           <Input label="Return evidence reference" value={returnEvidence} set={setReturnEvidence}/>
           <label className={'verify-checkbox-card'+(returnAttested?' checked':'')}><input type="checkbox" checked={returnAttested} onChange={e=>setReturnAttested(e.target.checked)}/> <span>Original goods independently verified returned and suitable for retry</span></label>
           <Btn disabled={c.busy||checking||!assignee||!members?.some(m=>m.actorId===assignee)||!deliveryReason.trim()||!returnAttested||!returnEvidence.trim()} onClick={()=>void reviewDelivery(r,'delivery-recover')}>Review failed delivery retry</Btn>
          </section>
         )}
         {deliveryReview!==null&&deliveryReview.row.saleId===r.saleId&&(
          <section className="notice" aria-label="Confirm reviewed delivery" style={{marginBottom:0}}>
           <strong>Confirm reviewed delivery</strong>
           <span>{humanActionName(deliveryReview.action)} · {humanStatus(deliveryReview.row.state)} · Order {humanStatus(deliveryReview.row.saleState)}</span>
           {deliveryReview.assignee&&['delivery-assign','delivery-recover'].includes(deliveryReview.action)&&<span>Assigned operator: {str(members?.find(m=>m.actorId===deliveryReview.assignee)?.displayName??'Unavailable')}</span>}
           <span>{deliveryReview.reason} {deliveryReview.action==='delivery-recover'&&deliveryReview.evidence}</span>
           <div className="action-row" style={{marginTop:'6px'}}>
            <Btn disabled={c.busy||checking||!sameDelivery(r,deliveryReview.row)} onClick={()=>{void confirmDelivery().then(ok=>{if(ok)setSelectedDeliveryId('');});}}>Confirm reviewed action</Btn>
            <button type="button" className="secondary" onClick={()=>setDeliveryReview(null)}>Cancel review</button>
           </div>
           {!sameDelivery(r,deliveryReview.row)&&<p role="alert">Record changed after review. Cancel and review current revisions again.</p>}
          </section>
         )}
        </div>
       );
      })()}
     </Dialog>
    </Panel>
   )}
   {activeDest==='bookings'&&bookings.allowed&&(
    <Panel
     title="Reservation calendar"
     subtitle="Asia/Manila time · Reserve event spaces and coffee carts; manage stock promises and deposits in dedicated tabs."
     action={(c.grant('sales','booking-reserve')||c.grant('sales','booking-revise'))&&<Btn disabled={c.busy} onClick={()=>{resetBooking();setFulDrawer('booking');}}>+ New booking</Btn>}
    >
     <Freshness q={bookings}/>
     {bookings.data?(bookings.data.length>0?(
      <Table rows={bookings.data.map(r=>({...r,resourceName:resources.data?.find(x=>x.resourceId===r.resourceId)?.name??'Unavailable',kindLabel:humanActionName(r.kind),stateLabel:humanStatus(r.state),startLabel:manilaDate(r.startsAt),endLabel:manilaDate(r.endsAt)}))} cols={[['resourceName','Resource'],['kindLabel','Type'],['customerName','Customer'],['startLabel','Starts'],['endLabel','Ends'],['headcount','Guests'],['stateLabel','Status']]} action={r=>r.state==='Reserved'?<div className="action-row">{c.grant('sales','booking-revise')&&<button type="button" className="secondary compact-btn" onClick={()=>{setBookingEdit(r);setResource(id(r.resourceId));setCustomer(str(r.customerName));setContact(str(r.contact));setStart(manilaInput(r.startsAt));setEnd(manilaInput(r.endsAt));setHeadcount(str(r.headcount));setVenue(str(r.location));setNotes(typeof r.notes==='string'?r.notes:'');setFulDrawer('booking');}}>Edit</button>}{c.grant('sales','booking-cancel')&&<button type="button" className="secondary compact-btn" disabled={c.busy||checking} onClick={()=>{setCancelTarget(r);setCancelReason('');setFulDrawer('cancel-booking');}}>Cancel</button>}</div>:null}/>
     ):<div className="donor-empty" role="status"><strong>No event or cart bookings yet</strong><p>Click + New booking to schedule a room, private event, or mobile coffee cart.</p></div>):<Loading q={bookings}/>}
     <Dialog open={fulDrawer==='booking'} onClose={()=>setFulDrawer('')} title={bookingEdit?'Revise booking':'New resource booking'} subtitle="Asia/Manila time · Up to 31 days" variant="drawer-right">
      <div className="form-stack" style={{marginTop:0}}>
       <Pick label="Reservation resource" rows={(resources.data??[]).filter(r=>r.enabled===true&&(!bookingEdit||r.kind===bookingEdit.kind))} field="resourceId" display={r=>str(r.name)+' · '+humanActionName(r.kind)+' · '+str(r.capacity)+' guests'} value={resource} set={setResource}/>
       <Input label="Customer name" value={customer} set={setCustomer}/>
       <Input label="Contact info" value={contact} set={setContact}/>
       <div className="form-stack form-grid-2" style={{marginTop:0}}>
        <Input label="Starts (Asia/Manila)" type="datetime-local" value={start} set={setStart}/>
        <Input label="Ends (Asia/Manila)" type="datetime-local" value={end} set={setEnd}/>
       </div>
       <Input label="Headcount" value={headcount} set={setHeadcount} inputMode="numeric"/>
       <Input label="Location / venue" value={venue} set={setVenue}/>
       <Input label="Notes" value={notes} set={setNotes}/>
       <div className="action-row">
        <Btn disabled={c.busy||checking||!bookings.data||!selectedResource||!c.grant('sales',bookingEdit?'booking-revise':'booking-reserve')} onClick={()=>{if(bookingEdit)void checkedAction('bookings','booking-revise',bookingEdit,'bookingId',()=>sales('booking-revise',{...bookingBody(),version:version(bookingEdit.version)}),{title:'Save reservation revision',onSuccess:()=>{resetBooking();setFulDrawer('');}});else void c.run(()=>sales('booking-reserve',bookingBody()),{title:`Reserve ${selectedResource?str(selectedResource.name):'resource'}`,onSuccess:()=>{resetBooking();setFulDrawer('');}});}}>{bookingEdit?'Save booking revision':'Reserve resource'}</Btn>
        <button type="button" className="secondary" onClick={()=>setFulDrawer('')}>Cancel</button>
       </div>
      </div>
     </Dialog>
     <Dialog open={fulDrawer==='cancel-booking'&&!!cancelTarget} onClose={()=>{setFulDrawer('');setCancelTarget(null);}} title="Cancel booking" subtitle={cancelTarget?str(cancelTarget.customerName):''} variant="drawer-right">
      {cancelTarget&&(
       <div className="form-stack" style={{marginTop:0}}>
        <p className="muted">Cancelling releases the reserved resource slot and any uncommitted stock promise.</p>
        <Input label="Cancellation reason" value={cancelReason} set={setCancelReason} placeholder="e.g. Customer rescheduled event"/>
        <div className="action-row">
         <Btn className="danger" disabled={c.busy||checking||!cancelReason.trim()} onClick={()=>{const target=cancelTarget;void checkedAction('bookings','booking-cancel',target,'bookingId',()=>sales('booking-cancel',{bookingId:id(target.bookingId),version:version(target.version),reason:bounded(cancelReason,160)}),{title:'Cancel reservation',critical:true,confirmTitle:`Cancel reservation for ${str(target.customerName)}?`,confirmBody:'Releases reserved resource slot and any uncommitted stock promise.',confirmLabel:'Cancel reservation',confirmTone:'danger',onSuccess:()=>{setCancelReason('');setCancelTarget(null);setFulDrawer('');}});}}>Confirm cancellation</Btn>
         <button type="button" className="secondary" onClick={()=>{setFulDrawer('');setCancelTarget(null);}}>Keep booking</button>
        </div>
       </div>
      )}
     </Dialog>
    </Panel>
   )}
   {activeDest==='commitments'&&qualification&&bookings.allowed&&<BookingStockCommitments {...c}/>}
   {activeDest==='deposits'&&qualification&&bookings.allowed&&<BookingDepositsPanel {...c}/>}
   {activeDest==='floor'&&hasFloor&&(
    <div className="thermal-stack">
     <div className="segmented-switch" role="group" aria-label="Floor service views">
      <button type="button" className={floorTab==='tables'?'active':''} aria-pressed={floorTab==='tables'} onClick={()=>setFloorTab('tables')}>Dining tables</button>
      <button type="button" className={floorTab==='reservations'?'active':''} aria-pressed={floorTab==='reservations'} onClick={()=>setFloorTab('reservations')}>Dining reservations</button>
     </div>
     {floorTab==='tables'?<MerchantSettlementAndGovernancePanel {...c} section="tables"/>:<MerchantSettlementAndGovernancePanel {...c} section="reservations"/>}
    </div>
   )}
   {activeDest==='rates'&&rates.allowed&&(
    <Panel title="Published delivery rates" subtitle="Frozen onto delivery orders at checkout." action={c.grant('sales','delivery-rate-publish')&&<Btn disabled={c.busy} onClick={()=>{setRateName('');setFee('');setFulDrawer('rate');}}>+ Publish delivery rate</Btn>}>
     <Freshness q={rates}/>
     {rates.data?(rates.data.length>0?<Table rows={rates.data.map(r=>({...r,enabledLabel:r.enabled===true?'Active':'Disabled'}))} cols={[['description','Rate'],['feeCentavos','Fee',true],['enabledLabel','Status']]} action={r=>r.enabled===true&&c.grant('sales','delivery-rate-disable')?<Btn disabled={c.busy} onClick={()=>void c.run(()=>sales('delivery-rate-disable',{revisionId:id(r.revisionId)}),{title:'Disable delivery rate',critical:true,confirmTitle:`Disable delivery rate "${str(r.description)}"?`,confirmBody:'Future orders cannot select this rate. Existing bills keep their frozen fee.',confirmLabel:'Disable rate',confirmTone:'danger'})}>Disable rate</Btn>:null}/>:<div className="donor-empty" role="status"><strong>No delivery rates published yet</strong><p>Publish a flat delivery fee tier to enable delivery checkout at POS.</p></div>):<Loading q={rates}/>}
     <Dialog open={fulDrawer==='rate'} onClose={()=>setFulDrawer('')} title="Publish delivery rate" subtitle="Frozen onto each order at checkout" variant="drawer-right">
      <div className="form-stack" style={{marginTop:0}}>
       <Input label="Delivery rate name" value={rateName} set={setRateName} placeholder="e.g. Standard City Delivery"/>
       <Input label="Delivery fee (PHP)" value={fee} set={setFee} inputMode="decimal" placeholder="85.00"/>
       <div className="action-row">
        <Btn disabled={c.busy||!rateName.trim()||!fee} onClick={()=>void c.run(()=>sales('delivery-rate-publish',{revisionId:uid(),description:bounded(rateName,160),feeCentavos:cents(fee)}),{title:'Publish delivery rate',onSuccess:()=>{setRateName('');setFee('');setFulDrawer('');}})}>Publish delivery rate</Btn>
        <button type="button" className="secondary" onClick={()=>setFulDrawer('')}>Cancel</button>
       </div>
      </div>
     </Dialog>
    </Panel>
   )}
   {activeDest==='resources'&&resources.allowed&&(
    <Panel title="Booking, event and coffee cart resources" subtitle="Reservable spaces and mobile coffee carts." action={c.grant('sales','booking-resource-save')&&<Btn disabled={c.busy} onClick={()=>{setResourceEdit(null);setResourceName('');setKind('Booking');setCapacity('1');setEnabled(true);setFulDrawer('resource');}}>+ Add resource</Btn>}>
     <Freshness q={resources}/>
     {resources.data?(resources.data.length>0?<Table rows={resources.data.map(r=>({...r,kindLabel:humanActionName(r.kind),enabledLabel:r.enabled===true?'Active':'Disabled'}))} cols={[['name','Resource'],['kindLabel','Type'],['capacity','Capacity'],['enabledLabel','Status']]} action={c.grant('sales','booking-resource-save')?r=><button type="button" className="secondary compact-btn" onClick={()=>{setResourceEdit(r);setResourceName(str(r.name));setKind(str(r.kind));setCapacity(str(r.capacity));setEnabled(r.enabled===true);setFulDrawer('resource');}}>Edit</button>:undefined}/>:<div className="donor-empty" role="status"><strong>No booking resources yet</strong><p>Add a private room, event space, or mobile coffee cart to accept bookings.</p></div>):<Loading q={resources}/>}
     <Dialog open={fulDrawer==='resource'} onClose={()=>setFulDrawer('')} title={resourceEdit?'Edit booking resource':'Add booking resource'} variant="drawer-right">
      <div className="form-stack" style={{marginTop:0}}>
       <Input label="Resource name" value={resourceName} set={setResourceName} placeholder="e.g. Mezzanine Lounge"/>
       <label>Resource kind<select aria-label="Resource kind" value={kind} disabled={!!resourceEdit} onChange={e=>setKind(e.target.value)}><option value="Booking">Booking</option><option value="Event">Event</option><option value="CoffeeCart">Coffee Cart</option></select></label>
       <Input label="Resource capacity" value={capacity} set={setCapacity} inputMode="numeric"/>
       <CheckCard label="Resource enabled" checked={enabled} onChange={setEnabled}/>
       <div className="action-row">
        <Btn disabled={c.busy||checking||!resourceName.trim()||!resources.data} onClick={()=>{const make=()=>sales('booking-resource-save',{resourceId:resourceEdit?id(resourceEdit.resourceId):uid(),expectedVersion:resourceEdit?version(resourceEdit.version):null,name:bounded(resourceName,160),kind,capacity:whole(capacity,10000),enabled});if(resourceEdit)void checkedAction('booking-resources','booking-resource-save',resourceEdit,'resourceId',make,{title:'Update booking resource',onSuccess:()=>{setResourceEdit(null);setResourceName('');setFulDrawer('');}});else void c.run(make,{title:`Save resource ${resourceName.trim()}`,onSuccess:()=>{setResourceEdit(null);setResourceName('');setFulDrawer('');}});}}>Save resource</Btn>
        <button type="button" className="secondary" onClick={()=>setFulDrawer('')}>Cancel</button>
       </div>
      </div>
     </Dialog>
    </Panel>
   )}
  </div>
 );
}
