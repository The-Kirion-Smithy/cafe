import {prepareResume,validCart,type CartSelection} from '../parked-resume';
import {DraftSplit} from './draft-split';
import {CreditPreparationEvidence} from './credit-preparation';
import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useMemo,useRef,useState} from 'react';
import {change,reason} from '../iam';
import {sales,erp,uid,id,version,cents,quantity,money,type Row} from '../qualification-api';
import {Wizard,type WizardStep} from '../ui/Wizard';
import {Dialog} from '../ui/Dialog';
import {InlineGuide} from '../ui/GuideDrawer';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {humanStatus,humanActionName,parsePolicyValue,shortCode} from '../ui/Humanize';
import {ShiftCloseThermalPanel} from '../ui/PrintControls';
import {closingDispositionGuidance} from '../closing-disposition-guidance';
import {ReceiptPreviewModal} from '../ui/ReceiptPreviewModal';
import {formatManilaTime as fmtTime,formatOrderShortRef,isOrderPaid,receiptReference,summarizeConfirmedTenders,summarizeOrderItems,tryParseCents as tryCents} from './pos-models';
import {assertBlindBarrierRespected,buildFallbackLifecycleSnapshot,canPerformAction,deriveCounterViewModel,resolveCloseWorkflowStep,type CafeShiftLifecycleResponse} from './pos-lifecycle';
import { movementLabel, Table, str, useRead, Panel, Freshness, Input, Btn, Loading, useErpPages, rowId, useModifierSelection, registerName, Pick, MoreRecords, ModifierFields, CashierExpenseRequests, EmptyState } from '../qualification-shared';
import type { ModifierPick, Context } from '../qualification-shared';

const movementCell=(r:Row,k:string)=>k==='kind'?movementLabel(r.kind):undefined;

export function restore(k:string):unknown{try{return JSON.parse(sessionStorage.getItem(k)??'null');}catch{return null;}}

export function store(k:string,value:unknown){try{if(value===null)sessionStorage.removeItem(k);else sessionStorage.setItem(k,JSON.stringify(value));return true;}catch{return false;}}

function refundLines(command:Row):Row[]{if(!Array.isArray(command.lines)||command.lines.length<1||command.lines.length>100)throw Error('Missing authoritative tender evidence');return command.lines as Row[];}

function refundTotals(command:Row){const lines=refundLines(command);let cash=0,clearing=0;for(const line of lines){const n=version(line.amountCentavos);if(!n)throw Error('Invalid tender amount');if(line.cashExchangeId)cash+=n;else clearing+=n;if(!Number.isSafeInteger(cash)||!Number.isSafeInteger(clearing))throw Error('Amount outside browser range');}return{cash,clearing};}

function RefundSummary({command}:{command:Row}){try{const totals=refundTotals(command);return <><p>Original cash: <strong>{money(totals.cash)}</strong> · Original clearing: <strong>{money(totals.clearing)}</strong></p><Table rows={refundLines(command).map(line=>({...line,channel:line.cashExchangeId?'Cash':'Original clearing',evidence:line.externalReference??'Original drawer'}))} cols={[['channel','Channel'],['amountCentavos','Amount',true],['evidence','Evidence reference']]}/><p>{str(command.reason)}</p></>;}catch{return <p role="alert">Invalid refund projection. Do not proceed.</p>;}}

function OrderDraftsPanel({c,cart,menu}:{c:Context;cart:CartSelection[];menu:Row[]|undefined}){
 const [offset,setOffset]=useState(0);
 const drafts=useRead<Row[]>(c,'erp','order-drafts?state=Parked&limit=50&offset='+offset,'menu.read',true,'sales');
 const draftTables=useErpPages(c,'cafe-tables','menu.read',rowId('tableId'),true,'sales');
 const [ch,setCh]=useState('DineIn'),[table,setTable]=useState(''),[notes,setNotes]=useState('');
 if(!qualification||!c.grant('sales','menu.read'))return null;
 return <Panel title="Parked order drafts"><p className="muted">Park an active cart for Counter, Dine-in or Takeout without reserving stock or creating an order. Resuming loads lines back into your cart for explicit confirmation. Splitting currently requires one authoritative dining-table association; unassigned drafts cannot be split by the current server contract.</p><Freshness q={drafts}/>
 <div className="action-row">
 {offset>0&&<Btn disabled={c.busy} onClick={()=>setOffset(offset-50)}>Previous parked orders</Btn>}
 {drafts.data?.length===50&&<Btn disabled={c.busy||!drafts.current||!!drafts.error} onClick={()=>setOffset(offset+50)}>Next parked orders</Btn>}
 </div>
 {cart.length>0&&<p>Finish or clear your current cart before resuming another order.</p>}
 <MoreRecords label="Dining tables" q={draftTables} busy={c.busy}/>{c.grant('sales','confirm-cart')&&cart.length>0&&<div className="form-stack"><div className="form-stack form-grid-2"><label>Order channel<select aria-label="Order channel" value={ch} onChange={e=>setCh(e.target.value)}><option value="Counter">Counter</option><option value="DineIn">Dine-in</option><option value="Takeout">Takeout</option></select></label><Input label="Table label (optional)" value={table} set={setTable}/></div><Input label="Order notes (optional)" value={notes} set={setNotes}/><Btn disabled={c.busy||!cart.length} onClick={()=>c.run(()=>erp('order-draft-park',{draftId:uid(),expectedVersion:null,channel:ch,tableLabel:table.trim()||null,notes:notes.trim()||null,lines:cart.map(({variantId,revision,quantity,modifierRevisionId,modifiers})=>({variantId,revision,quantity,...(modifierRevisionId?{modifierRevisionId,modifiers}:{})}))}))}>Park current cart</Btn></div>}
 {drafts.data?drafts.data.length>0?<Table rows={drafts.data.map(r=>({...r,channelLabel:humanActionName(r.channel),notes:typeof r.notes==='string'?r.notes.replace(/Split from ([a-f0-9-]{36})/gi,(_,v:string)=>'Split from parked order '+shortCode(v,'#')):r.notes}))} cols={[['channelLabel','Channel'],['tableLabel','Table'],['notes','Notes']]} action={c.grant('sales','confirm-cart')?r=><div className="action-row"><DraftSplit c={c} row={r} available={original=>(original.lines as Row[]).every(l=>menu?.some(m=>m.variantId===l.variantId&&m.revisionId===l.revision))&&drafts.current&&!drafts.error&&!!drafts.data?.some(x=>x.draftId===original.draftId&&x.version===original.version)} tables={draftTables.data??[]} tablesReady={draftTables.current&&!draftTables.error&&!draftTables.more} lineName={line=>str(menu?.find(m=>m.variantId===line.variantId&&m.revisionId===line.revision)?.description??'Unavailable item')}/><button type="button" className="secondary compact-btn" disabled={c.busy||!!cart.length||!drafts.current||!!drafts.error} onClick={()=>{const raw=Array.isArray(r.lines)?r.lines as Row[]:[];const restored:CartSelection[]=raw.map(x=>{const m=menu?.find(v=>v.variantId===x.variantId);return{variantId:id(x.variantId),revision:id(x.revision),description:str(m?.description??x.variantId),quantity:version(x.quantity),unitCentavos:typeof m?.unitCentavos==='number'?m.unitCentavos:null,...(typeof x.modifierRevisionId==='string'?{modifierRevisionId:id(x.modifierRevisionId),modifiers:Array.isArray(x.modifiers)?x.modifiers as ModifierPick[]:undefined}:{})};});
 void c.run(()=>{
  const draftId=id(r.draftId),expectedVersion=version(r.version);
  return prepareResume(c.scope,erp('order-draft-close',{draftId,expectedVersion,nextState:'Resumed'}),restored);
 });}}>Resume into cart</button><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>c.run(()=>erp('order-draft-close',{draftId:id(r.draftId),expectedVersion:version(r.version),nextState:'Cancelled'}),{title:'Cancel parked draft',critical:true,confirmTitle:'Cancel this parked order draft?',confirmBody:'Removes the parked draft cleanly. No stock was reserved.',confirmLabel:'Cancel draft',confirmTone:'danger'})} >Cancel draft</button></div>:undefined}/>:<EmptyState title="No parked drafts" message="Park an order from Counter when a customer needs more time to decide."/>:<Loading q={drafts}/>}</Panel>;
}

