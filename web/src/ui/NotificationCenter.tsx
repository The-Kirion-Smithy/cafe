import {useEffect,useMemo,useRef,useState} from 'react';
import {businessEnabled as qualification} from '../qualification-mode';
import {money,type Row} from '../qualification-api';
import {humanStatus,shortCode} from './Humanize';
import {str,useRead,type Context} from '../qualification-shared';

export type NotificationItem={
 id:string;
 category:string;
 title:string;
 detail:string;
 href:string;
 ctaLabel:string;
 tone:'danger'|'warn'|'info';
 urgent:boolean;
};

function textOf(value:unknown,fallback:string):string{
 return typeof value==='string'&&value.trim()?value.trim():fallback;
}

export function NotificationCenter(c:Context){
 const [open,setOpen]=useState(false);
 const wrapRef=useRef<HTMLDivElement|null>(null);
 const toggleRef=useRef<HTMLButtonElement|null>(null);

 const closeQueue=useRead<Row[]>(c,'sales','close-queue','close-review',true);
 const voidCandidates=useRead<Row[]>(c,'sales','void-candidates','approve_void',true);
 const evidenceQueue=useRead<Row[]>(c,'sales','evidence-queue','evidence-resolve',true);
 const drawerReview=useRead<Row[]>(c,'sales','drawer-review','approve-cash-operation',true);
 const expenseReqs=useRead<Row[]>(c,'erp',qualification?'expense-requests?limit=50&offset=0':'','approve-cash-operation',true,'sales');
 const mixedReversals=useRead<Row[]>(c,'erp','mixed-reversal-candidates','approve_finance',true);
 const stockOps=useRead<Row[]>(c,'erp','stock-approval-queue?limit=50&offset=0','approve_finance',true);
 const purchaseReqs=useRead<Row[]>(c,'erp',c.grant('erp','approve_purchase')?'purchase-requests?limit=50&offset=0':'','procurement_read',true);
 const hasStockRead=c.grant('erp','stock_read');
 const canOpenFulfillment=['delivery-rates.read','delivery.read','booking-resources.read','booking.read'].some(a=>c.grant('sales',a));
 const popupStalls=useRead<Row[]>(c,'erp',open&&qualification&&canOpenFulfillment?'popup-stalls?limit=50&offset=0':'',hasStockRead?'stock_read':'shift.read',true,hasStockRead?'erp':'sales');

 const hasSalesApprovals=closeQueue.allowed||voidCandidates.allowed||evidenceQueue.allowed||drawerReview.allowed||expenseReqs.allowed;
 const hasApprovalGrant=hasSalesApprovals||mixedReversals.allowed||stockOps.allowed||purchaseReqs.allowed;
 const hasAnyQueue=hasApprovalGrant||(qualification&&canOpenFulfillment&&(hasStockRead||c.grant('sales','shift.read')));

 function closePopover(returnFocus=false){
  setOpen(false);
  if(returnFocus)window.setTimeout(()=>toggleRef.current?.focus(),0);
 }

 useEffect(()=>{
  if(!open)return;
  function onKey(e:KeyboardEvent){if(e.key==='Escape')closePopover(true);}
  function onPointer(e:MouseEvent){
   if(wrapRef.current&&!wrapRef.current.contains(e.target as Node))closePopover(false);
  }
  window.addEventListener('keydown',onKey);
  window.addEventListener('mousedown',onPointer);
  return ()=>{window.removeEventListener('keydown',onKey);window.removeEventListener('mousedown',onPointer);};
 },[open]);

 const items=useMemo<NotificationItem[]>(()=>{
  const list:NotificationItem[]=[];

  for(const r of closeQueue.data??[]){
   const variance=typeof r.varianceCentavos==='number'?r.varianceCentavos:0;
   const note=textOf(r.varianceNote,'');
   list.push({
    id:'close-'+str(r.shiftId),
    category:'Shift variance',
    title:`Shift ${shortCode(r.shiftId)} awaiting close approval`,
    detail:`Counted ${money(r.actualCentavos)} vs expected ${money(r.expectedCentavos)} (${variance===0?'Balanced':money(variance)})${note?` · ${note}`:''}`,
    href:'#/owner/approvals',
    ctaLabel:'Review shift',
    tone:variance!==0?'danger':'warn',
    urgent:true,
   });
  }

  for(const r of voidCandidates.data??[]){
   list.push({
    id:'void-'+str(r.saleId),
    category:'Order void',
    title:`Cancel order ${shortCode(r.saleId)}`,
    detail:`${textOf(r.cashierName,'Cashier')} · ${textOf(r.description,'Order')} · ${money(r.totalCentavos)}`,
    href:'#/owner/approvals',
    ctaLabel:'Approve / Review',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of evidenceQueue.data??[]){
   list.push({
    id:'ev-'+str(r.tenderId||r.saleId),
    category:'Payment proof',
    title:`Verify ${textOf(r.channel,'digital')} payment (${money(r.amountCentavos)})`,
    detail:`Order ${shortCode(r.saleId)} · Ref ${textOf(r.evidenceReference,'pending')}`,
    href:'#/owner/approvals',
    ctaLabel:'Verify proof',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (drawerReview.data??[]).filter(x=>!!x.pendingOperation)){
   const op=r.pendingOperation as Row;
   list.push({
    id:'drawer-'+str(op.operationId||r.shiftId),
    category:'Drawer move',
    title:`Pending ${humanStatus(op.kind)} (${money(op.amountCentavos)})`,
    detail:`${textOf(r.cashierName,'Cashier')} · Shift ${shortCode(r.shiftId)}`,
    href:'#/owner/approvals',
    ctaLabel:'Open approvals',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (expenseReqs.data??[]).filter(x=>['Pending','ApprovalStale'].includes(str(x.state))&&x.requestedBy!==c.actor)){
   const desc=textOf(r.description,'Petty cash expense');
   const cat=textOf(r.category,'');
   const ref=textOf(r.evidenceReference,'');
   list.push({
    id:'exp-'+str(r.requestId),
    category:'Petty cash',
    title:`${desc} · ${money(r.amountCentavos)}`,
    detail:`Shift ${shortCode(r.shiftId)}${cat?` · ${cat}`:''}${ref?` · Ref ${ref}`:''}`,
    href:'#/owner/approvals',
    ctaLabel:'Review expense',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of mixedReversals.data??[]){
   list.push({
    id:'rev-'+str(r.saleId),
    category:'Reversal',
    title:`Full tender reversal · Order ${shortCode(r.saleId)}`,
    detail:`Business date ${str(r.businessDate)} · Independent finance review required`,
    href:'#/owner/reversals',
    ctaLabel:'Review reversal',
    tone:'danger',
    urgent:true,
   });
  }

  for(const r of (stockOps.data??[]).filter(x=>str(x.state)==='pending')){
   const cmd=(r.command&&typeof r.command==='object'?r.command:{}) as Row;
   const reqId=cmd.requestId??r.requestId;
   const kind=textOf(cmd.kind,'adjustment');
   const detail=textOf(cmd.reason,'Inventory adjustment awaiting finance sign-off');
   list.push({
    id:'stockop-'+str(reqId),
    category:'Stock approval',
    title:`Pending stock ${humanStatus(kind)} (${shortCode(reqId)})`,
    detail,
    href:kind==='count'?'#/erp/counts':'#/erp/adjustments',
    ctaLabel:kind==='count'?'Open counts':'Open adjustments',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (purchaseReqs.data??[]).filter(x=>str(x.state)==='requested'&&x.requestedBy!==c.actor)){
   list.push({
    id:'pr-'+str(r.requestId),
    category:'Purchasing',
    title:`Purchase request ${shortCode(r.requestId)}`,
    detail:`Qty ${str(r.quantity)} · Budget ${money(r.ceilingCentavos)} awaiting approval`,
    href:'#/erp/orders',
    ctaLabel:'Approve PR',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (popupStalls.data??[]).filter(x=>str(x.status)==='Active')){
   list.push({
    id:'popup-'+str(r.stallId),
    category:'Pop-Up live',
    title:`Pop-Up · ${textOf(r.name,'Active stall')}`,
    detail:`${textOf(r.venue,'Active stall')} · ${str(r.stockedItemCount)} SKUs (${money(r.stockValueCentavos)}) · ${str(r.openShiftCount)} open shift`,
    href:'#/fulfillment/popups',
    ctaLabel:'Manage stall',
    tone:'info',
    urgent:false,
   });
  }

  return list;
 },[c.actor,closeQueue.data,voidCandidates.data,evidenceQueue.data,drawerReview.data,expenseReqs.data,mixedReversals.data,stockOps.data,purchaseReqs.data,popupStalls.data]);

 if(!hasAnyQueue)return null;

 const urgentItems=items.filter(x=>x.urgent);
 const infoItems=items.filter(x=>!x.urgent);
 const badgeCount=urgentItems.length;

 function jump(href:string){
  closePopover(false);
  const next=href.startsWith('#')?href.slice(1):href;
  location.hash=next;
 }

 return (
  <div className="notif-wrap" ref={wrapRef}>
   <button
    ref={toggleRef}
    type="button"
    className={'secondary compact-btn notif-toggle-btn'+(badgeCount>0?' has-alerts':'')}
    aria-label={`Notifications${badgeCount>0?` (${badgeCount} action${badgeCount===1?'':'s'} needed)`:''}`}
    aria-expanded={open}
    aria-haspopup="dialog"
    onClick={()=>{setOpen(v=>!v);if(!open)c.refresh();}}
   >
    <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
     <path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/>
     <path d="M13.73 21a2 2 0 0 1-3.46 0"/>
    </svg>
    <span>Notifications</span>
    {badgeCount>0&&<span className="notif-badge" aria-hidden="true">{badgeCount}</span>}
   </button>

   {open&&(
    <div className="notif-popover" role="dialog" aria-label="Action notifications">
     <div className="notif-head">
      <div>
       <strong>Action center</strong>
       <small className="muted">{badgeCount>0?`${badgeCount} item${badgeCount===1?'':'s'} need review`:'All approvals clear'}</small>
      </div>
      <div className="action-row" style={{gap:'6px'}}>
       <button type="button" className="secondary compact-btn" onClick={()=>c.refresh()}>Refresh</button>
       <button type="button" className="secondary compact-btn" aria-label="Close notifications" onClick={()=>closePopover(true)}>✕</button>
      </div>
     </div>

     <div className="notif-body">
      {urgentItems.length>0&&(
       <div className="notif-section">
        <div className="notif-section-title">Needs action ({urgentItems.length})</div>
        {urgentItems.map(item=>(
         <div key={item.id} className={'notif-item tone-'+item.tone}>
          <div className="notif-item-copy">
           <span className={'row-pill '+(item.tone==='danger'?'row-pill-danger':'row-pill-warn')}>{item.category}</span>
           <strong>{item.title}</strong>
           <small className="muted">{item.detail}</small>
          </div>
          <button type="button" className="primary compact-btn" onClick={()=>jump(item.href)}>{item.ctaLabel} →</button>
         </div>
        ))}
       </div>
      )}

      {infoItems.length>0&&(
       <div className="notif-section">
        <div className="notif-section-title">Live operations ({infoItems.length})</div>
        {infoItems.map(item=>(
         <div key={item.id} className="notif-item tone-info">
          <div className="notif-item-copy">
           <span className="mode-pill mode-popup">{item.category}</span>
           <strong>{item.title}</strong>
           <small className="muted">{item.detail}</small>
          </div>
          <button type="button" className="secondary compact-btn" onClick={()=>jump(item.href)}>{item.ctaLabel} →</button>
         </div>
        ))}
       </div>
      )}

      {items.length===0&&(
       <div className="notif-empty">
        <strong>You&apos;re all caught up</strong>
        <small className="muted">Pending shift variances, order cancellations, petty cash requests, stock approvals, and purchase requests appear here automatically.</small>
       </div>
      )}
     </div>

     <div className="notif-foot">
      {hasSalesApprovals&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/owner/approvals')}>All approvals</button>}
      {c.grant('erp','procurement_read')&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/erp/orders')}>Purchasing</button>}
      {qualification&&canOpenFulfillment&&(hasStockRead||c.grant('sales','shift.read'))&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/fulfillment/popups')}>Pop-Up Stalls</button>}
     </div>
    </div>
   )}
  </div>
 );
}
