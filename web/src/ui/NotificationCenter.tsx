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

export function NotificationCenter(c:Context){
 const [open,setOpen]=useState(false);
 const wrapRef=useRef<HTMLDivElement|null>(null);

 const closeQueue=useRead<Row[]>(c,'sales','close-queue','close-review',true);
 const voidCandidates=useRead<Row[]>(c,'sales','void-candidates','approve_void',true);
 const evidenceQueue=useRead<Row[]>(c,'sales','evidence-queue','evidence-resolve',true);
 const drawerReview=useRead<Row[]>(c,'sales','drawer-review','approve-cash-operation',true);
 const expenseReqs=useRead<Row[]>(c,'erp',qualification?'expense-requests?limit=50&offset=0':'','approve-cash-operation',true,'sales');
 const mixedReversals=useRead<Row[]>(c,'erp','mixed-reversal-candidates','approve_finance',true);
 const stockOps=useRead<Row[]>(c,'erp','stock-operations?limit=50&offset=0&pendingOnly=true','approve_finance',true);
 const purchaseReqs=useRead<Row[]>(c,'erp','purchase-requests?limit=50&offset=0','approve_purchase',true);
 const hasStockRead=c.grant('erp','stock_read');
 const popupStalls=useRead<Row[]>(c,'erp',open&&qualification?'popup-stalls?limit=50&offset=0':'',hasStockRead?'stock_read':'shift.read',true,hasStockRead?'erp':'sales');
 const hasApprovalGrant=closeQueue.allowed||voidCandidates.allowed||evidenceQueue.allowed||drawerReview.allowed||expenseReqs.allowed||mixedReversals.allowed||stockOps.allowed||purchaseReqs.allowed;
 const hasAnyQueue=hasApprovalGrant||hasStockRead||c.grant('sales','shift.read');

 useEffect(()=>{
  if(!open)return;
  function onKey(e:KeyboardEvent){if(e.key==='Escape')setOpen(false);}
  function onPointer(e:MouseEvent){
   if(wrapRef.current&&!wrapRef.current.contains(e.target as Node))setOpen(false);
  }
  window.addEventListener('keydown',onKey);
  window.addEventListener('mousedown',onPointer);
  return ()=>{window.removeEventListener('keydown',onKey);window.removeEventListener('mousedown',onPointer);};
 },[open]);

 const items=useMemo<NotificationItem[]>(()=>{
  const list:NotificationItem[]=[];

  for(const r of closeQueue.data??[]){
   const variance=typeof r.varianceCentavos==='number'?r.varianceCentavos:0;
   list.push({
    id:'close-'+str(r.shiftId),
    category:'Shift variance',
    title:`Shift ${shortCode(r.shiftId)} awaiting close approval`,
    detail:`Counted ${money(r.actualCentavos)} vs expected ${money(r.expectedCentavos)} (${variance===0?'Balanced':money(variance)})${r.varianceNote?` · ${str(r.varianceNote)}`:''}`,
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
    detail:`${str(r.cashierName)||'Cashier'} · ${str(r.description)||'Order'} · ${money(r.totalCentavos)}`,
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
    title:`Verify ${str(r.channel)||'digital'} payment (${money(r.amountCentavos)})`,
    detail:`Order ${shortCode(r.saleId)} · Ref ${str(r.evidenceReference)||'pending'}`,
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
    detail:`${str(r.cashierName)||'Cashier'} · Shift ${shortCode(r.shiftId)}`,
    href:'#/owner/approvals',
    ctaLabel:'Open approvals',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (expenseReqs.data??[]).filter(x=>['Pending','ApprovalStale'].includes(str(x.state)))){
   const desc=typeof r.description==='string'&&r.description.trim()?r.description.trim():'Petty cash expense';
   const cat=typeof r.category==='string'&&r.category.trim()?r.category.trim():'';
   const ref=typeof r.evidenceReference==='string'&&r.evidenceReference.trim()?r.evidenceReference.trim():'';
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

  for(const r of stockOps.data??[]){
   list.push({
    id:'stockop-'+str(r.requestId),
    category:'Stock approval',
    title:`Pending stock ${humanStatus(r.kind)}`,
    detail:`${str(r.reason)||'Inventory adjustment awaiting finance sign-off'}`,
    href:'#/erp/adjustments',
    ctaLabel:'Open stock ops',
    tone:'warn',
    urgent:true,
   });
  }

  for(const r of (purchaseReqs.data??[]).filter(x=>str(x.state)==='requested')){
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
    title:`Pop-Up · ${str(r.name)}`,
    detail:`${str(r.venue)||'Active stall'} · ${str(r.stockedItemCount)} SKUs (${money(r.stockValueCentavos)}) · ${str(r.openShiftCount)} open shift`,
    href:'#/fulfillment/popups',
    ctaLabel:'Manage stall',
    tone:'info',
    urgent:false,
   });
  }

  return list;
 },[closeQueue.data,voidCandidates.data,evidenceQueue.data,drawerReview.data,expenseReqs.data,mixedReversals.data,stockOps.data,purchaseReqs.data,popupStalls.data]);

 if(!hasAnyQueue)return null;

 const urgentItems=items.filter(x=>x.urgent);
 const infoItems=items.filter(x=>!x.urgent);
 const badgeCount=urgentItems.length;

 function jump(href:string){
  setOpen(false);
  const next=href.startsWith('#')?href.slice(1):href;
  location.hash=next;
 }

 return (
  <div className="notif-wrap" ref={wrapRef}>
   <button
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
       <button type="button" className="secondary compact-btn" aria-label="Close notifications" onClick={()=>setOpen(false)}>✕</button>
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
      {c.grant('sales','close-review')&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/owner/approvals')}>All approvals</button>}
      {c.grant('erp','procurement_read')&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/erp/orders')}>Purchasing</button>}
      {(c.grant('erp','stock_read')||c.grant('sales','shift.read'))&&<button type="button" className="secondary compact-btn" onClick={()=>jump('#/fulfillment/popups')}>Pop-Up Stalls</button>}
     </div>
    </div>
   )}
  </div>
 );
}