export function Cashier(c:Context){
 const shift=useRead<Row|null>(c,'sales','current-shift','shift.read',true);
 const isPairingError=shift.errorStatus===403||/pair|custody|terminal|device|unpaired|revoked/i.test(shift.error);
 const unpaired=!!shift.error&&isPairingError;
 const shiftReady=shift.data!==undefined&&!shift.error;
 const lifecycle=useRead<CafeShiftLifecycleResponse>(c,'sales',shiftReady?'shift-lifecycle':'','shift.read',true);
 const registers=useRead<Row[]>(c,'sales',shiftReady?'registers':'','shift.read');
 const [drawer,setDrawer]=useState('');
 const [openModeFilter,setOpenModeFilter]=useState<'all'|'Store'|'PopUp'>('all');
 const menuDrawerId=shift.data?.drawerId?str(shift.data.drawerId):drawer;
 const menu=useRead<Row[]>(c,'sales',menuDrawerId?'menu?drawerId='+encodeURIComponent(menuDrawerId):'menu','menu.read');
 const orders=useRead<Row[]>(c,'sales',shiftReady?'orders':'','orders.read',true);
 const openingPolicies=useRead<Row[]>(c,'erp',qualification?'opening-float-policies':'','shift.read',true,'sales');
 const closingPolicies=useRead<Row[]>(c,'erp',qualification?'closing-disposition-policies':'','shift.read',true,'sales');
 const closingDailyExpenses=useRead<Row[]>(c,'erp',qualification?'closing-daily-expenses':'','shift.read',true,'sales');
 const parkedDrafts=useRead<Row[]>(c,'erp',qualification?'order-drafts?state=Parked&limit=50&offset=0':'','menu.read',true,'sales');
 const branchPolicies=useRead<Row[]>(c,'erp',qualification?'branch-policies':'','shift.read',false,'sales');
 const printerConfigs=useRead<Row[]>(c,'erp','printer-configs','shift.read',false,'sales');
 const additionalFundings=useRead<Row[]>(c,'erp',qualification?'opening-additional-fundings':'','shift.read',false,'sales');
 const shiftCashTransfers=useRead<Row[]>(c,'erp',qualification?'shift-cash-transfers':'','shift.read',false,'sales');
 const [printAuditSaleId,setPrintAuditSaleId]=useState('');
 const orderPrints=useRead<Row[]>(c,'erp',qualification&&printAuditSaleId?'order-prints?saleId='+encodeURIComponent(printAuditSaleId)+'&limit=25&offset=0':'','orders.read',false,'sales');

 const [cart,setCart]=useState<CartSelection[]>(()=>{const value=restore(c.scope+'/cart');return Array.isArray(value)?value.filter(validCart).slice(0,100):[];});
 const [cartError,setCartError]=useState('');
 const submittedCart=useRef<string|null>(typeof restore(c.scope+'/cart-sale')==='string'?restore(c.scope+'/cart-sale') as string:null);
 // Mounting must never overwrite an interrupted handoff with an empty cart.
 const persisted=useRef(cart);
 useEffect(()=>{
  if(cart!==persisted.current&&store(c.scope+'/cart',cart))persisted.current=cart;
 },[c.scope,cart]);

 const canCart=c.grant('sales','confirm-cart');
 const labels=useErpPages(c,qualification?'menu-labels':'','menu.read',rowId('variantId'),false,'sales');
 const [menuCategory,setMenuCategory]=useState(''),[scan,setScan]=useState('');
 const [payMethod,setPayMethod]=useState<'cash'|'clearing'>('cash');
 const [parkOpen,setParkOpen]=useState(false),[parkCh,setParkCh]=useState('DineIn'),[parkTable,setParkTable]=useState(''),[parkNotes,setParkNotes]=useState('');

 const menuLabel=(r:Row)=>labels.data?.find(x=>x.variantId===r.variantId);
 const menuTitle=(r:Row)=>{const label=menuLabel(r);return label?str(label.productName):str(r.description);};
 const menuSize=(r:Row)=>{const label=menuLabel(r);return label?str(label.size):'';};
 const menuName=(r:Row)=>{const label=menuLabel(r);return label?str(label.productName)+' — '+str(label.size):str(r.description);};
 const menuMatches=(r:Row)=>{const label=menuLabel(r);return (!menuCategory||label?.category===menuCategory)&&[r.description,label?.productName,label?.category,label?.size,label?.sku,label?.barcode].some(x=>typeof x==='string'&&x.toLowerCase().includes(search.toLowerCase()));};

 const canCashIntent=c.grant('sales','cash-intent'),canCashComplete=c.grant('sales','cash-complete');
 const canElectronicPay=c.grant('sales','electronic-confirm');
 const canLegacyEvidence=c.grant('sales','evidence-submit');
 const canVoidUnpaid=c.grant('sales','void-unpaid');
 const tenders=useRead<Row[]>(c,'sales',canCart&&shiftReady?'tenders':'','orders.read',true);
 const drawerOps=useRead<Row[]>(c,'sales',shiftReady&&c.grant('sales','drawer-operation-complete')?'drawer-operations':'','shift.read',true);
 const approvals=useRead<Row[]>(c,'sales',canCart&&shiftReady?'approvals':'','shift.read',true);
 const refundApprovals=useRead<Row[]>(c,'sales',shiftReady?'mixed-reversal-approvals':'','mixed-reversal-intent',true);
 const refundPending=useRead<Row[]>(c,'sales',shiftReady?'mixed-reversal-pending':'','mixed-reversal-complete',true);
 const deliveryRates=useRead<Row[]>(c,'sales','delivery-rates','delivery-rates.read',true);
 const deliveryStatus=useRead<Row[]>(c,'sales',shiftReady?'delivery-status':'','orders.read',true);

 const [deliveryRate,setDeliveryRate]=useState(''),[recipient,setRecipient]=useState(''),[contact,setContact]=useState(''),[address,setAddress]=useState('');
 const [channel,setChannel]=useState('GCASH'),[evidence,setEvidence]=useState(''),[tenderAmount,setTenderAmount]=useState(''),[electronicVerified,setElectronicVerified]=useState(false);
 const [cancelOpen,setCancelOpen]=useState(false);
 const [mobileCartOpen,setMobileCartOpen]=useState(false);
 const [modifierDrawerOpen,setModifierDrawerOpen]=useState(false);

 const [float,setFloat]=useState(''),[openingEvidence,setOpeningEvidence]=useState('Opening count verified');
 const [openingTransfer,setOpeningTransfer]=useState(''),[openingAdditional,setOpeningAdditional]=useState('');
 const [search,setSearch]=useState(''),[variant,setVariant]=useState(''),[qty,setQty]=useState('1');
 const [saleId,setSaleId]=useState(''),[received,setReceived]=useState(''),[count,setCount]=useState(''),[approval,setApproval]=useState(''),[why,setWhy]=useState('');
 const [pauseDialogOpen,setPauseDialogOpen]=useState(false),[pauseReason,setPauseReason]=useState('Lunch break');
 const [initiateCloseOpen,setInitiateCloseOpen]=useState(false),[closeReason,setCloseReason]=useState('End of shift'),[isEmergencyOutage,setIsEmergencyOutage]=useState(false);
 const [varianceNote,setVarianceNote]=useState('');
 const [blindReviewStep,setBlindReviewStep]=useState<'enter'|'confirm'>('enter');
 const [receiptWizardSaleId,setReceiptWizardSaleId]=useState<string>(()=>{const v=restore(c.scope+'/receipt-wizard');return typeof v==='string'?v:'';});
 const [wizardPreviewOpen,setWizardPreviewOpen]=useState(false);
 const [historyPreview,setHistoryPreview]=useState<{order:Row;reprintCopy:number}|null>(null);
 const payingOrderIdRef=useRef<string>('');

 const seenReadyRef=useRef<Set<string>>(new Set());
 const [readyAlerts,setReadyAlerts]=useState<{saleId:string;description:string;readyAt:unknown}[]>([]);

 const modifierSelection=useModifierSelection(c,variant);
 const modifierChoices=modifierSelection.choices;
 const selectedModifiers=modifierSelection.selected;

 useEffect(()=>{store(c.scope+'/receipt-wizard',receiptWizardSaleId||null);},[c.scope,receiptWizardSaleId]);

 useEffect(()=>{
  if(!submittedCart.current)return;
  const target=submittedCart.current;
  const readyInList=orders.data?.some(r=>r.saleId===target);
  if(c.last?.result.saleId===target||readyInList){
   setSaleId(target);
   payingOrderIdRef.current=target;
   if(readyInList){
    submittedCart.current=null;
    store(c.scope+'/cart-sale',null);
   }
   setCart([]);setCartError('');setRecipient('');setContact('');setAddress('');setDeliveryRate('');
   setPayMethod('cash');setReceived('');setTenderAmount('');setElectronicVerified(false);setCancelOpen(false);
  }
 },[c.last,orders.data,c.scope]);

 useEffect(()=>{if(!drawer&&registers.data?.length===1)setDrawer(id(registers.data[0].drawerId));},[drawer,registers.data]);

 // Auto-select pending cash/refund exchange for recovery, or trigger Receipt Wizard when actively paid order settles.
 useEffect(()=>{
  const list=orders.data??[];
  const pendingRow=list.find(r=>!!r.pendingExchange);
  if(pendingRow){
   const pid=id(pendingRow.saleId);
   setSaleId(pid);
   payingOrderIdRef.current=pid;
   return;
  }
  if(receiptWizardSaleId){
   const wiz=list.find(r=>r.saleId===receiptWizardSaleId);
   if(orders.data!==undefined&&orders.current&&(!wiz||wiz.state==='Voided')){
    setReceiptWizardSaleId('');
    store(c.scope+'/receipt-wizard',null);
   }
   return;
  }
  if(payingOrderIdRef.current){
   const tracked=list.find(r=>r.saleId===payingOrderIdRef.current);
   if(tracked&&isOrderPaid(tracked)){
    setReceiptWizardSaleId(payingOrderIdRef.current);
    payingOrderIdRef.current='';
    return;
   }
  }
  if(saleId&&!list.some(r=>r.saleId===saleId)&&!submittedCart.current){
   setSaleId('');
  }
 },[orders.data,orders.current,saleId,receiptWizardSaleId,c.scope]);

 useEffect(()=>{
  if(shift.data===null&&receiptWizardSaleId){
   setReceiptWizardSaleId('');
   store(c.scope+'/receipt-wizard',null);
  }
 },[shift.data,receiptWizardSaleId,c.scope]);

 // Deduplicated, non-disruptive Ready order notifications when kitchen marks an order Ready.
 useEffect(()=>{
  const list=orders.data??[];
  const delIds=new Set((deliveryStatus.data??[]).map(d=>str(d.saleId)));
  const currentReady=list.filter(r=>r.state==='Ready'&&isOrderPaid(r)&&!delIds.has(str(r.saleId)));
  const currentReadyIds=new Set(currentReady.map(r=>str(r.saleId)));
  setReadyAlerts(prev=>prev.filter(a=>currentReadyIds.has(a.saleId)));
  const fresh:typeof readyAlerts=[];
  for(const r of currentReady){
   const sid=str(r.saleId);
   if(!seenReadyRef.current.has(sid)){
    seenReadyRef.current.add(sid);
    fresh.push({saleId:sid,description:summarizeOrderItems(r),readyAt:r.readyAt});
   }
  }
  if(fresh.length>0)setReadyAlerts(prev=>[...prev,...fresh]);
 },[orders.data,deliveryStatus.data]);

 const s=shift.data;
 const lifecycleSnapshot=useMemo(
  ()=>lifecycle.data?.snapshot??buildFallbackLifecycleSnapshot(s,c.grant('sales','open'),c.grant('sales','count'),c.grant('sales','close')),
  [lifecycle.data,s,c],
 );
 const blindBarrier=useMemo(()=>assertBlindBarrierRespected(lifecycleSnapshot),[lifecycleSnapshot]);
 const viewModel=useMemo(()=>deriveCounterViewModel(lifecycleSnapshot),[lifecycleSnapshot]);
 const closeStep=useMemo(()=>resolveCloseWorkflowStep(lifecycleSnapshot),[lifecycleSnapshot]);
 const lifecycleCustody=lifecycle.data?.custody??null;
 const isCounterUnlocked=viewModel.isOperationalUnlocked&&blindBarrier.ok&&s?.state==='Open';
 const discountRules=useRead<Row[]>(c,'erp',qualification?'discount-rules?limit=50&offset=0':'','menu.read',false,'sales');
 const [selectedDiscount,setSelectedDiscount]=useState('');
 const confirmedPricingRef=useRef<Map<string,{lines:{description:string;quantity:number;unitCentavos:number;lineTotalCentavos:number}[];subtotalCentavos:number;discountLabel?:string}>>(new Map());
 function enrichOrderForReceipt(target:Row):Row{
  const snap=confirmedPricingRef.current.get(str(target.saleId));
  const serverTotal=typeof target.totalCentavos==='number'?target.totalCentavos:0;
  if(!snap)return target;
  const discountCentavos=snap.discountLabel&&snap.subtotalCentavos>serverTotal?snap.subtotalCentavos-serverTotal:0;
  if(discountCentavos===0&&snap.subtotalCentavos!==serverTotal)return target;
  return {
   ...target,
   lines:snap.lines,
   ...(discountCentavos>0?{subtotalCentavos:snap.subtotalCentavos,discountCentavos,discountLabel:snap.discountLabel}:{}),
  };
 }
 const activeDiscounts=(discountRules.data??[]).filter(r=>r.enabled===true&&r.requiresApproval!==true);
 const reg=registers.data?.find(r=>r.drawerId===drawer);
 const activeOperatingMode=str(s?.operatingMode??reg?.operatingMode??'Store');
 const isPopUpMode=activeOperatingMode==='PopUp';
 const activeFulfillmentStyle=str(s?.fulfillmentStyle??reg?.fulfillmentStyle??'KitchenBoard');
 const isDirectCounterPopUp=isPopUpMode&&activeFulfillmentStyle==='DirectCounter';
 const activeStockLocationName=str(s?.stockLocationName??reg?.stockLocationName??'');
 const activeStallName=str(s?.stallName??reg?.stallName??'');
 const activeStallVenue=str(s?.stallVenue??reg?.stallVenue??'');
 const hasPopUpRegisters=(registers.data??[]).some(r=>r.operatingMode==='PopUp');
 const openingPolicy=openingPolicies.data?.find(r=>r.drawerId===drawer);
 const closingPolicy=closingPolicies.data?.find(r=>r.drawerId===s?.drawerId);
 const item=menu.data?.find(r=>r.variantId===variant);

 const deliveryOrderIds=new Set((deliveryStatus.data??[]).map(r=>str(r.saleId)));
 const unpaidOrders=useMemo(()=>(orders.data??[]).filter(r=>r.state==='Confirmed'&&!isOrderPaid(r)),[orders.data]);
 const readyCounterOrders=useMemo(()=>(orders.data??[]).filter(r=>(r.state==='Ready'||(isDirectCounterPopUp&&r.state==='Confirmed'))&&isOrderPaid(r)&&!deliveryOrderIds.has(str(r.saleId))),[orders.data,deliveryStatus.data,isDirectCounterPopUp]);
 const historyOrders=useMemo(()=>(orders.data??[]).filter(r=>isOrderPaid(r)||r.state==='Voided').slice().reverse(),[orders.data]);

 const order=unpaidOrders.find(r=>r.saleId===saleId)??(saleId?orders.data?.find(r=>r.saleId===saleId&&!isOrderPaid(r)):undefined);
 const wizardOrder=receiptWizardSaleId?orders.data?.find(r=>r.saleId===receiptWizardSaleId&&isOrderPaid(r)):undefined;
 const pending=order?.pendingExchange as Row|null|undefined;
 const dailyHandovers=(closingDailyExpenses.data??[]).filter(r=>r.shiftId===s?.shiftId);
 const closeApprovals=(approvals.data??[]).filter(r=>r.action==='close'&&r.shiftId===s?.shiftId);
 const movementApprovals=(approvals.data??[]).filter(r=>r.action==='cash-operation'&&r.shiftId===s?.shiftId&&r.shiftVersion===s?.version);
 const closeApproval=closeApprovals.find(r=>r.approvalId===approval);
 useEffect(()=>{if(approvals.data&&(s?.state==='Counted'||s?.state==='ClosingAuthorization')){const eligible=approvals.data.filter(r=>r.action==='close'&&r.shiftId===s.shiftId);if(!eligible.some(r=>r.approvalId===approval))setApproval(eligible.length===1?id(eligible[0].approvalId):'');}},[approvals.data,s,approval]);

 const custody=()=>{if(!s)throw new Error('Refresh shift first.');return{shiftId:id(s.shiftId),terminalId:id(s.terminalId),epoch:version(s.epoch),version:version(s.version)};};
 const command=(name:string,body:()=>unknown,meta?:Parameters<Context['run']>[1])=>c.run(()=>sales(name,body()),meta);
 const pendingMixed=(refundPending.data??[]).length>0;
  function refundCommand(row:Row,complete:boolean,meta?:Parameters<Context['run']>[1]){command(complete?'mixed-reversal-complete':'mixed-reversal-intent',()=>{const reversal=row.command as Row;refundTotals(reversal);if(reversal.approvalId!==row.approvalId||reversal.saleId!==row.saleId)throw Error('Refund identity mismatch. Refresh first.');if(complete&&row.shiftVersion!==s?.version)throw Error('Custody changed. Refresh before recovery.');return{custody:custody(),reversal};},meta);}

 const selectedDelivery=deliveryStatus.data?.find(r=>r.saleId===order?.saleId);
 const ownTenders=(tenders.data??[]).filter(t=>t.saleId===order?.saleId);
 const evidencePending=ownTenders.some(t=>t.state==='Pending');
 const remaining=order&&typeof order.totalCentavos==='number'&&Number.isSafeInteger(order.totalCentavos)&&typeof order.paidCentavos==='number'&&Number.isSafeInteger(order.paidCentavos)&&order.totalCentavos>=order.paidCentavos?order.totalCentavos-order.paidCentavos:null;

 const wizardTenders=(tenders.data??[]).filter(t=>t.saleId===wizardOrder?.saleId&&t.state==='Confirmed');
 const wizardReceived=wizardTenders.reduce((acc,t)=>acc+(typeof t.receivedCentavos==='number'?t.receivedCentavos:typeof t.amountCentavos==='number'?t.amountCentavos:0),0);
 const wizardApplied=wizardTenders.reduce((acc,t)=>acc+(typeof t.amountCentavos==='number'?t.amountCentavos:0),0);
 const wizardChange=Math.max(0,wizardReceived-wizardApplied);

 const receiptFooterNote=useMemo(()=>{
  const p=(branchPolicies.data??[]).find(r=>r.policyKey==='receipt_footer_note');
  if(!p)return '';
  return parsePolicyValue(p.effectiveValueJson??p.policyValue).raw;
 },[branchPolicies.data]);
 const printerPaperWidth=useMemo<'58'|'80'>(()=>{
  const cfg=printerConfigs.data?.find(r=>!s?.terminalId||r.terminalId===s.terminalId)??printerConfigs.data?.[0];
  return Number(cfg?.paperWidthMm)===80?'80':'58';
 },[printerConfigs.data,s?.terminalId]);

 // Pre-fill electronic tender amount cleanly only when order/remaining changes (never overwrite manual edits)
 const prevPayContextRef=useRef<string>('');
 useEffect(()=>{
  const key=`${order?.saleId??''}:${remaining??''}`;
  if(key!==prevPayContextRef.current){
   prevPayContextRef.current=key;
   if(remaining!==null&&remaining>0){
    setTenderAmount((remaining/100).toFixed(2));
   }else{
    setTenderAmount('');
   }
  }
 },[order?.saleId,remaining]);

 // Quick tap-to-add for touch POS tiles; auto-dismisses already-paid receipt banner so the next customer starts in 1 tap.
 function tapProduct(r:Row){
  if(order){setCartError('Complete or pause the current unpaid order before starting a new cart.');return;}
  if(wizardOrder){setReceiptWizardSaleId('');setWizardPreviewOpen(false);}
  const vid=id(r.variantId);
  setVariant(vid);
  setQty('1');
  if(!canCart||s?.state!=='Open')return;
  const avail=typeof r.availableQuantity==='number'?r.availableQuantity:0;
  if(avail<1)return;
  const rev=id(r.revisionId);
  const prior=cart.find(x=>x.variantId===vid);
  if(prior&&prior.revision!==rev){
   setCartError('Catalog revision changed for '+menuName(r)+'. Remove the old line and re-add.');
   return;
  }
  const nextQty=(prior?.quantity??0)+1;
  if(nextQty>avail||nextQty>10000){
   setCartError('Maximum available quantity ('+avail+') reached for '+menuName(r)+'.');
   return;
  }
  if(!prior&&cart.length>=100){
   setCartError('Maximum 100 variants per cart.');
   return;
  }
  const line:CartSelection={
   variantId:vid,
   revision:rev,
   description:prior?.description??menuName(r),
   quantity:nextQty,
   unitCentavos:prior?.unitCentavos??(typeof r.unitCentavos==='number'?r.unitCentavos:null),
   ...(prior?.modifierRevisionId?{modifierRevisionId:prior.modifierRevisionId,modifiers:prior.modifiers}:{}),
  };
  setCart(x=>prior?x.map(v=>v.variantId===vid?line:v):[...x,line]);
  setCartError('');
 }

 function applySelectedWithModifiers():boolean{
  try{
   if(!item)throw Error('Choose a product.');
   const n=quantity(qty);
   if(!Number.isSafeInteger(n)||n>10000)throw Error('Use a whole quantity from 1 to 10000.');
   const picked=selectedModifiers();
   const variantId=id(item.variantId),revision=id(item.revisionId);
   const prior=cart.find(x=>x.variantId===variantId);
   if(prior&&prior.revision!==revision)throw Error('Catalog revision changed. Remove the old line and reselect.');
   const total=n;
   if(total>10000||typeof item.availableQuantity!=='number'||total>item.availableQuantity)throw Error('Quantity exceeds current availability.');
   if(!prior&&cart.length>=100)throw Error('Maximum 100 variants.');
   const line:CartSelection={
    variantId,revision,
    description:menuName(item)+picked.suffix,
    quantity:total,
    unitCentavos:typeof item.unitCentavos==='number'&&Number.isSafeInteger(item.unitCentavos+picked.extra)?item.unitCentavos+picked.extra:null,
    ...(picked.modifierRevisionId?{modifierRevisionId:picked.modifierRevisionId,modifiers:picked.modifiers}:{}),
   };
   setCart(x=>prior?x.map(v=>v.variantId===variantId?line:v):[...x,line]);
   setCartError('');
   return true;
  }catch(e){setCartError(e instanceof Error?e.message:'Unable to update item');return false;}
 }

 function stepCartQty(variantId:string,delta:number){
  const line=cart.find(x=>x.variantId===variantId);
  if(!line)return;
  const next=line.quantity+delta;
  if(next<=0){
   setCart(x=>x.filter(v=>v.variantId!==variantId));
   setCartError('');
   return;
  }
  const m=menu.data?.find(r=>r.variantId===variantId);
  if(m&&typeof m.availableQuantity==='number'&&next>m.availableQuantity){
   setCartError('Only '+m.availableQuantity+' available for '+line.description+'.');
   return;
  }
  setCart(x=>x.map(v=>v.variantId===variantId?{...v,quantity:next}:v));
  setCartError('');
 }

 function selectBarcode(){
  try{
   const normalized=scan.trim().normalize('NFKC').toUpperCase();
   if(!normalized)throw Error('Enter or scan a barcode.');
   const matches=(labels.data??[]).filter(x=>x.barcode===normalized);
   if(matches.length!==1)throw Error('Barcode not found in loaded labels. Load more labels or review setup.');
   const candidate=menu.data?.find(x=>x.variantId===matches[0].variantId);
   if(!candidate||typeof candidate.availableQuantity!=='number'||candidate.availableQuantity<1)throw Error('Matched product is not currently available in the authoritative menu.');
   tapProduct(candidate);
   setScan('');
  }catch(e){setCartError(reason(e));}
 }

 function finishReceiptWizard(){
  setWizardPreviewOpen(false);
  setReceiptWizardSaleId('');
  store(c.scope+'/receipt-wizard',null);
  payingOrderIdRef.current='';
  setSaleId('');
  setReceived('');
  setTenderAmount('');
  setEvidence('');
  setElectronicVerified(false);
  setCancelOpen(false);
  setMobileCartOpen(false);
 }

 const categories=useMemo(()=>{
  const counts=new Map<string,number>();
  for(const r of menu.data??[]){
   const cat=menuLabel(r)?.category;
   const key=typeof cat==='string'&&cat.trim()?cat.trim():'Uncategorized';
   counts.set(key,(counts.get(key)??0)+1);
  }
  return [...counts.entries()].sort((a,b)=>a[0].localeCompare(b[0]));
 },[menu.data,labels.data]);

 const [posTabOverride,setPosTabOverride]=useState<string|null>(null);
 const [openWizardStep,setOpenWizardStep]=useState<'register'|'float'|'review'>('register');
 const [justClosedShift,setJustClosedShift]=useState(false);
 const settledShiftRef=useRef<string|null>(null);
 const settledShift=s===undefined?null:s===null?'none':str(s.state);
 useEffect(()=>{
  setPosTabOverride(c.subRoute&&['sell','handoff','open-orders','history','shift','shift-records','exceptions'].includes(c.subRoute)?c.subRoute:null);
 },[c.subRoute]);
 useEffect(()=>{
  if(settledShift===null)return;
  const prev=settledShiftRef.current;
  settledShiftRef.current=settledShift;
  if(settledShift==='ClosingBlindCount'){
   setBlindReviewStep('enter');
  }else if(settledShift==='none'){
   setOpenWizardStep('register');
   setCount('');
   setWhy('');
   setVarianceNote('');
   setBlindReviewStep('enter');
  }
  if(prev!==null&&prev!==settledShift){
   if(prev==='none'&&settledShift==='Open'){
    setJustClosedShift(false);
    setPosTabOverride('sell');
    if(window.location.hash==='#/pos/shift')window.location.replace(window.location.pathname+window.location.search+'#/pos/sell');
   }else if((prev==='Counted'||prev==='ClosingAuthorization')&&settledShift==='none'){
    setJustClosedShift(true);
    setPosTabOverride('sell');
    if(window.location.hash==='#/pos/shift')window.location.replace(window.location.pathname+window.location.search+'#/pos/sell');
   }
  }
 },[settledShift]);
 const defaultPosTab='sell';
 const posTab=posTabOverride??defaultPosTab;
 const setPosTab=(next:string)=>{
  setPosTabOverride(next);
  const target=`#/pos/${next}`;
  if(window.location.hash!==target)window.location.hash=target;
 };
 // Keep Counter handoff & order state live with Kitchen Board updates without manual reload (skip while unpaired).
 useEffect(()=>{
  if(unpaired)return;
  const timer=window.setInterval(()=>{
   if(!document.hidden&&!c.busy&&(posTab==='handoff'||c.subRoute==='handoff'))c.refresh();
  },6000);
  return()=>window.clearInterval(timer);
 },[c.busy,c.refresh,c.subRoute,posTab,unpaired]);
 // Recovery has already persisted the cart. A receipt only refreshes this view.
 useEffect(()=>{
  if(c.last?.result.state!=='Resumed')return;
  const saved=restore(c.scope+'/cart');
  if(!Array.isArray(saved)||!saved.length||!saved.every(validCart))return;
  persisted.current=saved;
  setCart(saved);setSaleId('');setReceiptWizardSaleId('');setPosTabOverride('sell');
 },[c.last,c.scope]);

 const selectedRate=deliveryRates.data?.find(r=>r.revisionId===deliveryRate&&r.enabled===true);
 const estimate=cart.reduce<number|null>((sum,line)=>{if(sum===null||line.unitCentavos===null)return null;const next=sum+line.unitCentavos*line.quantity;return Number.isSafeInteger(next)?next:null;},0);
 const selectedDiscountRule=selectedDiscount?activeDiscounts.find(d=>str(d.ruleId)===selectedDiscount):undefined;
 const rawDiscountPreview=estimate!==null&&selectedDiscountRule
  ?(typeof selectedDiscountRule.percentageBps==='number'&&selectedDiscountRule.percentageBps>0
   ?Math.round(estimate*selectedDiscountRule.percentageBps/10000)
   :typeof selectedDiscountRule.fixedCentavos==='number'&&selectedDiscountRule.fixedCentavos>0
    ?Math.min(estimate,selectedDiscountRule.fixedCentavos)
    :0)
  :0;
 const discountPreviewCentavos=typeof selectedDiscountRule?.maxDiscountCentavos==='number'&&selectedDiscountRule.maxDiscountCentavos>0
  ?Math.min(rawDiscountPreview,selectedDiscountRule.maxDiscountCentavos)
  :rawDiscountPreview;
 const netEstimate=estimate!==null?Math.max(0,estimate-discountPreviewCentavos):null;
 const totalCartQty=cart.reduce((sum,l)=>sum+l.quantity,0);
 const floatCents=tryCents(float),countCents=tryCents(count),receivedCents=tryCents(received),electronicCents=tryCents(tenderAmount);
 const changePreview=receivedCents!==null&&remaining!==null&&receivedCents>=remaining?receivedCents-remaining:null;
 const cashMissingGrants=[
  !canCashIntent?'Start cash payment':null,
  !canCashComplete?'Confirm cash received':null,
 ].filter((x):x is string=>!!x);
 const cashBlockReason=
  c.submitting?'Submitting request to server…':
  c.busy?'Actions paused while resolving the pending request or version conflict above.':
  !shift.current||!orders.current?'Syncing updated shift custody and order state…':
  shift.error?`${shift.error} Pair this counter browser in Terminals & pairing and refresh.`:
  !s?'No open shift on this register. Open your shift in My shift first.':
  s.state!=='Open'?`Shift is ${humanStatus(s.state)}. Payments can only be recorded while Open.`:
  cashMissingGrants.length>0?`Cash payment disabled: Cashier role lacks ${cashMissingGrants.join(' and ')}. Ask an administrator to update role permissions in Users & roles.`:
  (canCart&&tenders.error)?`Unable to load shift tenders (${tenders.error}). Verify terminal pairing and click Refresh data.`:
  (canCart&&!tenders.data)?'Syncing shift tenders…':
  pendingMixed?'Complete the pending mixed-payment reversal in More → Expenses & Reversals before taking new payment.':
  evidencePending?'An electronic payment proof is awaiting manager review in Approvals.':
  receivedCents===null?'Enter the cash received amount (or tap Exact / quick cash chip above).':
  (remaining!==null&&receivedCents<remaining)?`Cash must cover the full remaining balance (${money(remaining)}). For split payments, record GCash / Maya / Card / Bank first.`:
  '';
 const clearingBlockReason=
  c.submitting?'Submitting request to server…':
  c.busy?'Actions paused while resolving the pending request or version conflict above.':
  !shift.current||!orders.current?'Syncing updated shift custody and order state…':
  shift.error?`${shift.error} Pair this counter browser in Terminals & pairing and refresh.`:
  !s?'No open shift on this register. Open your shift in My shift first.':
  s.state!=='Open'?`Shift is ${humanStatus(s.state)}. Tenders require an Open shift.`:
  !canElectronicPay?'Electronic payment disabled: Cashier role lacks permission to verify & complete GCash / Maya / Card / Bank payments. Ask an administrator to enable it in Users & roles.':
  !tenders.data?(tenders.error?`Unable to load shift tenders (${tenders.error}).`:'Syncing shift tenders…'):
  pendingMixed?'Complete the pending mixed-payment reversal first.':
  evidencePending?'One legacy electronic proof is awaiting manager review on this order.':
  (remaining===null||remaining<=0)?'No unpaid balance remains on this order.':
  (electronicCents===null||electronicCents<=0||electronicCents>remaining)?`Enter a valid amount up to ${money(remaining)}.`:
  !evidence.trim()?'Enter the unique merchant transaction / trace reference shown on your GCash, Maya, Card, or Bank receipt.':
  !electronicVerified?'Confirm that you checked the actual merchant payment receipt / e-wallet confirmation above.':
  '';
 const completeCashBlockReason=
  c.busy?'Waiting on current server operation or conflict recovery.':
  !shift.current||!orders.current?'Syncing updated shift custody and order version…':
  s?.state!=='Open'?'Shift must be Open to complete cash collection.':
  !canCashComplete?'Your role lacks permission to confirm cash received & complete payment. Ask an administrator to update role permissions in Users & roles.':
  '';
 const handoffBlockReason=
  c.busy?'Waiting on current server operation.':
  !c.grant('sales','fulfill')?'Order is Ready, but your role lacks permission to hand off prepared orders. Ask an administrator to update role permissions in Users & roles.':
  '';
 const activeRegister=s?registers.data?.find(r=>r.drawerId===s.drawerId):undefined;
 const activeRegisterLabel=s?(activeRegister?registerName(activeRegister):lifecycleCustody?.registerLabel??'Counter register'):'';
 const shiftGuidance=
  lifecycleSnapshot.currentState==='CLOSED'?'Register is locked. Complete the Open Shift workflow with your verified opening float to unlock counter sales.':
  lifecycleSnapshot.currentState==='ACTIVE'?'Counter unlocked. Take orders, pause the drawer for breaks, or start guided closeout when ending your shift.':
  lifecycleSnapshot.currentState==='PAUSED'?`Counter locked while paused (${lifecycleSnapshot.data.pauseReason??'Break'}). Resume your shift to take orders or initiate closeout.`:
  lifecycleSnapshot.currentState==='CLOSING_BLIND_COUNT'?'Counter locked for blind cash count. Expected cash is withheld by the server until your count is submitted.':
  lifecycleSnapshot.currentState==='CLOSING_RECONCILIATION'?(lifecycleSnapshot.data.requiresVarianceAuthorization?'Cash variance detected. Submit a variance explanation to request independent supervisor authorization.':'Count balanced against server expected cash. Finalize closeout to persist the shift summary and lock the counter.'):
  'Awaiting independent supervisor authorization before final closure and counter re-lock.';

 const [denoms,setDenoms]=useState<Record<number,number>>({1000:0,500:0,200:0,100:0,50:0,20:0,10:0,5:0,1:0});
 function updateDenom(bill:number,qtyVal:string){
  const n=Math.max(0,Math.min(10000,Math.floor(Number(qtyVal)||0)));
  const next={...denoms,[bill]:n};
  setDenoms(next);
  const sum=Object.entries(next).reduce((acc,[k,v])=>acc+Number(k)*v,0);
  setCount(sum>0?sum.toFixed(2):'');
 }

 const eligibleOpeningTransfers=(shiftCashTransfers.data??[]).filter(r=>r.drawerId===drawer&&!r.acceptedByShiftId);
 const eligibleOpeningFunding=(additionalFundings.data??[]).filter(r=>r.drawerId===drawer&&r.cashierId===c.actor&&!r.consumedByShiftId&&r.approvedBy!==c.actor);
 const transferSelected=!!openingTransfer&&eligibleOpeningTransfers.some(r=>r.transferId===openingTransfer);
 const extraSelected=!!openingAdditional&&eligibleOpeningFunding.some(r=>r.approvalId===openingAdditional);
 const fundingSourcesReady=openingPolicies.current&&!openingPolicies.error&&(!openingTransfer||shiftCashTransfers.current&&!shiftCashTransfers.error&&transferSelected)&&(!openingAdditional||additionalFundings.current&&!additionalFundings.error&&extraSelected&&openingPolicy?.allowAdditionalFunding===true);
 const modeAllowsTransfer=openingPolicy?.fundingMode==='PriorShiftTransfer'||openingPolicy?.fundingMode==='Hybrid';
 const openFloatMatches=!qualification||(!!openingPolicy&&openingPolicy.enabled===true&&fundingSourcesReady&&floatCents!==null&&(!openingTransfer||modeAllowsTransfer)&&(openingPolicy.fundingMode!=='PriorShiftTransfer'||transferSelected)&&((transferSelected||extraSelected)?floatCents>0:floatCents===openingPolicy.amountCentavos));
 const openFloatNoteOk=!qualification||!!openingEvidence.trim();

 const openShiftStepMeta:WizardStep[]=[
  {id:'register',title:'Select register',summary:'Confirm the counter drawer and approved opening float rule.',done:!!reg&&(!qualification||openingPolicy?.enabled===true)},
  {id:'float',title:'Count opening float',summary:'Enter physical cash counted and reference note.',done:floatCents!==null&&openFloatMatches&&openFloatNoteOk,disabled:!reg||(qualification&&openingPolicy?.enabled!==true)},
  {id:'review',title:'Review & open shift',summary:'Verify register custody and begin counter sales.',done:false,disabled:!reg||floatCents===null||!openFloatMatches||!openFloatNoteOk},
 ];

 const openStepContent=openWizardStep==='register'?(
  <div className="form-stack">
   <p className="muted">Choose whether you are opening a main <strong>Store Mode</strong> counter or a dedicated <strong>Pop-Up Stall Mode</strong> register with its own sub-inventory.</p>
   {hasPopUpRegisters&&(
    <div className="segmented-switch" role="group" aria-label="Operating mode filter">
     <button type="button" className={openModeFilter==='all'?'active':''} aria-pressed={openModeFilter==='all'} onClick={()=>setOpenModeFilter('all')}>All registers ({registers.data?.length??0})</button>
     <button type="button" className={openModeFilter==='Store'?'active':''} aria-pressed={openModeFilter==='Store'} onClick={()=>{setOpenModeFilter('Store');const firstStore=(registers.data??[]).find(r=>r.operatingMode!=='PopUp');if(firstStore)setDrawer(id(firstStore.drawerId));}}>Store Mode</button>
     <button type="button" className={openModeFilter==='PopUp'?'active':''} aria-pressed={openModeFilter==='PopUp'} onClick={()=>{setOpenModeFilter('PopUp');const firstPop=(registers.data??[]).find(r=>r.operatingMode==='PopUp');if(firstPop)setDrawer(id(firstPop.drawerId));}}>Pop-Up Mode</button>
    </div>
   )}
   {registers.data?<Pick label="Counter register" rows={registers.data.filter(r=>openModeFilter==='all'||(openModeFilter==='PopUp'?r.operatingMode==='PopUp':r.operatingMode!=='PopUp'))} field="drawerId" display={r=>`${r.operatingMode==='PopUp'?'[Pop-Up Mode] ':'[Store Mode] '}${registerName(r)}${r.operatingMode==='PopUp'&&r.fulfillmentStyle==='DirectCounter'?' · Solo Bar':''}`} value={drawer} set={v=>{setDrawer(v);setOpeningTransfer('');setOpeningAdditional('');}}/>:<Loading q={registers}/>}
   {reg?.operatingMode==='PopUp'&&(
    <div className="notice compact-notice popup-mode-notice" style={{marginBottom:0}}>
     <strong>Pop-Up Stall Mode · {str(reg.stallName||registerName(reg))}</strong>
     <span>Sub-inventory: <strong>{str(reg.stockLocationName||'Dedicated stall stock')}</strong> · {reg.fulfillmentStyle==='DirectCounter'?'Solo Pop-Up Bar (1-tap serve right on POS)':'2-Person Stall (routes to Kitchen Board)'}. Main store inventory is not affected during sales.</span>
    </div>
   )}
   {qualification&&reg&&(
    <>
     <Freshness q={openingPolicies}/>
     {openingPolicy?.enabled===true?(
      <div className="notice compact-notice" style={{marginBottom:0}}>
       <strong>Approved fixed float component: {money(openingPolicy.amountCentavos)}</strong>
       <span>Review the opening funding sources, then count the actual cash before continuing.</span>
      </div>
     ):(
      <div className="notice compact-notice" role="alert" style={{marginBottom:0}}>
       <strong>No active opening float policy for this register</strong>
       <span>Ask your branch owner to set an opening float in <a href="#/setup">Guided setup</a> before opening.</span>
      </div>
     )}
    </>
   )}
  </div>
 ):openWizardStep==='float'?(
  <div className="form-stack">
   {qualification&&openingPolicy?.enabled===true&&(
    <div className="notice compact-notice" style={{marginBottom:0}}>
     <strong>Approved opening float policy: {money(openingPolicy.amountCentavos)}</strong>
     <span>Physically count the cash inside your drawer and enter the actual counted amount below.</span>
    </div>
   )}
   {qualification&&<><p>Select original funding evidence only when the current policy permits it. The server validates the combined amount and consumes each authorization exactly once.</p>{modeAllowsTransfer&&<><Freshness q={shiftCashTransfers}/><Pick label="Verified prior-shift transfer (optional for hybrid policy)" rows={eligibleOpeningTransfers} field="transferId" display={r=>money(r.amountCentavos)+' · '+str(r.evidenceReference)} value={openingTransfer} set={setOpeningTransfer}/></>}{openingPolicy?.allowAdditionalFunding===true&&<><Freshness q={additionalFundings}/><Pick label="Additional opening funding (optional)" rows={eligibleOpeningFunding} field="approvalId" display={r=>money(r.amountCentavos)+' · '+str(r.reason)} value={openingAdditional} set={setOpeningAdditional}/></>}</>}
   <Input label="Physical opening cash counted (PHP)" value={float} set={setFloat} inputMode="decimal" placeholder="Enter counted amount"/>
   {float.trim()&&(
    floatCents===null
     ?<small className="field-error" role="alert">Enter a valid PHP amount (for example 2000.00).</small>
     :qualification&&openingPolicy?.enabled===true&&!openFloatMatches
      ?<small className="field-error" role="alert">Review the current policy, eligible funding sources and counted cash. Fixed float without additions must match {money(openingPolicy.amountCentavos)}.</small>
      :<small className="muted">Physical opening count: <strong>{money(floatCents)}</strong></small>
   )}
   {qualification&&<Input label="Opening count note / reference" value={openingEvidence} set={setOpeningEvidence} placeholder="e.g. Morning counter float count"/>}
  </div>
 ):(
  <div className="form-stack">
   <div className="wizard-review-grid">
    <div className="wizard-review-item"><span>Register</span><strong>{reg?registerName(reg):'—'}</strong></div>
    <div className="wizard-review-item"><span>Opening float</span><strong className="mono-num">{floatCents!==null?money(floatCents):'—'}</strong></div>
    {qualification&&openingTransfer&&<div className="wizard-review-item"><span>Verified transfer source</span><strong>{money(eligibleOpeningTransfers.find(r=>r.transferId===openingTransfer)?.amountCentavos)}</strong></div>}{qualification&&openingAdditional&&<div className="wizard-review-item"><span>Independent additional funding</span><strong>{money(eligibleOpeningFunding.find(r=>r.approvalId===openingAdditional)?.amountCentavos)}</strong></div>}
    {qualification&&<div className="wizard-review-item"><span>Count reference</span><strong>{openingEvidence.trim()||'—'}</strong></div>}
   </div>
   {!c.grant('sales','open')&&(
    <div className="notice compact-notice" role="alert" style={{marginBottom:0}}>
     <strong>Permission required</strong>
     <span>Your account needs permission to open counter shifts before starting.</span>
    </div>
   )}
  </div>
 );

 const openStepFooter=openWizardStep==='register'?(
  <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
   <button type="button" className="primary" disabled={c.busy||!reg||(qualification&&openingPolicy?.enabled!==true)} onClick={()=>setOpenWizardStep('float')}>
    Next: Count opening float →
   </button>
  </div>
 ):openWizardStep==='float'?(
  <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
   <button type="button" className="secondary" onClick={()=>setOpenWizardStep('register')}>← Back</button>
   <button type="button" className="primary" disabled={c.busy||floatCents===null||!openFloatMatches||!openFloatNoteOk} onClick={()=>setOpenWizardStep('review')}>
    Next: Review &amp; open →
   </button>
  </div>
 ):(
  <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
   <button type="button" className="secondary" disabled={c.busy} onClick={()=>setOpenWizardStep('float')}>← Adjust count</button>
   <Btn className="primary" disabled={c.busy||!reg||floatCents===null||!c.grant('sales','open')||!openFloatMatches||!openFloatNoteOk} onClick={()=>command('open',()=>({shiftId:uid(),drawerId:id(reg?.drawerId),terminalId:id(reg?.terminalId),openingCentavos:cents(float),...(qualification?{funding:{policyRevisionId:id(openingPolicy?.revisionId),countedCentavos:cents(float),evidenceReference:openingEvidence.trim(),priorShiftTransferId:openingTransfer||null,additionalFundingApprovalId:openingAdditional||null}}:{})}))}>Open shift</Btn>
  </div>
 );

 const effectiveApprovalId=closeApproval?id(closeApproval.approvalId):(lifecycleCustody?.hasVarianceApproval&&lifecycleCustody.approvalId?lifecycleCustody.approvalId:null);
 const effectiveApprovalReason=closeApproval?str(closeApproval.reason):(lifecycleCustody?.approvalReason??'');
 const closeBodyForLifecycle=()=>({
  custody:custody(),
  approvalId:effectiveApprovalId,
  reason:effectiveApprovalId?effectiveApprovalReason:(why.trim()||(typeof s?.closeReason==='string'&&s.closeReason.trim()?s.closeReason.trim():'Balanced shift close')),
  ...(qualification?{dailyExpenseHandovers:dailyHandovers.map(r=>id(r.requestId))}:{}),
 });

 const shiftPanel=(
  <Panel title="Counter shift & cash drawer">
   <Freshness q={shift}/>
   {s===undefined?<Loading q={shift}/>:s?(
    <div className="scope-summary" style={{marginBottom:0}}>
     <div className="panel-head" style={{marginBottom:'6px'}}>
      <strong>{activeRegisterLabel} · {humanStatus(s.state)}</strong>
      <span className="pill">{str(s.businessDate)}</span>
     </div>
     <p className="muted" style={{margin:'0 0 10px'}}>{shiftGuidance}</p>
     {lifecycleSnapshot.currentState==='ACTIVE'&&(
      <div className="action-row">
       {canPerformAction(lifecycleSnapshot,'PAUSE_SHIFT')&&(
        <button type="button" className="secondary" disabled={c.busy} onClick={()=>{setPauseReason('Lunch break');setPauseDialogOpen(true);}}>
         Pause shift…
        </button>
       )}
       {canPerformAction(lifecycleSnapshot,'INITIATE_CLOSE')&&(
        <button type="button" className="primary" disabled={c.busy} onClick={()=>{setCloseReason('End of shift');setIsEmergencyOutage(false);setInitiateCloseOpen(true);}}>
         Close shift…
        </button>
       )}
      </div>
     )}
    </div>
   ):registers.data&&registers.data.length===0?(
    <div className="notice" style={{marginBottom:0}}>
     <strong>No counter register configured yet</strong>
     <span>Ask your branch owner to create a counter register and set its opening cash float in <a href="#/setup">Guided setup</a>, then pair this browser in <a href="#/devices">Terminals &amp; pairing</a>.</span>
    </div>
   ):(
    <Wizard
     ariaLabel="Open counter shift wizard"
     steps={openShiftStepMeta}
     activeStepId={openWizardStep}
     onSelectStep={sid=>setOpenWizardStep(sid as 'register'|'float'|'review')}
     footer={openStepFooter}
    >
     {openStepContent}
    </Wizard>
   )}
  </Panel>
 );

 const lastClosedSummary=lifecycleSnapshot.data.lastClosedSummary;
 const lastClosedSummaryCard=(justClosedShift&&lastClosedSummary)?(
  <Panel title="Shift closed — persisted summary">
   <div className={'variance-banner '+(lastClosedSummary.cashVarianceCentavos===0?'balanced':lastClosedSummary.cashVarianceCentavos<0?'shortage':'overage')} role="status">
    <strong>
     {lastClosedSummary.cashVarianceCentavos===0
      ?'Shift balanced and closed'
      :lastClosedSummary.cashVarianceCentavos<0
       ?`Closed with approved shortage (${money(lastClosedSummary.cashVarianceCentavos)})`
       :`Closed with approved overage (+${money(lastClosedSummary.cashVarianceCentavos)})`}
    </strong>
    <span className="pill">{lifecycle.data?.lastClosingReference??'Register locked'}</span>
   </div>
   <div className="wizard-review-grid">
    <div className="wizard-review-item"><span>Register</span><strong>{lastClosedSummary.workstationName}</strong></div>
    <div className="wizard-review-item"><span>Opening float</span><strong className="mono-num">{money(lastClosedSummary.openingFloatCentavos)}</strong></div>
    <div className="wizard-review-item"><span>Expected cash</span><strong className="mono-num">{money(lastClosedSummary.expectedCashCentavos)}</strong></div>
    <div className="wizard-review-item"><span>Counted cash</span><strong className="mono-num">{money(lastClosedSummary.countedCashCentavos)}</strong></div>
    <div className="wizard-review-item"><span>Variance</span><strong className="mono-num">{money(lastClosedSummary.cashVarianceCentavos)}</strong></div>
    <div className="wizard-review-item"><span>Close reason</span><strong>{lastClosedSummary.closeReason}</strong></div>
   </div>
   <div className="action-row" style={{marginTop:'12px',justifyContent:'space-between'}}>
    <span className="muted" style={{fontSize:'13px'}}>The counter is now locked. Open a new shift when ready for the next register session.</span>
    <div className="action-row">
     <button type="button" className="secondary compact-btn" onClick={()=>setPosTab('shift-records')}>Print / View Receipt</button>
     <button type="button" className="secondary compact-btn" onClick={()=>setJustClosedShift(false)}>Dismiss summary</button>
    </div>
   </div>
  </Panel>
 ):null;

 const pausedLockPanel=lifecycleSnapshot.currentState==='PAUSED'?(
  <Panel title="Shift paused — counter locked">
   <div className="lifecycle-lock-banner paused" role="status">
    <div>
     <strong>{viewModel.lockBannerTitle??'Shift Paused'}</strong>
     <p className="muted" style={{margin:'4px 0 0'}}>{viewModel.lockBannerGuidance??'Resume your active shift to continue taking counter orders.'}</p>
    </div>
    <span className="row-pill row-pill-warn">Paused</span>
   </div>
   <div className="wizard-review-grid" style={{margin:'12px 0'}}>
    <div className="wizard-review-item"><span>Register</span><strong>{activeRegisterLabel}</strong></div>
    <div className="wizard-review-item"><span>Pause reason</span><strong>{(lifecycleSnapshot.data.pauseReason??str(s?.pauseReason))||'Break'}</strong></div>
    <div className="wizard-review-item"><span>Paused at</span><strong>{fmtTime(lifecycleSnapshot.data.pausedAtUtc??s?.pausedAt)}</strong></div>
   </div>
   <div className="action-row">
    {canPerformAction(lifecycleSnapshot,'RESUME_SHIFT')&&(
     <Btn className="primary" disabled={c.busy} onClick={()=>command('resume',()=>({custody:custody()}),{title:'Resume shift'})}>
      Resume shift
     </Btn>
    )}
    {canPerformAction(lifecycleSnapshot,'INITIATE_CLOSE')&&(
     <button type="button" className="secondary" disabled={c.busy} onClick={()=>{setCloseReason('End of shift');setIsEmergencyOutage(false);setInitiateCloseOpen(true);}}>
      Close shift…
     </button>
    )}
   </div>
  </Panel>
 ):null;

 const progressiveCloseSteps:WizardStep[]=[
  {id:'BLIND_COUNT',title:'Blind cash count',summary:'Count physical bills and coins blind. Server withholds expected cash.',done:closeStep!=='BLIND_COUNT',disabled:closeStep!=='BLIND_COUNT'},
  {id:'RECONCILIATION',title:'Reconciliation',summary:'Review server expected cash, counted cash, and variance.',done:closeStep==='AUTHORIZATION',disabled:closeStep!=='RECONCILIATION'},
  {id:'AUTHORIZATION',title:'Supervisor authorization',summary:'Independent manager authorization when variance exceeds tolerance.',done:false,disabled:closeStep!=='AUTHORIZATION'},
 ];

 const reconExpected=lifecycleSnapshot.data.expectedCashCentavos;
 const reconCounted=lifecycleSnapshot.data.countedCashCentavos;
 const reconVariance=lifecycleSnapshot.data.cashVarianceCentavos;
 const needsSupervisorAuth=lifecycleSnapshot.data.requiresVarianceAuthorization;

 const progressiveClosePanel=closeStep!=='NONE'?(
  <Panel title="Guided shift closeout">
   <div className="lifecycle-lock-banner closing" role="status" style={{marginBottom:'12px'}}>
    <div>
     <strong>{viewModel.lockBannerTitle??lifecycleSnapshot.stateLabel}</strong>
     <p className="muted" style={{margin:'4px 0 0'}}>{viewModel.lockBannerGuidance}</p>
    </div>
    <span className="row-pill row-pill-warn">Counter locked</span>
   </div>
   <Wizard
    ariaLabel="Progressive shift closeout wizard"
    steps={progressiveCloseSteps}
    activeStepId={closeStep}
    onSelectStep={()=>{/* Server lifecycle state owns step progression */}}
    footer={
     closeStep==='BLIND_COUNT'?(
      blindReviewStep==='enter'?(
       <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
        <button type="button" className="primary" disabled={c.busy||pendingMixed||countCents===null||!canPerformAction(lifecycleSnapshot,'SUBMIT_BLIND_COUNT')} onClick={()=>setBlindReviewStep('confirm')}>
         Review blind count →
        </button>
       </div>
      ):(
       <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
        <button type="button" className="secondary" disabled={c.busy} onClick={()=>setBlindReviewStep('enter')}>← Adjust count</button>
        <Btn className="primary" disabled={c.busy||pendingMixed||countCents===null||!canPerformAction(lifecycleSnapshot,'SUBMIT_BLIND_COUNT')} onClick={()=>command('count',()=>({custody:custody(),actualCentavos:cents(count),requireInitiated:true}),{title:'Submit blind cash count'})}>
         Submit blind count
        </Btn>
       </div>
      )
     ):closeStep==='RECONCILIATION'?(
      <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
       {needsSupervisorAuth&&!effectiveApprovalId?(
        <Btn
         className="primary"
         disabled={c.busy||!varianceNote.trim()||!canPerformAction(lifecycleSnapshot,'REQUEST_VARIANCE_AUTHORIZATION')}
         onClick={()=>command('request-variance-authorization',()=>({custody:custody(),varianceNote:varianceNote.trim()}),{title:'Request supervisor authorization'})}
        >
         Request supervisor authorization
        </Btn>
       ):(
        <Btn
         className="primary"
         disabled={c.busy||(canCart&&!approvals.data&&needsSupervisorAuth)||!c.grant('sales','close')||(qualification&&!closingDailyExpenses.data)}
         onClick={()=>command('close',closeBodyForLifecycle,{title:'Finalize & close shift'})}
        >
         Finalize &amp; close shift
        </Btn>
       )}
      </div>
     ):(
      <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
       <button type="button" className="secondary" disabled={c.busy} onClick={()=>c.refresh()}>Check approval status</button>
       {effectiveApprovalId&&(
        <Btn
         className="primary"
         disabled={c.busy||!c.grant('sales','close')||(qualification&&!closingDailyExpenses.data)}
         onClick={()=>command('close',closeBodyForLifecycle,{title:'Finalize approved shift close'})}
        >
         Finalize approved close
        </Btn>
       )}
      </div>
     )
    }
   >
    {closeStep==='BLIND_COUNT'&&(
     blindReviewStep==='enter'?(
      <div className="form-stack">
       <div className="notice compact-notice" style={{marginBottom:0}}>
        <strong>Blind count confidentiality active</strong>
        <span>Expected system cash is withheld by the server until your physical count is submitted.</span>
       </div>
       <div className="wizard-review-grid">
        <div className="wizard-review-item"><span>Register</span><strong>{activeRegisterLabel}</strong></div>
        <div className="wizard-review-item"><span>Close reason</span><strong>{(lifecycleSnapshot.data.closeReason??str(s?.closeReason))||'End of shift'}</strong></div>
        <div className="wizard-review-item"><span>Expected cash</span><strong>Hidden until count submitted</strong></div>
       </div>
       <details className="details-disclosure">
        <summary><strong>Philippine Peso bill &amp; coin counter (optional)</strong></summary>
        <div className="denom-grid" style={{marginTop:'10px'}}>
         {[1000,500,200,100,50,20,10,5,1].map(bill=>(
          <label className="denom-cell" key={bill}><span>₱{bill}</span><input aria-label={`Count of PHP ${bill}`} type="number" min={0} max={10000} value={denoms[bill]||0} onChange={e=>updateDenom(bill,e.target.value)}/></label>
         ))}
        </div>
       </details>
       <Input label="Actual counted cash (PHP)" value={count} set={setCount} inputMode="decimal" placeholder="0.00"/>
       {count.trim()&&(
        countCents===null
         ?<small className="field-error" role="alert">Enter a valid counted PHP amount (for example 5420.50).</small>
         :<small className="muted">Count ready to review: <strong className="mono-num">{money(countCents)}</strong></small>
       )}
      </div>
     ):(
      <div className="form-stack">
       <div className="wizard-review-grid">
        <div className="wizard-review-item"><span>Register</span><strong>{activeRegisterLabel}</strong></div>
        <div className="wizard-review-item"><span>Close reason</span><strong>{lifecycleSnapshot.data.closeReason??'End of shift'}</strong></div>
        <div className="wizard-review-item"><span>Physical count</span><strong className="mono-num">{countCents!==null?money(countCents):'—'}</strong></div>
        <div className="wizard-review-item"><span>Expected cash</span><strong>Hidden until count submitted</strong></div>
       </div>
       <p className="muted" style={{margin:0}}>Submitting locks this physical cash count permanently and advances to server reconciliation.</p>
      </div>
     )
    )}

    {closeStep==='RECONCILIATION'&&viewModel.showExpectedCash&&(
     <div className="form-stack">
      <div className={'variance-banner '+(reconVariance===0?'balanced':(reconVariance??0)<0?'shortage':'overage')} role="status">
       <strong>
        {reconVariance===0
         ?'Exact match — ready to finalize close'
         :(reconVariance??0)<0
          ?`Cash shortage detected: ${money(reconVariance)}`
          :`Cash overage detected: +${money(reconVariance)}`}
       </strong>
       <span>{needsSupervisorAuth?'Supervisor authorization required':'Direct close permitted'}</span>
      </div>
      <div className="wizard-review-grid">
       <div className="wizard-review-item"><span>Opening float</span><strong className="mono-num">{money(lifecycleSnapshot.data.openingFloatCentavos)}</strong></div>
       <div className="wizard-review-item"><span>Expected cash</span><strong className="mono-num">{money(reconExpected)}</strong></div>
       <div className="wizard-review-item"><span>Counted cash</span><strong className="mono-num">{money(reconCounted)}</strong></div>
       <div className="wizard-review-item"><span>Cash variance</span><strong className="mono-num">{money(reconVariance)}</strong></div>
      </div>
      {qualification&&(
       <>
        <Freshness q={closingDailyExpenses}/>
        {dailyHandovers.length>0&&(
         <>
          <p style={{margin:0}}><strong>Carried daily obligations:</strong> These scheduled expenses transfer automatically to the next shift.</p>
          <Table rows={dailyHandovers.map(r=>({...r,reqRef:shortCode(r.requestId)}))} cols={[['description','Daily obligation'],['amountCentavos','Amount',true],['reqRef','Reference']]}/>
         </>
        )}
       </>
      )}
      {needsSupervisorAuth?(
       effectiveApprovalId?(
        <div className="notice compact-notice" style={{marginBottom:0}}>
         <strong>Independent supervisor approval attached</strong>
         <span>{effectiveApprovalReason}. Click Finalize &amp; close shift to complete closeout.</span>
        </div>
       ):(
        <>
         <p className="muted" style={{margin:0}}>Under branch zero-tolerance variance policy, direct closeout is blocked when cash differs from expected drawer balance. Explain the difference below and request independent supervisor authorization.</p>
         <Input label="Variance explanation note" value={varianceNote} set={setVarianceNote} placeholder="e.g. Recounted bills twice; ₱10 short on coins"/>
        </>
       )
      ):(
       <Input label="Close note (balanced count)" value={why} set={setWhy} placeholder={typeof s?.closeReason==='string'&&s.closeReason.trim()?`Optional — defaults to "${s.closeReason.trim()}"`:'Optional — defaults to Balanced shift close'}/>
      )}
     </div>
    )}

    {closeStep==='AUTHORIZATION'&&viewModel.showExpectedCash&&(
     <div className="form-stack">
      <div className={'variance-banner '+((reconVariance??0)<0?'shortage':'overage')} role="status">
       <strong>Awaiting independent supervisor authorization</strong>
       <span className="mono-num">Variance: {money(reconVariance)}</span>
      </div>
      <div className="wizard-review-grid">
       <div className="wizard-review-item"><span>Expected cash</span><strong className="mono-num">{money(reconExpected)}</strong></div>
       <div className="wizard-review-item"><span>Counted cash</span><strong className="mono-num">{money(reconCounted)}</strong></div>
       <div className="wizard-review-item"><span>Variance</span><strong className="mono-num">{money(reconVariance)}</strong></div>
       <div className="wizard-review-item"><span>Cashier explanation</span><strong>{(lifecycleCustody?.varianceNote??str(s?.varianceNote))||'Submitted'}</strong></div>
      </div>
      {effectiveApprovalId?(
       <div className="notice compact-notice" style={{marginBottom:0}}>
        <strong>Supervisor approval ready</strong>
        <span>{effectiveApprovalReason}. Click Finalize approved close below.</span>
       </div>
      ):(
       <div className="notice compact-notice" style={{marginBottom:0}}>
        <strong>Next step for Supervisor / Manager</strong>
        <span>An independent manager (different account from the shift cashier) can authorize and close this shift directly from <strong>Dashboard &amp; approvals → Shift count reviews</strong>.</span>
       </div>
      )}
     </div>
    )}
   </Wizard>
  </Panel>
 ):null;

 const lockedCounterView=(
  <div className="thermal-stack">
   {!blindBarrier.ok&&(
    <div className="notice" role="alert" style={{borderLeft:'4px solid var(--danger-ink)',background:'var(--danger-bg)'}}>
     <strong>Blind-count confidentiality guard triggered</strong>
     <span>Counter locked fail-closed because server shift figures did not pass blind-phase confidentiality checks. Refresh shift state before continuing.</span>
     <details className="audit-disclosure"><summary>Technical details</summary><p className="muted" style={{margin:'6px 0 0'}}>{blindBarrier.violations.join(', ')}</p></details>
    </div>
   )}
   {lifecycleSnapshot.currentState==='CLOSED'&&(
    <>
     {lastClosedSummaryCard}
     <div className="lifecycle-lock-banner closed" role="status">
      <div>
       <strong>{viewModel.lockBannerTitle??'Register Closed'}</strong>
       <p className="muted" style={{margin:'4px 0 0'}}>{viewModel.lockBannerGuidance??'Start a validated shift to unlock counter orders and payments.'}</p>
      </div>
      <span className="row-pill row-pill-inactive">Counter locked</span>
     </div>
     <InlineGuide
      title="How a cashier shift works"
      steps={[
       '1. Open shift: Pick your paired register, count your starting cash float, and unlock the counter.',
       '2. Serve guests: Tap drinks/pastries, take cash or verified GCash/Maya/Card payment, and hand off ready orders.',
       '3. Blind close: Click Close Shift… at shift end and count physical cash before seeing expected cash.',
      ]}
      nextLinks={[
       {label:'Need to pair this browser?',href:'#/devices/pair'},
       {label:'Kitchen board',href:'#/kitchen'},
      ]}
     />
     {shiftPanel}
     <div className="action-row" style={{justifyContent:'space-between'}}>
      <span className="muted" style={{fontSize:'13px'}}>Need past shift close receipts or the thermal print queue?</span>
      <button type="button" className="secondary compact-btn" onClick={()=>setPosTab('shift-records')}>
       Open Shift Receipts &amp; Queue →
      </button>
     </div>
    </>
   )}
   {lifecycleSnapshot.currentState==='PAUSED'&&pausedLockPanel}
   {closeStep!=='NONE'&&progressiveClosePanel}
  </div>
 );

 const visibleMenu=(menu.data??[]).filter(menuMatches);
 const hasActiveModifiers=qualification&&!!variant&&!!modifierChoices.data?.revisionId;

 const catalogPanel=(
  <section className="panel" aria-label="Touch menu catalog">
   <div className="panel-head" style={{marginBottom:'8px'}}>
    <div>
     <h2>{isPopUpMode?`Pop-Up Menu · ${activeStallName||activeRegisterLabel}`:'Menu'}</h2>
     {isPopUpMode&&<p className="muted" style={{margin:'2px 0 0',fontSize:'12.5px'}}>Live availability drawn exclusively from <strong>{activeStockLocationName||'Stall sub-inventory'}</strong>.</p>}
     <Freshness q={menu}/>
    </div>
    {qualification&&labels.more&&<MoreRecords label="Labels" q={labels} busy={c.busy}/>}
   </div>
   <div className="pos-toolbar">
    <label>Search menu<input aria-label="Search menu" type="search" placeholder="Search drinks, pastries, SKU…" value={search} onChange={e=>setSearch(e.target.value)}/></label>
    {qualification&&<><label>Barcode<input aria-label="Scan or enter barcode" placeholder="Scan or enter code" value={scan} onChange={e=>setScan(e.target.value)} onKeyDown={e=>{if(e.key==='Enter'){e.preventDefault();selectBarcode();}}}/></label><button type="button" className="secondary compact-btn" disabled={c.busy||!labels.current||!scan.trim()} onClick={selectBarcode}>Scan</button></>}
   </div>
   {qualification&&categories.length>0&&(
    <div className="pos-cat-bar" role="group" aria-label="Menu categories" style={{marginTop:'10px'}}>
     <button type="button" className={'pos-cat-pill'+(!menuCategory?' active':'')} aria-pressed={!menuCategory} onClick={()=>setMenuCategory('')}><span>All</span><span className="pos-cat-count">{(menu.data??[]).length}</span></button>
     {categories.map(([cat,cnt])=><button key={cat} type="button" className={'pos-cat-pill'+(menuCategory===cat?' active':'')} aria-pressed={menuCategory===cat} onClick={()=>setMenuCategory(cat)}><span>{cat}</span><span className="pos-cat-count">{cnt}</span></button>)}
    </div>
   )}
   {s?.state!=='Open'&&<div className="notice compact-notice" style={{marginTop:'10px',marginBottom:'6px'}}><strong>Shift required to sell</strong><span>Open your cashier shift before adding items or confirming orders.</span></div>}
   {menu.data?(visibleMenu.length>0?(
    <div className="product-grid">
     {visibleMenu.map(r=>{
      const vid=str(r.variantId),inCart=cart.find(x=>x.variantId===vid)?.quantity??0,avail=typeof r.availableQuantity==='number'&&Number.isFinite(r.availableQuantity)?r.availableQuantity:null,soldOut=avail===null||avail<1,low=avail!==null&&avail>=1&&avail<=5,lbl=menuLabel(r);
      return (
       <button type="button" key={vid} className={'product'+(vid===variant?' selected':'')+(inCart>0?' in-cart':'')} onClick={()=>tapProduct(r)} disabled={c.busy||soldOut}>
        <div className="product-top"><span className="product-cat">{lbl?.category?str(lbl.category):'Menu'}</span>{inCart>0&&<span className="product-cart-badge">{inCart}</span>}</div>
        <div><div className="product-title">{menuTitle(r)}</div>{menuSize(r)&&<div className="product-size">{menuSize(r)}</div>}</div>
        <div className="product-foot"><span className="product-price">{money(r.unitCentavos)}</span><span className={'product-avail'+(soldOut?' out':low?' low':'')}>{avail===null?'Unavailable':avail>=1?`${avail} avail`:'Sold out'}</span></div>
       </button>
      );
     })}
    </div>
   ):<p className="muted" style={{marginTop:'14px'}}>No menu items match the current search or category filter.</p>):<Loading q={menu}/>}
   {hasActiveModifiers&&item&&(
    <div className="notice compact-notice" style={{marginTop:'12px',marginBottom:0}}>
     <div className="panel-head" style={{marginBottom:0,borderBottom:0,paddingBottom:0}}>
      <div>
       <strong>Options available for {menuName(item)}</strong>
       <div className="muted" style={{fontSize:'12.5px'}}>Customize milk, shots, or add-ons before confirming.</div>
      </div>
      <button type="button" className="secondary compact-btn" onClick={()=>setModifierDrawerOpen(true)}>Customize options</button>
     </div>
    </div>
   )}
   <Dialog open={modifierDrawerOpen&&hasActiveModifiers&&!!item} onClose={()=>setModifierDrawerOpen(false)} title={item?`Customize ${menuName(item)}`:'Customize item'} subtitle="Selected options freeze price and ingredient usage at checkout" variant="drawer-right">
    {item&&(
     <div className="form-stack" style={{marginTop:0}}>
      <ModifierFields selection={modifierSelection}/>
      <label>Quantity<input aria-label="Quantity" type="number" min={1} max={10000} inputMode="numeric" value={qty} onChange={e=>setQty(e.target.value)}/></label>
      {cartError&&<p role="alert" className="field-error">{cartError}</p>}
      <div className="action-row">
       <Btn disabled={c.busy||s?.state!=='Open'||!modifierChoices.current} onClick={()=>{if(applySelectedWithModifiers())setModifierDrawerOpen(false);}}>Apply options to cart</Btn>
       <button type="button" className="secondary" onClick={()=>setModifierDrawerOpen(false)}>Cancel</button>
      </div>
     </div>
    )}
   </Dialog>
   {!canCart&&item&&(
    <div className="review-confirm-box" style={{marginTop:'14px'}}>
     <h3>{menuName(item)} · {money(item.unitCentavos)}</h3>
     <div className="action-row"><Input label="Quantity" value={qty} set={setQty}/><Btn disabled={c.busy||s?.state!=='Open'||typeof item.availableQuantity!=='number'||item.availableQuantity<1||!c.grant('sales','confirm')} onClick={()=>command('confirm',()=>{const n=quantity(qty);if(!Number.isSafeInteger(n)||typeof item?.availableQuantity!=='number'||n>item.availableQuantity)throw new Error('Select a whole quantity within availability.');return{custody:custody(),saleId:uid(),variantId:id(item?.variantId),revision:id(item?.revisionId),quantity:n};})}>Confirm order</Btn></div>
    </div>
   )}
  </section>
 );

 const receiptWizardSection=wizardOrder&&(
  <div className="form-stack" role="region" aria-label="Payment successful receipt wizard" style={{marginTop:0}}>
   <div className="notice" role="status" style={{borderLeft:'4px solid var(--accent)',background:'var(--accent-soft, #eef7f3)'}}>
    <strong>PAYMENT SUCCESSFUL</strong>
    <span>{isDirectCounterPopUp?`Order #${str(wizardOrder.saleId).slice(0,6).toUpperCase()} paid on Solo Pop-Up Bar. Tap "Mark served" once handed to the guest.`:`Order #${str(wizardOrder.saleId).slice(0,6).toUpperCase()} sent to Kitchen Board. Serve the next customer anytime.`}</span>
   </div>
   <div className="scope-summary" style={{marginBottom:0}}>
    <div className="panel-head" style={{marginBottom:'6px'}}>
     <strong>Order #{str(wizardOrder.saleId).slice(0,6).toUpperCase()}</strong>
     <span className="pill status-delivered">{receiptReference(wizardOrder)??'Authoritative receipt saved'}</span>
    </div>
    {Array.isArray(wizardOrder.lines)&&(
     <ul style={{margin:'4px 0 8px',paddingLeft:'18px',fontSize:'13.5px'}}>
      {(wizardOrder.lines as Row[]).map((line,i)=><li key={i}>{str(line.description)} × {str(line.quantity)}</li>)}
     </ul>
    )}
    <div className="pos-total-box" style={{marginBottom:'6px'}}>
     <span>Total paid</span>
     <strong>{money(wizardOrder.totalCentavos)}</strong>
    </div>
    {wizardTenders.length>0&&(
     <div style={{fontSize:'13px',display:'grid',gap:'3px',marginBottom:'6px'}}>
      {wizardTenders.map((t,idx)=>(
       <div key={String(t.tenderId??idx)} style={{display:'flex',justifyContent:'space-between'}}>
        <span>{t.kind==='Cash'?'Cash tender':(typeof t.channel==='string'&&t.channel?t.channel:'Electronic')}{typeof t.evidenceReference==='string'&&t.evidenceReference?` (${t.evidenceReference})`:''}</span>
        <strong className="mono-num">{money(t.amountCentavos)}</strong>
       </div>
      ))}
      <div style={{display:'flex',justifyContent:'space-between',borderTop:'1px solid var(--border)',paddingTop:'4px'}}>
       <span>Amount received</span>
       <span className="mono-num">{money(wizardReceived>0?wizardReceived:wizardOrder.paidCentavos)}</span>
      </div>
      {wizardChange>0&&(
       <div style={{display:'flex',justifyContent:'space-between'}}>
        <strong>Change due</strong>
        <strong className="mono-num">{money(wizardChange)}</strong>
       </div>
      )}
     </div>
    )}
    <small className="muted">Internal Non-Fiscal Acknowledgment · Optional paper copy</small>
   </div>
   {isDirectCounterPopUp&&wizardOrder.state==='Confirmed'&&c.grant('sales','fulfill')&&(
    <Btn
     className="primary pos-full-btn"
     disabled={c.busy}
     onClick={()=>command('fulfill',()=>({saleId:id(wizardOrder.saleId),version:version(wizardOrder.version)}),{title:'Pop-up order served & stock deducted',onSuccess:()=>finishReceiptWizard()})}
    >
     Mark served / Handed off (1-tap)
    </Btn>
   )}
   <div className="action-row">
    <button type="button" className={isDirectCounterPopUp&&wizardOrder.state==='Confirmed'?'secondary':'primary'} style={{flex:1}} onClick={()=>setWizardPreviewOpen(true)}>Print Receipt</button>
    <button type="button" className="secondary" style={{flex:1}} onClick={finishReceiptWizard}>No, Continue</button>
   </div>
   <ReceiptPreviewModal
    open={wizardPreviewOpen}
    onClose={()=>setWizardPreviewOpen(false)}
    order={enrichOrderForReceipt(wizardOrder)}
    tenders={wizardTenders}
    branchName={c.branchName}
    registerLabel={activeRegisterLabel||undefined}
    receiptRef={receiptReference(wizardOrder)}
    footerNote={receiptFooterNote}
    defaultWidthMm={printerPaperWidth}
    isReprint={false}
    busy={c.busy}
    onQueueThermal={c.grant('sales','confirm-cart')&&typeof s?.terminalId==='string'&&s.terminalId.trim()?(kind)=>c.run(()=>erp(kind==='CustomerReceipt'?'customer-receipt-print':'kitchen-ticket-print',kind==='CustomerReceipt'?{jobId:uid(),saleId:id(wizardOrder.saleId),terminalId:id(s.terminalId),reason:'Customer receipt print'}:{jobId:uid(),saleId:id(wizardOrder.saleId),terminalId:id(s.terminalId),station:null,reason:'Kitchen ticket print'})):undefined}
   />
  </div>
 );

 const activeVoidApproval=order?approvals.data?.find(a=>a.action==='void'&&a.saleId===order.saleId&&a.saleVersion===order.version):undefined;
 const activeOrderPaidCentavos=order&&typeof order.paidCentavos==='number'?order.paidCentavos:0;
 const canCancelUnpaid=!!order&&order.state==='Confirmed'&&activeOrderPaidCentavos===0&&!pending&&!evidencePending;

 const activeCheckoutSection=order&&(
  <div className="form-stack" style={{marginTop:0}}>
   <CreditPreparationEvidence {...c} saleId={str(order.saleId)}/>
   <ol className="shift-steps" aria-label="Checkout progress" style={{padding:'8px 10px'}}>
    <li className="done">1. Order</li>
    <li className="current">2. Payment</li>
    <li>3. Receipt</li>
   </ol>
   <div className="panel-head" style={{marginBottom:0}}>
    <strong>Checkout · #{str(order.saleId).slice(0,6).toUpperCase()}</strong>
    <button type="button" className="secondary compact-btn" disabled={c.busy||!!pending} onClick={()=>{payingOrderIdRef.current='';setSaleId('');setReceived('');setTenderAmount('');setElectronicVerified(false);setCancelOpen(false);setMobileCartOpen(false);}}>
     ← New customer
    </button>
   </div>
   <div className="scope-summary" style={{marginBottom:0}}>
    <div className="panel-head" style={{marginBottom:'6px'}}>
     <strong>{str(order.description)} × {str(order.quantity)}</strong>
     <div className="action-row">
      <span className="muted" style={{fontSize:'12px'}}>Rev v{str(order.version)}</span>
      <span className="pill">{activeOrderPaidCentavos>0?'Partially paid':'Unpaid'}</span>
     </div>
    </div>
    {Array.isArray(order.lines)&&(
     <ul style={{margin:'4px 0 8px',paddingLeft:'18px',fontSize:'13.5px'}}>
      {(order.lines as Row[]).map((line,i)=><li key={i}>{str(line.description)} × {str(line.quantity)}</li>)}
     </ul>
    )}
    <div className="pos-total-box" style={{marginBottom:'6px'}}>
     <span>Total {money(order.totalCentavos)} · Paid {money(order.paidCentavos)}</span>
     <strong>{remaining!==null&&remaining>0?money(remaining)+' due':'Paid'}</strong>
    </div>
    {selectedDelivery&&<p className="muted">Delivery: {str(selectedDelivery.state)} · Frozen fee {money(selectedDelivery.feeCentavos)}</p>}
   </div>

   {pending?(
    <div className="notice recovery-banner" style={{marginBottom:0}}>
     <strong>{pending.kind==='Refund'?'Refund in progress — verify payout before continuing':'Step 2 of 2: Confirm physical cash counted & complete payment'}</strong>
     <span>Cash received {money(pending.receivedCentavos)} · Change due {money(pending.changeCentavos)} · Applied {money(pending.appliedCentavos)}</span>
     <Btn
      className="primary pos-full-btn"
      disabled={!!completeCashBlockReason||pending.kind!=='Cash'}
      onClick={()=>{payingOrderIdRef.current=id(order.saleId);void command('cash-complete',()=>({custody:custody(),saleId:id(order.saleId),saleVersion:version(order.version),exchangeId:id(pending.exchangeId)}),{
       title:'Payment completed',
       critical:false,
       onSuccess:()=>{
        const settledId=id(order.saleId);
        setReceived('');setTenderAmount('');setElectronicVerified(false);
        setReceiptWizardSaleId(settledId);
        payingOrderIdRef.current='';
       },
      });}}
     >
      Confirm cash received ({money(pending.appliedCentavos)})
     </Btn>
     {completeCashBlockReason&&<small className="field-error" role="status">{completeCashBlockReason}</small>}
    </div>
   ):(
    <div className="form-stack" style={{marginTop:0}}>
     <div className="tender-mode-tabs" role="group" aria-label="Payment method">
      <button type="button" className={payMethod==='cash'?'active':''} onClick={()=>setPayMethod('cash')}>Cash tender</button>
      <button type="button" className={payMethod==='clearing'?'active':''} onClick={()=>{setPayMethod('clearing');if(remaining&&remaining>0)setTenderAmount((remaining/100).toFixed(2));}}>
       GCash / Maya / Bank{!canElectronicPay?' (Restricted)':''}
      </button>
     </div>

     {payMethod==='cash'?(
      <div className="form-stack" style={{marginTop:0}}>
       {remaining!==null&&remaining>0&&(
        <div className="quick-tender-row" role="group" aria-label="Quick cash amounts">
         <button type="button" className="quick-tender-chip" onClick={()=>setReceived((remaining/100).toFixed(2))}>Exact ({money(remaining)})</button>
         {[10000,20000,50000,100000].filter(v=>v>=remaining).map(v=>(
          <button key={v} type="button" className="quick-tender-chip" onClick={()=>setReceived((v/100).toFixed(2))}>{money(v)}</button>
         ))}
        </div>
       )}
       <Input label="Cash received (PHP)" value={received} set={setReceived} inputMode="decimal" placeholder="0.00"/>
       {changePreview!==null&&<p style={{margin:0}}>Change due preview: <strong>{money(changePreview)}</strong></p>}
       <Btn
        className="primary pos-full-btn"
        disabled={!!cashBlockReason}
        onClick={()=>command('cash-intent',()=>({custody:custody(),saleId:id(order.saleId),saleVersion:version(order.version),exchangeId:uid(),receivedCentavos:cents(received)}),{title:'Cash collection started',onSuccess:()=>{setReceived('');}})}
       >
        Record cash payment{remaining?` (${money(remaining)} due)`:''}
       </Btn>
       {cashBlockReason&&(
        <div className="notice compact-notice" role="status" style={{marginBottom:0}}>
         <strong>Why cash payment is disabled</strong>
         <span>{cashBlockReason}</span>
        </div>
       )}
      </div>
     ):(
      <div className="form-stack" style={{marginTop:0}}>
       <p className="muted" style={{margin:0}}><strong>Cashier-verified electronic payment:</strong> Check the customer’s payment in your merchant GCash, Maya, Card, or Bank app first, then record channel, reference, and amount (full or split before cash).</p>
       {!canElectronicPay&&(
        <div className="notice compact-notice" role="alert" style={{marginBottom:0}}>
         <strong>Electronic payment permission missing</strong>
         <span>Your Cashier role needs <strong>Verify &amp; complete GCash / Maya / Card / Bank payments</strong> in <a href="#/admin">Users &amp; roles</a> before electronic tenders can be recorded.</span>
        </div>
       )}
       {canElectronicPay&&(!shift.current||!orders.current)&&(
        <div className="notice compact-notice" role="status" style={{marginBottom:0}}>
         <strong>Syncing shift &amp; order state…</strong>
         <span>Hold on a moment while the latest shift custody and order totals load.</span>
        </div>
       )}
       <label>Payment channel<select aria-label="Payment channel" value={channel} onChange={e=>setChannel(e.target.value)} disabled={!canElectronicPay||c.busy}>{['GCASH','MAYA','CARD','BANK'].map(x=><option key={x}>{x}</option>)}</select></label>
       <Input label="Merchant transaction / trace reference" value={evidence} set={setEvidence} placeholder="e.g. GCASH-9981234"/>
       {remaining!==null&&remaining>0&&(
        <div className="quick-tender-row" role="group" aria-label="Quick electronic payment amounts">
         <button type="button" className="quick-tender-chip" disabled={!canElectronicPay||c.busy} onClick={()=>setTenderAmount((remaining/100).toFixed(2))}>Full remaining ({money(remaining)})</button>
         {remaining>=200&&(
          <button type="button" className="quick-tender-chip" disabled={!canElectronicPay||c.busy} onClick={()=>setTenderAmount((Math.floor(remaining/2)/100).toFixed(2))}>50% split ({money(Math.floor(remaining/2))})</button>
         )}
        </div>
       )}
       <Input label="Amount received (PHP)" value={tenderAmount} set={setTenderAmount} inputMode="decimal"/>
       <label className={'verify-checkbox-card'+(electronicVerified?' checked':'')+((!canElectronicPay||c.busy)?' disabled':'')}>
        <input
         type="checkbox"
         checked={electronicVerified}
         disabled={!canElectronicPay||c.busy}
         onChange={e=>setElectronicVerified(e.target.checked)}
        />
        <span>I verified this payment on the merchant receipt / e-wallet app (not bank auto-verification).</span>
       </label>
       <Btn
        className="primary pos-full-btn"
        disabled={!!clearingBlockReason}
        onClick={()=>{payingOrderIdRef.current=id(order.saleId);void command('electronic-confirm',()=>{const amount=cents(tenderAmount);if(amount<=0||remaining===null||amount>remaining)throw Error('Amount must be within remaining balance.');return{custody:custody(),saleId:id(order.saleId),saleVersion:version(order.version),tenderId:uid(),channel,evidenceReference:evidence.trim(),amountCentavos:amount,verifiedMerchantEvidence:electronicVerified};},{
         title:'Electronic payment recorded',
         onSuccess:(receipt)=>{
          setEvidence('');setTenderAmount('');setElectronicVerified(false);
          if(receipt.result?.fullyPaid===true){
           setReceiptWizardSaleId(id(order.saleId));
           payingOrderIdRef.current='';
          }
         },
        });}}
       >
        {electronicCents!==null&&remaining!==null&&electronicCents>0&&electronicCents<remaining?`Record partial electronic (${money(electronicCents)})`:'Complete electronic payment'}
       </Btn>
       {clearingBlockReason&&(
        <div className="notice compact-notice" role="status" style={{marginBottom:0}}>
         <strong>Why electronic payment is disabled</strong>
         <span>{clearingBlockReason}</span>
        </div>
       )}
      </div>
     )}
    </div>
   )}

   {ownTenders.length>0&&(
    <Table rows={ownTenders} cols={[['kind','Tender'],['channel','Channel'],['state','State'],['amountCentavos','Amount',true]]}/>
   )}

   <div style={{paddingTop:'6px',borderTop:'1px solid var(--border)'}}>
    <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>setCancelOpen(v=>!v)}>
     {cancelOpen?'Hide order cancellation':'Cancel order'}
    </button>
    {cancelOpen&&(
     <div className="notice compact-notice" style={{marginTop:'8px',marginBottom:0}}>
      {!canCancelUnpaid?(
       <>
        <strong>Unpaid order cancellation unavailable</strong>
        <span>
         {activeOrderPaidCentavos>0
          ?'Payment is already recorded on this order. Use manager-approved mixed reversal / cash refund in Expenses & Reversals rather than unpaid cancellation.'
          :evidencePending
           ?'Pending manual clearing evidence exists; resolve it before cancelling.'
           :'Pending cash exchange recovery must be completed or cancelled before voiding.'}
        </span>
       </>
      ):activeVoidApproval?(
       <>
        <strong>Manager cancellation approved · {str(activeVoidApproval.reason)}</strong>
        <span>Cancelling releases reserved inventory once and records an immutable void in sales history.</span>
        <Btn
         className="danger compact-btn"
         disabled={c.busy||!canVoidUnpaid}
         onClick={()=>command('void-unpaid',()=>({custody:custody(),saleId:id(order.saleId),saleVersion:version(order.version),approvalId:id(activeVoidApproval.approvalId),reason:str(activeVoidApproval.reason)}),{
          title:'Confirm cancel unpaid order',
          critical:true,
          confirmTitle:`Cancel unpaid order #${str(order.saleId).slice(0,6).toUpperCase()}?`,
          confirmBody:`Reason: ${str(activeVoidApproval.reason)}. This marks the order Voided and releases its reserved stock.`,
          confirmLabel:'Cancel unpaid order',
          confirmTone:'danger',
          onSuccess:()=>{setSaleId('');payingOrderIdRef.current='';setCancelOpen(false);},
         })}
        >
         Confirm cancel unpaid order
        </Btn>
        {!canVoidUnpaid&&<small className="field-error">Your role lacks permission to cancel unpaid orders. Ask an administrator to review role grants.</small>}
       </>
      ):(
       <>
        <strong>Manager approval required to cancel unpaid order</strong>
        <span>Ask a manager or owner to approve cancellation for order <strong>#{str(order.saleId).slice(0,6).toUpperCase()}</strong> in <strong>Owner → Order cancellations</strong>, then click Confirm cancel unpaid order here to release reserved stock once.</span>
       </>
      )}
     </div>
    )}
   </div>
  </div>
 );

 const cartSection=(
  <div className="form-stack" style={{marginTop:0}}>
   <div className="panel-head" style={{marginBottom:0}}>
    <strong>Current customer cart</strong>
    {unpaidOrders.length>0&&(
     <button type="button" className="secondary compact-btn" onClick={()=>setPosTab('open-orders')}>
      {unpaidOrders.length} unpaid in Open &amp; Parked
     </button>
    )}
   </div>
   {cartError&&<p role="alert" className="field-error">{cartError}</p>}
   {cart.length===0?(
    <p className="muted">Tap any available menu item on the left to start an order.</p>
   ):(
    <>
     <div>
      {cart.map(line=>(
       <div className="cart-item-row" key={line.variantId}>
        <div className="cart-item-info">
         <strong>{line.description}</strong>
         <small>{money(line.unitCentavos)} each · Line {line.unitCentavos!==null?money(line.unitCentavos*line.quantity):'—'}</small>
        </div>
        <div className="qty-stepper">
         <button type="button" aria-label={'Decrease '+line.description} disabled={c.busy} onClick={()=>stepCartQty(line.variantId,-1)}>−</button>
         <input aria-label={'Quantity for '+line.description} type="number" min={1} max={10000} disabled={c.busy} value={line.quantity} onChange={e=>{const n=Number(e.target.value);if(Number.isSafeInteger(n)&&n>0&&n<=10000)setCart(x=>x.map(v=>v.variantId===line.variantId?{...v,quantity:n}:v));}}/>
         <button type="button" aria-label={'Increase '+line.description} disabled={c.busy} onClick={()=>stepCartQty(line.variantId,1)}>+</button>
        </div>
       </div>
      ))}
     </div>
     <div className="pos-total-box">
      <span>Estimated total ({totalCartQty} {totalCartQty===1?'item':'items'}{discountPreviewCentavos>0?` · −${money(discountPreviewCentavos)} discount`:''})</span>
      <strong>{money(netEstimate)}</strong>
     </div>
     {activeDiscounts.length>0&&canCart&&(
      <label>Discount (optional)
       <select aria-label="Apply discount rule" value={selectedDiscount} onChange={e=>setSelectedDiscount(e.target.value)}>
        <option value="">No discount</option>
        {activeDiscounts.map(d=><option key={str(d.ruleId)} value={str(d.ruleId)}>{str(d.code)} · {str(d.name)} ({typeof d.percentageBps==='number'&&d.percentageBps>0?`${(d.percentageBps/100).toFixed(0)}% off`:money(d.fixedCentavos)+' off'})</option>)}
       </select>
      </label>
     )}
     <Btn
      className="primary pos-full-btn"
      disabled={c.busy||!cart.length||s?.state!=='Open'||!canCart}
      onClick={()=>{
       const buildLines=()=>{
        for(const line of cart){
         const current=menu.data?.find(r=>r.variantId===line.variantId);
         if(!current||current.revisionId!==line.revision||typeof current.availableQuantity!=='number'||line.quantity>current.availableQuantity)throw Error('Refresh menu and revise stale or unavailable lines.');
        }
        return cart.map(({variantId,revision,quantity,modifierRevisionId,modifiers})=>({variantId,revision,quantity,...(modifierRevisionId?{modifierRevisionId,modifiers}:{})}));
       };
       const snapshotCart=(saleKey:string,discLabel?:string)=>{
        const snapLines=cart.map(line=>{
         const current=menu.data?.find(r=>r.variantId===line.variantId);
         const unit=typeof current?.unitCentavos==='number'?current.unitCentavos:0;
         return {description:current?str(current.description):line.description,quantity:line.quantity,unitCentavos:unit,lineTotalCentavos:unit*line.quantity};
        });
        const sub=snapLines.reduce((acc,x)=>acc+x.lineTotalCentavos,0);
        if(sub>0)confirmedPricingRef.current.set(saleKey,{lines:snapLines,subtotalCentavos:sub,discountLabel:discLabel});
       };
       if(selectedDiscount){
        const chosenRule=activeDiscounts.find(d=>str(d.ruleId)===selectedDiscount);
        const discLabel=chosenRule?`${str(chosenRule.name)} (${str(chosenRule.code)})`:'Discount';
        c.run(()=>{
         const nextSaleId=uid();
         submittedCart.current=nextSaleId;
         store(c.scope+'/cart-sale',nextSaleId);
         snapshotCart(nextSaleId,discLabel);
         return erp('confirm-priced-cart',{custody:custody(),saleId:nextSaleId,lines:buildLines(),channel:'Counter',customerId:null,discountRuleIds:[id(selectedDiscount)],discountApprovalId:null,pricingBusinessDate:null});
        });
        setSelectedDiscount('');
       }else{
        command('confirm-cart',()=>{
         const nextSaleId=uid();
         const body={custody:custody(),saleId:nextSaleId,lines:buildLines()};
         submittedCart.current=nextSaleId;
         store(c.scope+'/cart-sale',nextSaleId);
         snapshotCart(nextSaleId);
         return body;
        });
       }
      }}
     >
      Confirm order{netEstimate!==null?` · ${money(netEstimate)}`:''}
     </Btn>
     <div className="action-row">
      {qualification&&canCart&&<button type="button" className="secondary compact-btn" style={{flex:1}} disabled={c.busy} onClick={()=>setParkOpen(v=>!v)}>{parkOpen?'Hide park':'Park order'}</button>}
      <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setCart([]);setCartError('');}}>Clear</button>
     </div>
     {parkOpen&&qualification&&canCart&&(
      <div className="review-confirm-box" style={{marginTop:'4px'}}>
       <h3>Park draft (no stock reserved)</h3>
       <div className="form-stack">
        <label>Channel<select aria-label="Park channel" value={parkCh} onChange={e=>setParkCh(e.target.value)}><option value="DineIn">Dine-in</option><option value="Counter">Counter</option><option value="Takeout">Takeout</option></select></label>
        <Input label="Table (optional)" value={parkTable} set={setParkTable}/>
        <Input label="Notes (optional)" value={parkNotes} set={setParkNotes}/>
        <Btn disabled={c.busy||!cart.length} onClick={()=>{c.run(()=>erp('order-draft-park',{draftId:uid(),expectedVersion:null,channel:parkCh,tableLabel:parkTable.trim()||null,notes:parkNotes.trim()||null,lines:cart.map(({variantId,revision,quantity,modifierRevisionId,modifiers})=>({variantId,revision,quantity,...(modifierRevisionId?{modifierRevisionId,modifiers}:{})}))}),{title:'Order parked',onSuccess:()=>{setParkTable('');setParkNotes('');setParkOpen(false);}});}}>Save parked draft</Btn>
       </div>
      </div>
     )}
     {!isPopUpMode&&c.grant('sales','confirm-delivery')&&(
      <details className="form-stack" style={{marginTop:'6px',padding:'10px 12px',border:'1px solid var(--border)',borderRadius:'10px',background:'var(--bg-subtle, #f8f7f4)'}}>
       <summary style={{cursor:'pointer'}}><strong>Delivery order &amp; rider dispatch (optional)</strong></summary>
       <p className="muted">Server freezes the selected published delivery fee with the cart.</p>
       {deliveryRates.data?<Pick label="Delivery rate" rows={deliveryRates.data.filter(r=>r.enabled===true)} field="revisionId" display={r=>str(r.description)+' · '+money(r.feeCentavos)} value={deliveryRate} set={setDeliveryRate}/>:<Loading q={deliveryRates}/>}
       <Input label="Delivery recipient" value={recipient} set={setRecipient}/>
       <Input label="Delivery contact" value={contact} set={setContact}/>
       <Input label="Delivery address" value={address} set={setAddress}/>
       <p>Estimated delivery total: <strong>{money(estimate!==null&&typeof selectedRate?.feeCentavos==='number'&&Number.isSafeInteger(estimate+selectedRate.feeCentavos)?estimate+selectedRate.feeCentavos:null)}</strong></p>
       <Btn disabled={c.busy||!cart.length||s?.state!=='Open'||!selectedRate||!recipient.trim()||!contact.trim()||!address.trim()} onClick={()=>command('confirm-delivery',()=>{for(const line of cart){const current=menu.data?.find(r=>r.variantId===line.variantId);if(!current||current.revisionId!==line.revision||typeof current.availableQuantity!=='number'||line.quantity>current.availableQuantity)throw Error('Refresh menu and revise stale or unavailable lines.');}if(!selectedRate||recipient.trim().length>160||contact.trim().length>100||address.trim().length>500)throw Error('Review required recipient, contact and address.');const nextSaleId=uid();submittedCart.current=nextSaleId;store(c.scope+'/cart-sale',nextSaleId);return{custody:custody(),saleId:nextSaleId,lines:cart.map(({variantId,revision,quantity,modifierRevisionId,modifiers})=>({variantId,revision,quantity,...(modifierRevisionId?{modifierRevisionId,modifiers}:{})})),rateRevisionId:id(selectedRate.revisionId),recipient:recipient.trim(),contact:contact.trim(),address:address.trim()};})}>Confirm delivery order</Btn>
      </details>
     )}
    </>
   )}
  </div>
 );

 const rightRail=(
  <div className={'pos-right-rail'+(mobileCartOpen?' mobile-open':' mobile-collapsed')}>
   <div className="pos-mobile-sheet-close">
    <strong>{wizardOrder?'Order confirmed':order?'Review & pay':'Current order'}</strong>
    <button type="button" className="secondary compact-btn" onClick={()=>setMobileCartOpen(false)}>← Back to menu</button>
   </div>
   <section className="pos-rail-panel" aria-label="Single customer checkout">
    {receiptWizardSection??(receiptWizardSaleId?<div className="notice" role="status"><strong>PAYMENT SUCCESSFUL</strong><span>Loading authoritative receipt summary…</span></div>:(activeCheckoutSection??cartSection))}
   </section>
  </div>
 );

 const handoffPanel=(
  <Panel title="Ready for handoff">
   <Freshness q={orders}/>
   <p className="muted">{isDirectCounterPopUp?<>Paid <strong>Solo Pop-Up Bar</strong> orders appear here for <strong>1-tap handoff</strong> — no Kitchen Board step required.</>:<>Paid orders marked <strong>Ready</strong> by Kitchen Board appear here. Confirm handoff once physically handed to the customer.</>}</p>
   {handoffBlockReason&&(
    <div className="notice compact-notice" role="status" style={{marginBottom:'10px'}}>
     <strong>Handoff permission notice</strong>
     <span>{handoffBlockReason}</span>
    </div>
   )}
   {orders.data?readyCounterOrders.length>0?(
    <Table
      rows={readyCounterOrders.map(r=>({
       ...r,
       orderNum:formatOrderShortRef(r.saleId),
       itemsSummary:summarizeOrderItems(r),
       payBadge:`Paid ${money(r.paidCentavos)}`,
       prepState:humanStatus(r.state),
       readyAtFmt:fmtTime(r.readyAt),
      }))}
     cols={[['orderNum','Order'],['itemsSummary','Items'],['payBadge','Payment'],['prepState',isDirectCounterPopUp?'Order status':'Kitchen status'],['readyAtFmt',isDirectCounterPopUp?'Paid time':'Ready time']]}
     action={r=>(
      <Btn
       className="primary compact-btn"
       disabled={c.busy||!c.grant('sales','fulfill')}
       onClick={()=>command('fulfill',()=>({saleId:id(r.saleId),version:version(r.version)}),{title:'Order handed off'})}
      >
       Confirm handoff
      </Btn>
     )}
    />
   ):<EmptyState title="No orders waiting for handoff" message={isDirectCounterPopUp?'Paid Solo Pop-Up Bar orders appear here automatically for 1-tap handoff.':'Orders marked Ready by Kitchen Board appear here automatically.'}/>:<Loading q={orders}/>}
  </Panel>
 );

 const openAndParkedPanel=(
  <div className="thermal-stack">
   <Panel title="Unpaid & pending customer orders">
    <Freshness q={orders}/>
    <p className="muted">Unpaid or paused customer orders remain recoverable here without blocking new checkouts.</p>
    {orders.data?unpaidOrders.length>0?(
     <Table
       rows={unpaidOrders.map(r=>{
        const rem=typeof r.totalCentavos==='number'&&typeof r.paidCentavos==='number'?r.totalCentavos-r.paidCentavos:r.totalCentavos;
        const appr=approvals.data?.find(a=>a.action==='void'&&a.saleId===r.saleId&&a.saleVersion===r.version);
        return{
         ...r,
         orderNum:formatOrderShortRef(r.saleId),
         itemsSummary:summarizeOrderItems(r),
         remCentavos:rem,
         voidState:r.paidCentavos!==0?'Paid/Partial':appr?'Cancel approved':r.pendingExchange?'Recovery pending':'Needs manager approval to cancel',
        };
       })}
      cols={[['orderNum','Order'],['itemsSummary','Items'],['totalCentavos','Total',true],['remCentavos','Balance due',true],['voidState','Status']]}
      action={r=>{
       const appr=approvals.data?.find(a=>a.action==='void'&&a.saleId===r.saleId&&a.saleVersion===r.version);
       return(
        <div className="action-row">
         <button type="button" className="primary compact-btn" disabled={c.busy} onClick={()=>{const sid=id(r.saleId);setSaleId(sid);payingOrderIdRef.current=sid;setCancelOpen(false);setPosTab('sell');}}>
          Resume checkout
         </button>
         {appr&&r.paidCentavos===0&&!r.pendingExchange&&(
          <Btn
           className="danger compact-btn"
           disabled={c.busy||!canVoidUnpaid}
           onClick={()=>command('void-unpaid',()=>({custody:custody(),saleId:id(r.saleId),saleVersion:version(r.version),approvalId:id(appr.approvalId),reason:str(appr.reason)}),{title:'Order cancelled',critical:true,confirmTitle:`Cancel unpaid order #${str(r.saleId).slice(0,6).toUpperCase()}?`,confirmBody:`Reason: ${str(appr.reason)}. Releases reserved inventory once.`,confirmLabel:'Cancel unpaid order',confirmTone:'danger'})}
          >
           Confirm cancel unpaid
          </Btn>
         )}
        </div>
       );
      }}
     />
    ):<EmptyState title="No unpaid orders open" message="All confirmed orders in this shift are either paid, handed off, or cancelled."/>:<Loading q={orders}/>}
   </Panel>
   <OrderDraftsPanel c={c} cart={cart} menu={menu.data}/>
  </div>
 );

 const historyPanel=(
  <div className="thermal-stack">
   <Panel title="Shift sales history & authorized receipt reprints">
    <Freshness q={orders}/>
    <p className="muted">Completed, preparing, ready, fulfilled, and voided orders in the current shift. Original receipts are generated automatically on payment; reprints are audited and labeled REPRINT.</p>
    {orders.data?historyOrders.length>0?(
     <Table
      rows={historyOrders.map(r=>({
       ...r,
       orderNum:formatOrderShortRef(r.saleId),
       itemsSummary:summarizeOrderItems(r),
       tenderLabel:summarizeConfirmedTenders(tenders.data,r.saleId),
       lifeLabel:humanStatus(r.state),
       rcptRef:receiptReference(r)??(r.state==='Voided'?'Cancelled':'Recorded'),
      }))}
      cols={[['orderNum','Order'],['itemsSummary','Items'],['totalCentavos','Total',true],['tenderLabel','Payments'],['lifeLabel','Status'],['rcptRef','Receipt']]}
      action={r=>(
       <div className="action-row">
        {isOrderPaid(r)&&(
         <button
          type="button"
          className="secondary compact-btn"
          disabled={c.busy}
          onClick={async()=>{
           const res=await c.run(()=>erp('order-document-render',{printId:uid(),saleId:id(r.saleId),documentKind:'CustomerReceipt',reason:'Cashier sales history reprint'}));
           if(res){
            const copy=typeof res.result?.sequenceNumber==='number'?res.result.sequenceNumber:1;
            setHistoryPreview({order:r,reprintCopy:copy});
           }
          }}
         >
          Reprint Receipt
         </button>
        )}
        {qualification&&(
         <button
          type="button"
          className="secondary compact-btn"
          onClick={()=>{const sid=id(r.saleId);setPrintAuditSaleId(prev=>prev===sid?'':sid);}}
         >
          {printAuditSaleId===id(r.saleId)?'Hide print log':'Print log'}
         </button>
        )}
       </div>
      )}
     />
    ):<EmptyState title="No completed or voided orders yet" message="Paid and voided transactions appear here once completed."/>:<Loading q={orders}/>}
    {printAuditSaleId&&(
     <div className="notice" style={{marginTop:'12px'}}>
      <div className="panel-head">
       <strong>Order document print log · {formatOrderShortRef(printAuditSaleId)}</strong>
       <button type="button" className="secondary compact-btn" onClick={()=>setPrintAuditSaleId('')}>Close</button>
      </div>
      <Freshness q={orderPrints}/>
      {orderPrints.data?(
       orderPrints.data.length>0?(
        <Table
         rows={orderPrints.data.map(p=>({...p,kindLabel:humanActionName(p.documentKind),copyLabel:p.isReprint?'Reprint #'+str(p.sequenceNumber):'Original #'+str(p.sequenceNumber),printedAt:fmtTime(p.createdAt),printRef:shortCode(p.printId)}))}
         cols={[['kindLabel','Document'],['copyLabel','Copy'],['reason','Reason'],['printedAt','Recorded'],['printRef','Print ref']]}
        />
       ):<p className="muted">No document render or reprint entries recorded for this order yet.</p>
      ):<Loading q={orderPrints}/>}
     </div>
    )}
   </Panel>
   {historyPreview&&(
    <ReceiptPreviewModal
     open={!!historyPreview}
     onClose={()=>setHistoryPreview(null)}
     order={enrichOrderForReceipt(historyPreview.order)}
     tenders={(tenders.data??[]).filter(t=>t.saleId===historyPreview.order.saleId&&t.state==='Confirmed')}
     branchName={c.branchName}
     registerLabel={activeRegisterLabel||undefined}
     receiptRef={receiptReference(historyPreview.order)}
     footerNote={receiptFooterNote}
     defaultWidthMm={printerPaperWidth}
     isReprint={true}
     reprintCopy={historyPreview.reprintCopy}
     busy={c.busy}
     onQueueThermal={c.grant('sales','confirm-cart')&&typeof s?.terminalId==='string'&&s.terminalId.trim()?(kind)=>c.run(()=>erp(kind==='CustomerReceipt'?'customer-receipt-print':'kitchen-ticket-print',kind==='CustomerReceipt'?{jobId:uid(),saleId:id(historyPreview.order.saleId),terminalId:id(s.terminalId),reason:'History reprint copy'}:{jobId:uid(),saleId:id(historyPreview.order.saleId),terminalId:id(s.terminalId),station:null,reason:'History kitchen ticket reprint'})):undefined}
    />
   )}
  </div>
 );

 const exceptionsPanel=<div className="thermal-stack"><div className="operational-grid">{drawerOps.allowed&&<Panel title="Drawer movement and recovery"><Freshness q={drawerOps}/><p className="muted">Complete any pending cash movement before starting another. Only manager-approved movements can be initiated.</p>{drawerOps.data?<><h3>Cash movement history</h3><Table rows={drawerOps.data.map(r=>({...r,kindLabel:humanActionName(r.kind),stateLabel:humanStatus(r.state),journalShort:r.journalId?shortCode(r.journalId):'—',shiftLabel:s&&r.shiftId===s.shiftId?'Current shift':'Previous shift'}))} cols={[['kindLabel','Movement'],['amountCentavos','Amount',true],['reason','Reason'],['shiftLabel','Shift'],['stateLabel','Status'],['journalShort','Journal ref']]} action={r=>r.state==='Pending'?<Btn disabled={c.busy||s?.state!=='Open'||r.shiftId!==s?.shiftId||r.shiftVersion!==s?.version} onClick={()=>command('drawer-operation-complete',()=>({custody:custody(),operationId:id(r.operationId)}),{title:'Complete existing drawer movement',critical:true,confirmTitle:`Confirm ${humanActionName(r.kind)} (${money(r.amountCentavos)}) occurred?`,confirmBody:operational?'Attest the original cash movement already occurred exactly once. Do not repeat the movement.':'Attest the existing synthetic movement only, without repeating cash handling.',confirmLabel:'Complete movement'})}>Complete existing movement</Btn>:null}/>{approvals.data?<><h3>Approved drawer movements</h3><Freshness q={approvals}/><Table rows={movementApprovals.map(r=>({...r,expiresAtFmt:fmtTime(r.expiresAt)}))} displayCell={movementCell} cols={[['kind','Movement'],['amountCentavos','Amount',true],['reason','Approved reason'],['expiresAtFmt','Expires']]} action={r=><Btn disabled={c.busy||s?.state!=='Open'||!c.grant('sales','drawer-operation-intent')||drawerOps.data?.some(d=>d.state==='Pending')} onClick={()=>command('drawer-operation-intent',()=>({custody:custody(),operationId:id(r.operationId),kind:str(r.kind),amountCentavos:version(r.amountCentavos),approvalId:id(r.approvalId),reason:str(r.reason)}),{title:'Begin approved drawer movement',critical:true,confirmTitle:`Start ${humanActionName(r.kind)} (${money(r.amountCentavos)})?`,confirmBody:operational?'Record the exact approved movement intent before physical cash handling. Do not move cash twice.':'Record this exact approved synthetic movement intent without moving cash twice.',confirmLabel:'Begin movement'})}>Begin approved movement</Btn>}/></>:<Loading q={approvals}/>}</>:<Loading q={drawerOps}/>}</Panel>}{(refundApprovals.allowed||refundPending.allowed)&&<Panel title="Approved reversal and recovery"><p className="muted">Start or complete manager-approved order reversals here.</p>{refundPending.allowed&&<><h3>Pending reversals</h3>{refundPending.data?refundPending.data.length?refundPending.data.map(row=><div className="notice" key={id(row.approvalId)}><RefundSummary command={row.command as Row}/><Btn disabled={c.busy||s?.state!=='Open'||row.shiftVersion!==s?.version} onClick={()=>refundCommand(row,true,{title:'Complete full reversal',critical:true,confirmTitle:'Complete pending order reversal?',confirmBody:operational?'Confirm ALL original-channel effects already occurred exactly once. Do not repeat payout.':'Synthetic qualification only: confirm ALL original-channel effects occurred once.',confirmLabel:'Complete reversal'})}>Complete existing full reversal</Btn></div>):<p className="muted">No pending reversals.</p>:<Loading q={refundPending}/>}</>}{refundApprovals.allowed&&<><h3>Approved reversals</h3>{refundApprovals.data?refundApprovals.data.length?refundApprovals.data.map(row=><div className="notice" key={id(row.approvalId)}><RefundSummary command={row.command as Row}/><span>Approval expires {fmtTime(row.expiresAt)}</span><Btn disabled={c.busy||pendingMixed||s?.state!=='Open'||!refundPending.data} onClick={()=>refundCommand(row,false,{title:'Begin approved reversal',critical:true,confirmTitle:'Begin approved full order reversal?',confirmBody:operational?'Record the approved full reversal intent before any physical or provider refund. Do not repeat any refund.':'Persist exact refund intent before any external payout.',confirmLabel:'Begin reversal'})}>Begin approved full reversal</Btn></div>):<p className="muted">No approved reversals waiting.</p>:<Loading q={refundApprovals}/>}</>}</Panel>}</div>{qualification&&<CashierExpenseRequests {...c} mode="cashier"/>}{qualification&&(additionalFundings.allowed||shiftCashTransfers.allowed)&&(()=>{const regLabel=(did:unknown)=>{const reg=registers.data?.find(x=>x.drawerId===did);return reg?registerName(reg):'Register '+shortCode(did);};return <div className="operational-grid"><Panel title="Approved opening float additions"><Freshness q={additionalFundings}/>{additionalFundings.data?additionalFundings.data.length>0?<Table rows={additionalFundings.data.map(r=>({...r,registerLabel:regLabel(r.drawerId),statusLabel:r.consumedByShiftId?'Applied to shift':'Ready at next shift open'}))} cols={[['registerLabel','Register'],['amountCentavos','Amount',true],['reason','Reason'],['statusLabel','Status']]}/>:<EmptyState title="No additional opening fundings" message="Manager-approved extra float allocations appear here."/>:<Loading q={additionalFundings}/>}</Panel><Panel title="Verified shift-to-shift cash transfers"><Freshness q={shiftCashTransfers}/>{shiftCashTransfers.data?shiftCashTransfers.data.length>0?<Table rows={shiftCashTransfers.data.map(r=>({...r,registerLabel:regLabel(r.drawerId),statusLabel:r.acceptedByShiftId?'Accepted by successor':'Pending next shift'}))} cols={[['registerLabel','Register'],['amountCentavos','Amount',true],['evidenceReference','Evidence'],['statusLabel','Status']]}/>:<EmptyState title="No pending or recent shift cash transfers" message="Verified closing drawer carry-overs between shifts appear here."/>:<Loading q={shiftCashTransfers}/>}</Panel></div>;})()}</div>;

 const shiftTabContent=(
  <div className="thermal-stack">
   {lifecycleSnapshot.currentState==='ACTIVE'?(
    <>
     {shiftPanel}
     {qualification&&<ShiftObligationHandoverPanel c={c} shift={s}/>}
    </>
   ):lifecycleSnapshot.currentState==='PAUSED'?(
    pausedLockPanel
   ):closeStep!=='NONE'?(
    progressiveClosePanel
   ):(
    <>
     {lastClosedSummaryCard}
     {justClosedShift&&!lastClosedSummary&&(
      <ShiftCloseThermalPanel
       branch={c.branch}
       effective={c.effective}
       view="latest-only"
       footerNote={receiptFooterNote}
       registers={registers.data}
       rev={c.rev}
       last={c.last}
       busy={c.busy}
       run={c.run}
       onError={c.onError}
       compact
      />
     )}
     {shiftPanel}
    </>
   )}
   <div className="action-row" style={{justifyContent:'space-between'}}>
    <span className="muted" style={{fontSize:'13px'}}>Need past shift close receipts or the thermal print queue?</span>
    <button type="button" className="secondary compact-btn" onClick={()=>setPosTab('shift-records')}>
     Open Shift Receipts &amp; Queue →
    </button>
   </div>
  </div>
 );

 const shiftRecordsPanel=(
  <ShiftCloseThermalPanel
   branch={c.branch}
   effective={c.effective}
   terminalId={s?.terminalId?String(s.terminalId):undefined}
   view="history-and-queue"
   footerNote={receiptFooterNote}
   registers={registers.data}
   rev={c.rev}
   last={c.last}
   busy={c.busy}
   run={c.run}
   onError={c.onError}
  />
 );

 const openAndParkedBadge=(unpaidOrders.length+(parkedDrafts.data?.length??0))||undefined;
 const ordersGroupBadge=(readyCounterOrders.length+unpaidOrders.length+(parkedDrafts.data?.length??0))||undefined;
 const moreGroupBadge=(movementApprovals.length+(refundPending.data?.length??0))||undefined;

 const shiftTabBadge=
  lifecycleSnapshot.currentState==='ACTIVE'?'Open':
  lifecycleSnapshot.currentState==='PAUSED'?'Paused':
  lifecycleSnapshot.currentState==='CLOSING_BLIND_COUNT'?'Blind count':
  lifecycleSnapshot.currentState==='CLOSING_RECONCILIATION'?'Reconcile':
  lifecycleSnapshot.currentState==='CLOSING_AUTHORIZATION'?'Auth needed':
  'Closed';

 const posCategories:SubnavCategory[]=[
  {
   id:'counter',
   label:'Counter',
   badge:totalCartQty||undefined,
   items:[{id:'sell',label:'Sell & Tender',badge:totalCartQty||undefined}],
  },
  {
   id:'orders',
   label:'Orders',
   badge:ordersGroupBadge,
   items:[
    {id:'handoff',label:'Ready for Handoff',badge:readyCounterOrders.length||undefined},
    {id:'open-orders',label:'Open & Parked',badge:openAndParkedBadge},
    {id:'history',label:'Sales History',badge:historyOrders.length||undefined},
   ],
  },
  {
   id:'my-shift',
   label:'My shift',
   badge:shiftTabBadge,
   items:[{id:'shift',label:'Shift & Close',badge:shiftTabBadge}],
  },
  {
   id:'more',
   label:'More',
   badge:moreGroupBadge,
   items:[
    {id:'shift-records',label:'Shift Receipts & Queue'},
    {id:'exceptions',label:'Expenses & Reversals',badge:moreGroupBadge},
   ],
  },
 ];

 function renderPosDest(){
  if(unpaired&&posTab!=='shift-records'){
   return (
    <div className="thermal-stack">
     <div className="lifecycle-lock-banner closed" role="status">
      <div>
       <strong>Counter pairing required</strong>
       <p style={{margin:'4px 0 0',fontWeight:600}}>This browser is not paired to a counter register</p>
       <p className="muted" style={{margin:'4px 0 0'}}>Paste an owner-issued 5-minute pairing code above or open Terminals &amp; pairing to unlock shift custody and counter sales.</p>
      </div>
      <a href="#/devices" className="secondary-link-btn">Open Terminals &amp; pairing →</a>
     </div>
     <InlineGuide
      title="How a cashier shift works"
      steps={[
       'Pair browser: Paste a 5-minute pairing code from your Owner or Manager above to link this browser to a cash register.',
       'Open shift: Count your starting cash float and unlock the counter.',
       'Serve & blind close: Ring orders, hand off ready drinks, and count physical cash before seeing expected cash.',
      ]}
      nextLinks={[
       {label:'Open Terminals & pairing',href:'#/devices'},
       {label:'Kitchen board',href:'#/kitchen'},
      ]}
     />
    </div>
   );
  }
  switch(posTab){
   case 'handoff':return handoffPanel;
   case 'open-orders':return openAndParkedPanel;
   case 'history':return historyPanel;
   case 'shift':return shiftTabContent;
   case 'shift-records':return shiftRecordsPanel;
   case 'exceptions':return exceptionsPanel;
   default:
    if(!isCounterUnlocked)return lockedCounterView;
    return (
     <>
      <div className="pos-workspace-grid">{catalogPanel}{rightRail}</div>
      {!mobileCartOpen&&(cart.length>0||!!order||!!wizardOrder)&&(
       <div className="pos-mobile-cart-bar" role="region" aria-label="Mobile order summary">
        <div>
         <small>{wizardOrder?'Payment confirmed':order?`Order #${str(order.saleId).slice(0,6).toUpperCase()}`:`${totalCartQty} ${totalCartQty===1?'item':'items'} in cart`}</small>
         <strong>{wizardOrder?money(wizardOrder.totalCentavos):order?money(remaining??order.totalCentavos):money(netEstimate)}</strong>
        </div>
        <button type="button" onClick={()=>setMobileCartOpen(true)}>
         {wizardOrder?'View receipt':order?'Continue payment':'View order & pay'}
        </button>
       </div>
      )}
     </>
    );
  }
 }

 const [pairToken,setPairToken]=useState(''),[pairBusy,setPairBusy]=useState(false),[pairErr,setPairErr]=useState('');
 async function pairInline(){
  const raw=pairToken.trim();
  const match=/^([a-f0-9-]{36})\.([a-f0-9]{64})$/i.exec(raw);
  if(!match){setPairErr('Enter the complete one-time pairing code issued by your manager.');return;}
  setPairBusy(true);setPairErr('');
  try{
   await change<void>(`/platform/branches/${encodeURIComponent(c.branch)}/devices/pair`,'POST',{deviceId:id(match[1]),code:match[2]});
   setPairToken('');
   c.refresh();
  }catch(e){setPairErr(reason(e));}finally{setPairBusy(false);}
 }

 return (
  <div className="thermal-stack">
   {shift.error&&(isPairingError?(
    <section className="setup-welcome-banner" role="region" aria-label="Contextual terminal pairing">
     <div className="setup-welcome-copy">
      <h2>Pair this counter browser to a register</h2>
      <p>Ask your branch owner or manager to issue a 5-minute pairing code in <strong>Terminals &amp; pairing</strong> for your account and counter register{c.grant('platform','device.pair')?', then paste it below to unlock shift custody and counter sales.':' (after pairing, click Refresh data).'}</p>
      {pairErr&&<p role="alert" className="field-error">{pairErr}</p>}
     </div>
     {c.grant('platform','device.pair')&&(
      <div className="setup-welcome-actions">
       <input aria-label="One-time pairing credential" name="pos_one_time_pairing_code" type="text" autoComplete="off" spellCheck={false} data-lpignore="true" placeholder="Paste 5-minute pairing code…" value={pairToken} onChange={e=>setPairToken(e.target.value)} disabled={pairBusy}/>
       <button type="button" className="primary compact-btn" disabled={pairBusy||!pairToken.trim()} onClick={()=>void pairInline()}>{pairBusy?'Pairing…':'Pair this browser'}</button>
       <a href="#/devices" className="secondary-link-btn">Pairing guide</a>
      </div>
     )}
    </section>
   ):(
    <div className="notice" role="alert" style={{borderLeft:'4px solid #b45309',background:'#fffbeb'}}>
     <div className="panel-head" style={{marginBottom:0}}>
      <div>
       <strong>Shift status temporarily unavailable</strong>
       <div className="muted" style={{fontSize:'13px'}}>{shift.error}</div>
      </div>
      <button type="button" className="secondary compact-btn" onClick={()=>c.refresh()}>Retry shift status</button>
     </div>
    </div>
   ))}
   {readyAlerts.length>0&&(
    <div className="notice" role="status" aria-live="polite" style={{borderLeft:'4px solid #15803d',background:'#f0fdf4'}}>
     <div className="panel-head" style={{marginBottom:0}}>
      <div>
       <strong>Order Ready for handoff: {readyAlerts.map(a=>`#${a.saleId.slice(0,6).toUpperCase()}`).join(', ')}</strong>
       <div className="muted" style={{fontSize:'13px'}}>{readyAlerts.map(a=>`${a.description} (${fmtTime(a.readyAt)})`).join(' · ')}</div>
      </div>
      <div className="action-row">
       <button type="button" className="primary compact-btn" onClick={()=>{setPosTab('handoff');window.location.hash='#/pos/handoff';}}>Go to Handoff</button>
       <button type="button" className="secondary compact-btn" onClick={()=>setReadyAlerts([])}>Dismiss</button>
      </div>
     </div>
    </div>
   )}
   {!unpaired&&<div className={'pos-shift-bar'+(isPopUpMode?' popup-mode':'')+(lifecycleSnapshot.currentState==='CLOSED'?' closed':lifecycleSnapshot.currentState==='PAUSED'?' paused':closeStep!=='NONE'?' closing':'')}>
    <div style={{display:'flex',flexWrap:'wrap',alignItems:'center',gap:'8px'}}>
     <span className={'mode-pill '+(isPopUpMode?'mode-popup':'mode-store')}>
      {isPopUpMode?'Pop-Up Mode':'Store Mode'}
     </span>
     <strong>{s?`${activeRegisterLabel} · ${lifecycleSnapshot.stateLabel} (${str(s.businessDate)})`:lifecycleSnapshot.stateLabel}</strong>
     {isPopUpMode&&activeStockLocationName&&<span className="muted">· Sub-inventory: {activeStockLocationName}{activeStallVenue?` (${activeStallVenue})`:''}</span>}
     <span className="muted">{lifecycleSnapshot.blindPhase?' · Blind count confidentiality active':lifecycleSnapshot.operationalSurface==='UNLOCKED'?' · Counter unlocked':' · Counter locked'}</span>
    </div>
    <div className="lifecycle-shift-actions">
     {isPopUpMode&&<a href="#/fulfillment/popups" className="secondary-link-btn compact-btn">Stall stock →</a>}
     {!isPopUpMode&&qualification&&hasPopUpRegisters&&lifecycleSnapshot.currentState==='CLOSED'&&<a href="#/fulfillment/popups" className="secondary-link-btn compact-btn">Pop-Up Stalls →</a>}
     {lifecycleSnapshot.currentState==='CLOSED'&&posTab!=='sell'&&<button type="button" className="primary compact-btn" onClick={()=>setPosTab('sell')}>Open Shift</button>}
     {lifecycleSnapshot.currentState==='ACTIVE'&&canPerformAction(lifecycleSnapshot,'PAUSE_SHIFT')&&(
      <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setPauseReason('Lunch break');setPauseDialogOpen(true);}}>Pause Shift</button>
     )}
     {lifecycleSnapshot.currentState==='ACTIVE'&&canPerformAction(lifecycleSnapshot,'INITIATE_CLOSE')&&(
      <button type="button" className="primary compact-btn" disabled={c.busy} onClick={()=>{setCloseReason('End of shift');setIsEmergencyOutage(false);setInitiateCloseOpen(true);}}>Close Shift…</button>
     )}
     {lifecycleSnapshot.currentState==='PAUSED'&&canPerformAction(lifecycleSnapshot,'RESUME_SHIFT')&&(
      <Btn className="primary compact-btn" disabled={c.busy} onClick={()=>command('resume',()=>({custody:custody()}),{title:'Resume shift'})}>Resume Shift</Btn>
     )}
     {closeStep!=='NONE'&&posTab!=='sell'&&posTab!=='shift'&&(
      <button type="button" className="primary compact-btn" onClick={()=>setPosTab('sell')}>Continue Closeout</button>
     )}
    </div>
   </div>}
   <Subnav categories={posCategories} activeId={posTab} baseRoute="pos" onSelect={setPosTab} ariaLabel="Point of sale sections"/>
   {renderPosDest()}

   <Dialog
    open={pauseDialogOpen&&lifecycleSnapshot.currentState==='ACTIVE'}
    onClose={()=>setPauseDialogOpen(false)}
    title="Pause active shift"
    subtitle="Locks counter orders and payments until you resume this shift"
    size="sm"
   >
    <div className="form-stack" style={{marginTop:0}}>
     <div className="action-row">
      {['Lunch break','Short break','Shift check'].map(preset=>(
       <button key={preset} type="button" className={pauseReason===preset?'primary compact-btn':'secondary compact-btn'} onClick={()=>setPauseReason(preset)}>{preset}</button>
      ))}
     </div>
     <Input label="Pause reason" value={pauseReason} set={setPauseReason} placeholder="e.g. Lunch break"/>
     <div className="action-row" style={{justifyContent:'flex-end'}}>
      <button type="button" className="secondary" onClick={()=>setPauseDialogOpen(false)}>Cancel</button>
      <Btn
       className="primary"
       disabled={c.busy||!pauseReason.trim()}
       onClick={()=>command('pause',()=>({custody:custody(),reason:pauseReason.trim()}),{title:'Pause shift',onSuccess:()=>setPauseDialogOpen(false)})}
      >
       Confirm pause
      </Btn>
     </div>
    </div>
   </Dialog>

   <Dialog
    open={initiateCloseOpen&&(lifecycleSnapshot.currentState==='ACTIVE'||lifecycleSnapshot.currentState==='PAUSED')}
    onClose={()=>setInitiateCloseOpen(false)}
    title="Start guided shift closeout"
    subtitle="Locks the counter immediately and opens the blind cash count step"
    size="md"
   >
    <div className="form-stack" style={{marginTop:0}}>
     {unpaidOrders.length>0&&(
      <div className="notice compact-notice" role="alert" style={{marginBottom:0}}>
       <strong>{unpaidOrders.length} unpaid order{unpaidOrders.length===1?'':'s'} still open</strong>
       <span>Collect payment or cancel unpaid orders before starting shift closeout.</span>
       <button type="button" className="secondary compact-btn" onClick={()=>{setInitiateCloseOpen(false);setPosTab('open-orders');}}>Review Open &amp; Parked</button>
      </div>
     )}
     {qualification&&closingPolicy?.enabled===true&&(
      <div className="notice compact-notice" style={{marginBottom:0}}>
       <strong>Closing disposition rule</strong>
       <span>{closingDispositionGuidance(str(closingPolicy.mode),money(closingPolicy.retainedFloatCentavos))} Every applied drop requires independent recipient acknowledgment.</span>
      </div>
     )}
     <div className="action-row">
      {['End of shift','Shift handover','Lunch handover','Emergency outage'].map(preset=>(
       <button key={preset} type="button" className={closeReason===preset?'primary compact-btn':'secondary compact-btn'} onClick={()=>{setCloseReason(preset);setIsEmergencyOutage(preset==='Emergency outage');}}>{preset}</button>
      ))}
     </div>
     <Input label="Close reason" value={closeReason} set={setCloseReason} placeholder="e.g. End of shift"/>
     <label className={'check-card'+(isEmergencyOutage?' checked':'')}>
      <input type="checkbox" checked={isEmergencyOutage} onChange={e=>setIsEmergencyOutage(e.target.checked)}/>
      <span className="check-card-copy"><span className="check-card-label">Emergency outage closeout</span></span>
     </label>
     <div className="action-row" style={{justifyContent:'flex-end'}}>
      <button type="button" className="secondary" onClick={()=>setInitiateCloseOpen(false)}>Cancel</button>
      <Btn
       className="primary"
       disabled={c.busy||unpaidOrders.length>0||pendingMixed||!closeReason.trim()}
       onClick={()=>command('initiate-close',()=>({custody:custody(),reason:closeReason.trim(),isEmergencyOutage}),{title:'Start guided shift closeout',onSuccess:()=>{setInitiateCloseOpen(false);setPosTab('sell');}})}
      >
       Lock counter &amp; start blind count
      </Btn>
     </div>
    </div>
   </Dialog>
  </div>
 );
}

function ShiftObligationHandoverPanel({c,shift}:{c:Context;shift:Row|null|undefined}){
 const handovers=useRead<Row[]>(c,'erp',qualification?'shift-obligation-handovers?limit=30&offset=0':'','shift.read',true,'sales');
 const drafts=useRead<Row[]>(c,'erp',qualification?'order-drafts?state=Parked&limit=50&offset=0':'','menu.read',false,'sales');
 const tables=useRead<Row[]>(c,'erp',qualification?'cafe-tables?limit=50&offset=0':'','menu.read',false,'sales');
 const [kind,setKind]=useState<'ParkedDraft'|'TableOccupancy'>('ParkedDraft'),[refId,setRefId]=useState(''),[notes,setNotes]=useState('');
 if(!qualification||!c.grant('sales','shift.read'))return null;
 const choices=kind==='ParkedDraft'?(drafts.data??[]).map(d=>({id:id(d.draftId),label:`${str(d.channel)} · ${str(d.tableLabel||'No table')} · ${str(d.notes||'Parked draft')}`})):(tables.data??[]).filter(t=>t.status==='Occupied').map(t=>({id:id(t.tableId),label:`${str(t.label)} (${str(t.seats)} seats · Occupied)`}));
 return <Panel title="Shift obligation handover"><p className="muted">Hand over active parked drafts or occupied tables cleanly to a successor shift with immutable cashier lineage and duplicate fencing.</p><Freshness q={handovers}/>{shift&&(shift.state==='Open'||shift.state==='Counted')&&c.grant('sales','close')&&<div className="form-stack"><div className="action-row"><label>Obligation kind<select value={kind} onChange={e=>{setKind(e.target.value as 'ParkedDraft'|'TableOccupancy');setRefId('');}}><option value="ParkedDraft">Active parked draft</option><option value="TableOccupancy">Occupied cafe table</option></select></label><label>Select active obligation<select value={refId} onChange={e=>setRefId(e.target.value)}><option value="">Choose obligation…</option>{choices.map(x=><option key={x.id} value={x.id}>{x.label}</option>)}</select></label></div><Input label="Handover notes" value={notes} set={setNotes}/><Btn disabled={c.busy||!refId||!notes.trim()} onClick={()=>c.run(()=>erp('shift-obligation-handover',{handoverId:uid(),originShiftId:id(shift.shiftId),obligationKind:kind,obligationRefId:id(refId),notes:notes.trim()}))}>Record shift obligation handover</Btn></div>}{handovers.data?<Table rows={handovers.data.map(r=>({...r,kindLabel:humanActionName(r.obligationKind),stateLabel:humanStatus(r.state)}))} cols={[['kindLabel','Kind'],['originBusinessDate','Origin date'],['stateLabel','Status'],['notes','Notes']]} action={shift&&shift.state==='Open'&&c.grant('sales','confirm-cart')?r=>r.state==='PendingAssumption'&&r.originShiftId!==shift.shiftId?<Btn disabled={c.busy} onClick={()=>c.run(()=>erp('shift-obligation-assume',{handoverId:id(r.handoverId),successorShiftId:id(shift.shiftId),notes:'Assumed by active successor shift'}))}>Assume obligation</Btn>:null:undefined}/>:<Loading q={handovers}/>}</Panel>;
}
