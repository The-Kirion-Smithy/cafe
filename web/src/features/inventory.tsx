import {QueueDecision} from './contextual-decisions';
import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useState} from 'react';
import {reason} from '../iam';
import {erp,uid,id,version,cents,quantity,money,type Row} from '../qualification-api';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {Wizard,type WizardStep} from '../ui/Wizard';
import type {TransactionMeta} from '../ui/TransactionOutcome';
import {ConfirmDialog,Dialog} from '../ui/Dialog';
import {InlineGuide} from '../ui/GuideDrawer';
import {CheckCard} from '../ui/FormControls';
import {humanPosting,humanStatus,shortCode} from '../ui/Humanize';
import {InvoiceMatch} from './invoice-match';
import {unitText,alternateUnits,enteredQuantity,formatBatchHeadline,standardUnitSubmissionQualified,type PurchaseDraft} from './inventory-models';
import { useRead, str, bounded, Panel, Freshness, Pick, stockAmount, baseUnit, Input, Btn, Loading, EmptyState, StatStrip, Table, stockCells, useErpPages, rowId, MoreRecords, businessDate, Receivables } from '../qualification-shared';
import type { Context } from '../qualification-shared';

function UnitSelect({label,base,value,set,disabled=false}:{label:string;base:unknown;value:string;set:(v:string)=>void;disabled?:boolean}){
 const options=alternateUnits(base);
 return <label>{label}<select aria-label={label} value={value} disabled={disabled||!standardUnitSubmissionQualified||!options.length} onChange={e=>set(e.target.value)}><option value="">Base unit · {unitText(base)}</option>{options.map(x=><option key={x} value={x}>{x}</option>)}</select><small className="muted">{standardUnitSubmissionQualified?'Server normalizes the submitted quantity.':'Using base unit.'}</small></label>;
}

const key=(r:Row)=>({locationId:id(r.locationId),itemId:id(r.itemId)});

const stockRowId=(r:Row)=>id(r.locationId)+'/'+id(r.itemId);

const ITEM_TYPE_OPTIONS:[string,string][]=[
 ['ingredient','Raw ingredient'],
 ['packaged_retail','Packaged / ready-to-sell'],
 ['packaging','Cups & packaging'],
 ['supply','Operating supply'],
];
const ITEM_TYPE_LABELS:Record<string,string>=Object.fromEntries(ITEM_TYPE_OPTIONS);
const ITEM_CATEGORIES=[
 'Coffee & Tea',
 'Dairy & Milk',
 'Syrups & Sauces',
 'Pastries & Bakery',
 'Food & Kitchen',
 'Cups & Packaging',
 'Retail & Bottled',
 'Cleaning & Supplies',
];
const QUICK_ITEM_PRESETS:{label:string;unit:string;itemType:string;category:string}[]=[
 {label:'Coffee beans',unit:'g',itemType:'ingredient',category:'Coffee & Tea'},
 {label:'Milk / dairy',unit:'ml',itemType:'ingredient',category:'Dairy & Milk'},
 {label:'Syrup / sauce',unit:'ml',itemType:'ingredient',category:'Syrups & Sauces'},
 {label:'Pastry / food',unit:'each',itemType:'packaged_retail',category:'Pastries & Bakery'},
 {label:'Bottled / retail',unit:'each',itemType:'packaged_retail',category:'Retail & Bottled'},
 {label:'Cups & lids',unit:'each',itemType:'packaging',category:'Cups & Packaging'},
];
const ADJUST_REASON_PRESETS:Record<'waste'|'count'|'transfer',string[]>={
 waste:['Spilled / drink remake','Expired / spoiled','Damaged packaging'],
 count:['End-of-day physical count','Morning opening check','Weekly bar count'],
 transfer:['Restocked main bar','Moved to cold storage','Kitchen prep transfer'],
};


function StockOperations({c,mode}:{c:Context;mode:'count'|'movement'}){
 const own=useRead<Row[]>(c,'erp','stock-operations','stock_manage',true),queue=useRead<Row[]>(c,'erp','stock-approval-queue','approve_finance',true),stock=useRead<Row[]>(c,'erp','stock','stock_read',true),items=useRead<Row[]>(c,'erp','items','stock_read'),locations=useRead<Row[]>(c,'erp','locations','stock_read'),receipts=useRead<Row[]>(c,'erp','receiving-reports','procurement_read'),orders=useRead<Row[]>(c,'erp','purchase-orders','procurement_read');
 const returnRecoveries=useRead<Row[]>(c,'erp',qualification&&mode==='movement'?'return-recoveries?limit=50&offset=0':'','stock_read',false);
 const [kind,setKind]=useState(mode==='count'?'count':'waste'),[source,setSource]=useState(''),[destination,setDestination]=useState(''),[receipt,setReceipt]=useState(''),[qty,setQty]=useState(''),[day,setDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[why,setWhy]=useState('');
 const [reqOpen,setReqOpen]=useState(false);
 useEffect(()=>{setKind(mode==='count'?'count':'waste');setSource('');setDestination('');setReceipt('');setQty('');setReqOpen(false);},[mode]);
 const activeItemIds=new Set((items.data??[]).filter(i=>i.active===true).map(i=>str(i.itemId)));
 const activeLocationIds=new Set((locations.data??[]).filter(l=>l.active===true).map(l=>str(l.locationId)));
 const rows:Row[]=(stock.data??[]).filter(r=>activeItemIds.has(str(r.itemId))&&activeLocationIds.has(str(r.locationId))).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId)}));
 const item=(v:unknown)=>str(items.data?.find(x=>x.itemId===v)?.name??v),location=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
 const sourceRow=rows.find(r=>r.selection===source),destinationRow=rows.find(r=>r.selection===destination);
 const relatedReceipts=(receipts.data??[]).filter(r=>orders.data?.some(o=>o.orderId===r.orderId&&o.itemId===sourceRow?.itemId&&o.locationId===sourceRow?.locationId));
 const chosenReceipt=relatedReceipts.find(r=>r.receiptId===receipt);
 function command(){if(!sourceRow||!day||!why.trim())throw Error('Select current stock, business date and reason.');if(!/^\d{4}-\d{2}-\d{2}$/.test(day))throw Error('Invalid business date.');const amount=kind==='supplier_return'?chosenReceipt?.quantity:kind==='count'&&/^0(?:\.0{1,6})?$/.test(qty)?0:quantity(qty);if(typeof amount!=='number'||!Number.isFinite(amount))throw Error('Choose an original receipt or quantity.');if(typeof sourceRow.onHand!=='number'||typeof sourceRow.available!=='number')throw Error('Authoritative quantity unavailable.');const removal=kind==='count'?sourceRow.onHand-amount:amount;if(removal<0)throw Error('Positive count variance has no approved valuation policy.');if(removal>sourceRow.available)throw Error('Reserved and allocated stock cannot be removed.');if(kind==='transfer'&&(!destinationRow||destinationRow.itemId!==sourceRow.itemId||destinationRow.locationId===sourceRow.locationId))throw Error('Select an existing distinct destination balance for the same item.');return{sourceId:uid(),requestId:uid(),approvalId:uid(),kind,key:key(sourceRow),expectedVersion:version(sourceRow.version),quantity:amount,destinationLocationId:kind==='transfer'?id(destinationRow?.locationId):null,expectedDestinationVersion:kind==='transfer'?version(destinationRow?.version):null,receiptId:kind==='supplier_return'?id(chosenReceipt?.receiptId):null,businessDate:day,reason:bounded(why,160)};}
 function show(allRows:Row[]):Row[]{return allRows.map(r=>{const x=r.command as Row;const k=x.key as Row;return{...r,kind:x.kind,kindLabel:humanStatus(x.kind),stateLabel:humanStatus(r.state),item:item(k.itemId),location:location(k.locationId),destination:x.destinationLocationId?location(x.destinationLocationId):'—',quantity:x.quantity,quantityLabel:stockAmount(x.quantity,baseUnit(items.data,k.itemId)),version:x.expectedVersion,destinationVersion:x.expectedDestinationVersion,businessDate:x.businessDate,reason:x.reason,receiptId:x.receiptId};}).filter(r=>mode==='count'?r.kind==='count':r.kind!=='count');}
 const title=mode==='count'?'Physical stock count & variance':'Waste, transfers & supplier returns';
 const desc=mode==='count'?'Record actual physical stock counts. Only active ingredients and active storage locations are eligible.':'Record spoilage waste, transfers between active locations, or full original supplier returns.';
 return <>{(own.allowed||queue.allowed)&&<Panel title={title} subtitle={desc} action={own.allowed&&<Btn disabled={c.busy} onClick={()=>setReqOpen(true)}>{mode==='count'?'+ Request stock count':'+ Record waste, transfer or return'}</Btn>}>
  {own.allowed&&<section aria-label="My stock requests"><Freshness q={own}/><h3>My pending &amp; approved requests</h3>{own.data?(show(own.data).length>0?<Table rows={show(own.data)} displayCell={stockCells(items.data,['quantity'],r=>((r.command as Row).key as Row).itemId)} cols={[['kindLabel','Operation'],['item','Item'],['location','Source'],['destination','Destination'],['quantity','Quantity'],['stateLabel','Status'],['reason','Reason']]} action={r=>r.state==='approved'?<Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('post-stock-operation',r.command as Row),{critical:true,confirmTitle:'Post approved stock adjustment?',confirmBody:`Post ${humanStatus(r.kind)} of ${str(r.item)} (${str(r.quantity)}) at ${str(r.location)}? Server will check live stock versions and post accounting.`,confirmLabel:'Post adjustment'})}>Post approved</Btn>:r.state==='approval_stale'?<span className="muted" style={{fontSize:'12px'}}>Approver signed out — submit a new request</span>:null}/>:<EmptyState title={mode==='count'?'No count requests yet':'No stock movement requests yet'} message={mode==='count'?'Click + Request stock count to submit a physical count for independent review.':'Click + Record waste, transfer or return to request a controlled stock movement.'}/>):<Loading q={own}/>}</section>}
  {queue.allowed&&<section aria-label="Independent stock approval queue" style={{marginTop:'16px'}}><h3>Manager approval queue</h3><Freshness q={queue}/>{queue.data?(show(queue.data).length>0?<Table rows={show(queue.data)} displayCell={stockCells(items.data,['quantity'],r=>((r.command as Row).key as Row).itemId)} cols={[['kindLabel','Operation'],['item','Item'],['location','Source'],['destination','Destination'],['quantity','Quantity'],['businessDate','Date'],['reason','Reason'],['stateLabel','Status']]} action={r=>r.state==='pending'?<div className="action-row">{(r.kind==='count'||r.kind==='waste')&&<QueueDecision c={c} row={r} kind="stock" current={original=>items.current&&!items.error&&locations.current&&!locations.error&&!!items.data?.some(i=>i.itemId===((original.command as Row).key as Row).itemId&&i.name===original.item)&&!!locations.data?.some(l=>l.locationId===((original.command as Row).key as Row).locationId&&l.name===original.location)&&queue.current&&!queue.error&&stock.current&&!stock.error&&!!queue.data?.some(q=>q.requesterId===original.requesterId&&JSON.stringify(q.command)===JSON.stringify(original.command)&&q.state==='pending')&&!!stock.data?.some(b=>b.locationId===((original.command as Row).key as Row).locationId&&b.itemId===((original.command as Row).key as Row).itemId&&b.version===(original.command as Row).expectedVersion)}/>}<Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('approve-stock-operation',{requesterId:id(r.requesterId),command:r.command}),{critical:true,confirmTitle:'Approve stock command?',confirmBody:`Independently approve ${humanStatus(r.kind)} for ${str(r.item)} (${str(r.quantity)})?`,confirmLabel:'Approve'})}>Approve</Btn></div>:null}/>:<EmptyState title="No stock requests awaiting approval" message="Pending count, waste, transfer, and supplier return requests appear here."/>):<Loading q={queue}/>}</section>}
  {qualification&&mode==='movement'&&returnRecoveries.allowed&&<section aria-label="Customer return stock recoveries" style={{marginTop:'16px'}}><h3>Customer return stock recoveries</h3><Freshness q={returnRecoveries}/>{returnRecoveries.data?returnRecoveries.data.length>0?<Table rows={returnRecoveries.data.map(r=>({...r,itemName:item(r.itemId),locationName:location(r.locationId),conditionLabel:humanStatus(r.condition)}))} displayCell={stockCells(items.data,['quantity'])} cols={[['itemName','Item'],['locationName','Location'],['conditionLabel','Condition'],['quantity','Quantity'],['restoredCostCentavos','Restored cost',true],['businessDate','Date'],['reason','Reason']]}/>:<EmptyState title="No customer return recoveries" message="Approved stock recoveries from historical returns appear here."/>:<Loading q={returnRecoveries}/>}</section>}
  <Dialog open={reqOpen} onClose={()=>setReqOpen(false)} title={mode==='count'?'Request physical stock count':'Request waste, transfer or return'} subtitle="Active ingredients and active storage locations only" variant="drawer-right">
   <div className="form-stack" style={{marginTop:0}}>
    {mode==='movement'&&<label>Adjustment type<select aria-label="Stock operation" value={kind} onChange={e=>{setKind(e.target.value);setQty('');setReceipt('');setDestination('');}}><option value="waste">Waste / spoilage</option><option value="transfer">Location transfer</option><option value="supplier_return">Original supplier return</option></select></label>}
    <Pick label="Active stock balance" rows={rows} field="selection" display={r=>item(r.itemId)+' · '+location(r.locationId)+' · '+stockAmount(r.available,baseUnit(items.data,r.itemId))+' available'} value={source} set={v=>{setSource(v);setDestination('');setReceipt('');}}/>
    {sourceRow&&<p className="muted" style={{margin:0}}>On hand {stockAmount(sourceRow.onHand,baseUnit(items.data,sourceRow.itemId))} · available {stockAmount(sourceRow.available,baseUnit(items.data,sourceRow.itemId))} · reserved {stockAmount(sourceRow.reserved,baseUnit(items.data,sourceRow.itemId))}</p>}
    {kind==='transfer'&&<Pick label="Destination active stock balance" rows={rows.filter(r=>r.itemId===sourceRow?.itemId&&r.locationId!==sourceRow?.locationId)} field="selection" display={r=>location(r.locationId)+' · v'+str(r.version)} value={destination} set={setDestination}/>}
    {kind==='supplier_return'?<Pick label="Original receiving report" rows={relatedReceipts} field="receiptId" display={r=>str(r.businessDate)+' · '+stockAmount(r.quantity,baseUnit(items.data,orders.data?.find(o=>o.orderId===r.orderId)?.itemId))+' · '+money(r.costCentavos)} value={receipt} set={setReceipt}/>:<><p className="muted" style={{margin:0}}>Enter quantity in base unit: <strong>{unitText(baseUnit(items.data,sourceRow?.itemId))}</strong>.</p><Input label={kind==='count'?'Actual counted quantity':'Operation quantity'} value={qty} set={setQty} inputMode="decimal"/></>}
    <Input label="Business date" type="date" value={day} set={setDay}/>
    <Input label="Reason" value={why} set={setWhy} placeholder={mode==='count'?'e.g. End-of-week bar count':'e.g. Expired milk carton discarded'}/>
    <div className="action-row">
     <Btn disabled={c.busy||!sourceRow||!day||!why.trim()||!(kind==='supplier_return'?chosenReceipt:qty)||kind==='transfer'&&!destinationRow} onClick={()=>void c.run(()=>erp('request-stock-operation',{command:command()}),{title:mode==='count'?'Stock count requested':'Stock movement requested',onSuccess:()=>{setQty('');setWhy('');setReqOpen(false);}})}>{mode==='count'?'Submit stock count':'Submit movement request'}</Btn>
     <button type="button" className="secondary" onClick={()=>setReqOpen(false)}>Cancel</button>
    </div>
   </div>
  </Dialog>
 </Panel>}</>;
}

function PurchaseBatches(c:Context){
 const batches=useErpPages(c,'purchase-batches','procurement_read',rowId('batchId'),true),prs=useErpPages(c,'purchase-requests','procurement_read',rowId('requestId'),true),pos=useErpPages(c,'purchase-orders','procurement_read',rowId('orderId'),true),rrs=useErpPages(c,'receiving-reports','procurement_read',rowId('receiptId'),true),stock=useErpPages(c,'stock','stock_read',stockRowId,true),items=useErpPages(c,'items','stock_read',rowId('itemId')),locations=useErpPages(c,'locations','stock_read',rowId('locationId')),parties=useErpPages(c,'parties','party_read',rowId('partyId'));
 const [vendor,setVendor]=useState(''),[stockId,setStockId]=useState(''),[qty,setQty]=useState(''),[budget,setBudget]=useState(''),[draft,setDraft]=useState<PurchaseDraft[]>([]),[selected,setSelected]=useState(''),[agreed,setAgreed]=useState<Record<string,string>>({}),[received,setReceived]=useState<Record<string,string>>({}),[day,setDay]=useState(''),[err,setErr]=useState(''),[batchUnit,setBatchUnit]=useState(''),[receiptUnits,setReceiptUnits]=useState<Record<string,string>>({}),[approveBatchOpen,setApproveBatchOpen]=useState(false);
 const activeItemIds=new Set((items.data??[]).filter(i=>i.active===true).map(i=>str(i.itemId)));
 const activeLocationIds=new Set((locations.data??[]).filter(l=>l.active===true).map(l=>str(l.locationId)));
 const stocks:Row[]=(stock.data??[]).filter(r=>activeItemIds.has(str(r.itemId))&&activeLocationIds.has(str(r.locationId))).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId)}));
 const name=(list:Row[]|undefined,k:string,v:unknown,prefix='#')=>str(list?.find(r=>r[k]===v)?.name??shortCode(v,prefix));
 const item=(r:Row)=>name(items.data,'itemId',r.itemId,'Item #')+' · '+name(locations.data,'locationId',r.locationId,'Location #');
 const batch=batches.data?.find(r=>r.batchId===selected);
 const ids=Array.isArray(batch?.lineIds)?batch.lineIds as string[]:[];
 const data=batch?.kind==='request'?prs.data:batch?.kind==='order'?pos.data:rrs.data;
 const field=batch?.kind==='request'?'requestId':batch?.kind==='order'?'orderId':'receiptId';
 const lines=ids.map(x=>data?.find(r=>r[field]===x)).filter((r):r is Row=>!!r);
 const complete=ids.length>0&&lines.length===ids.length;
 const receiptVersions=batch?.kind==='order'?lines.map(r=>str(r.orderId)+':'+str(r.version)).join('|'):'';
 useEffect(()=>{setReceived({});setReceiptUnits({});},[selected,receiptVersions]);
 const receiveStockMissing=batch?.kind==='order'&&lines.some(r=>!!received[str(r.orderId)]?.trim()&&!stocks.some(x=>x.itemId===r.itemId&&x.locationId===r.locationId));
 const validDraft=!!parties.data?.some(r=>r.partyId===vendor&&r.active===true&&r.supplier===true)&&draft.length>0&&draft.length<=100&&draft.every(d=>stocks.some(s=>s.selection===d.selection));
 function add(){try{if(!stockId||draft.some(d=>d.selection===stockId)||draft.length>=100)throw Error('Choose a distinct stock balance, maximum 100 lines.');enteredQuantity(qty,batchUnit,baseUnit(items.data,stocks.find(s=>s.selection===stockId)?.itemId));cents(budget);setDraft(d=>[...d,{selection:stockId,qty,ceiling:budget,unit:batchUnit}]);setQty('');setBatchUnit('');setBudget('');setErr('');}catch(e){setErr(reason(e));}}
 function select(v:string){setSelected(v);setAgreed({});setReceived({});setReceiptUnits({});}
 function submit(action:string){c.run(()=>{if(!batch||!complete)throw Error('All batch lines must be loaded before mutation.');if(action==='purchase-batch-approve')return erp(action,{batchId:id(batch.batchId),lines:lines.map(r=>({sourceId:uid(),requestId:id(r.requestId),expectedVersion:version(r.version)}))});if(action==='purchase-batch-order')return erp(action,{batchId:uid(),requestBatchId:id(batch.batchId),lines:lines.map(r=>{const amount=cents(agreed[id(r.requestId)]??'');if(typeof r.ceilingCentavos!=='number'||amount>r.ceilingCentavos)throw Error('Agreed amount exceeds approved line budget.');return{sourceId:uid(),orderId:uid(),requestId:id(r.requestId),expectedRequestVersion:version(r.version),agreedTotalCentavos:amount};})});if(!/^\d{4}-\d{2}-\d{2}$/.test(day))throw Error('Choose the receipt business date.');const chosen=lines.filter(r=>received[id(r.orderId)]?.trim());if(!chosen.length)throw Error('Enter at least one partial receipt quantity.');return erp(action,{batchId:uid(),orderBatchId:id(batch.batchId),lines:chosen.map(r=>{const entered=enteredQuantity(received[id(r.orderId)],receiptUnits[id(r.orderId)]??'',baseUnit(items.data,r.itemId));if(typeof r.orderedQuantity!=='number'||!Number.isFinite(r.orderedQuantity)||typeof r.receivedQuantity!=='number'||!Number.isFinite(r.receivedQuantity))throw Error('Order quantity projection unavailable.');/* R01-W03-C03-A: server checks exact decimal remainder after normalization; never subtract binary floats to refuse receipt. */const s=stocks.find(x=>x.itemId===r.itemId&&x.locationId===r.locationId);if(!s)throw Error('Stock version unavailable.');return{sourceId:uid(),receiptId:uid(),orderId:id(r.orderId),...entered,expectedOrderVersion:version(r.version),expectedStockVersion:version(s.version),businessDate:day};})});});}
 return <>{batches.allowed&&<Panel title="Multi-line purchasing and receiving"><Freshness q={batches}/><p>Load additional records when an older batch, its lines or its stock balances are not yet visible. Multi-page lists refresh on demand or after a confirmed operation; they are not a single database snapshot.</p><MoreRecords label="Purchase batches" q={batches} busy={c.busy}/><MoreRecords label="Batch suppliers" q={parties} busy={c.busy}/><MoreRecords label="Batch stock balances" q={stock} busy={c.busy}/><MoreRecords label="Batch ingredients" q={items} busy={c.busy}/><MoreRecords label="Batch locations" q={locations} busy={c.busy}/><p>One supplier per batch; approval and purchase order cover every request line. Partial receiving can select a subset, with an independent receipt and journal per line. Match each receiving report separately to its supplier invoice.</p>{batches.data?<>{c.grant('erp','purchase_request')&&<section className="form-stack" aria-label="New purchase batch"><Pick label="Batch supplier" rows={(parties.data??[]).filter(r=>r.active===true&&r.supplier===true)} field="partyId" display={r=>str(r.name)} value={vendor} set={setVendor}/><Pick label="Batch stock item" rows={stocks} field="selection" display={r=>item(r)+' · '+unitText(baseUnit(items.data,r.itemId))} value={stockId} set={v=>{setStockId(v);setBatchUnit('');setQty('');}}/><p className="muted">Entered unit: {batchUnit||unitText(baseUnit(items.data,stocks.find(s=>s.selection===stockId)?.itemId))}. Orders and receipts are reconciled in the authoritative base unit.</p><Input label="Batch line quantity" value={qty} set={setQty}/><UnitSelect label="Batch line unit" base={baseUnit(items.data,stocks.find(s=>s.selection===stockId)?.itemId)} value={batchUnit} set={setBatchUnit} disabled={c.busy}/><Input label="Batch line ceiling (PHP)" value={budget} set={setBudget}/><button type="button" className="secondary" onClick={add}>Add purchase line</button>{err&&<p role="alert">{err}</p>}{draft.map(d=><div key={d.selection} className="panel-head"><span>{item(stocks.find(s=>s.selection===d.selection)??{})} · {stockAmount(d.qty,d.unit||baseUnit(items.data,stocks.find(s=>s.selection===d.selection)?.itemId))} · {money(cents(d.ceiling))}</span><button type="button" className="secondary" onClick={()=>setDraft(x=>x.filter(y=>y.selection!==d.selection))}>Remove line</button></div>)}<Btn disabled={c.busy||!vendor||!validDraft} onClick={()=>c.run(()=>erp('purchase-batch-request',{batchId:uid(),supplierId:id(vendor),lines:draft.map(d=>({sourceId:uid(),requestId:uid(),supplierId:id(vendor),key:key(stocks.find(s=>s.selection===d.selection)!),...enteredQuantity(d.qty,d.unit,baseUnit(items.data,stocks.find(s=>s.selection===d.selection)?.itemId)),approvedCeilingCentavos:cents(d.ceiling)}))}))}>Create purchase batch</Btn><button type="button" className="secondary" onClick={()=>setDraft([])}>Clear draft</button></section>}
 <section className="form-stack" aria-label="Purchase batch records"><Pick label="Purchase batch" rows={batches.data} field="batchId" display={r=>formatBatchHeadline(r,name(parties.data,'partyId',r.supplierId,'Supplier #'))+' · '+shortCode(r.batchId,'PB-')} value={selected} set={select}/>{batch&&<><p>{formatBatchHeadline(batch,name(parties.data,'partyId',batch.supplierId,'Supplier #'))}. {complete?'All lines ready.':'Load more records below to complete this batch.'}</p><MoreRecords label={batch.kind==='request'?'Batch request lines':batch.kind==='order'?'Batch order lines':'Batch receipt lines'} q={batch.kind==='request'?prs:batch.kind==='order'?pos:rrs} busy={c.busy}/>{batch.kind==='receipt'&&<MoreRecords label="Source orders" q={pos} busy={c.busy}/>}<Table rows={lines.map(r=>({...r,itemName:item(r),stateLabel:humanStatus(r.state),receiptCode:shortCode(r.receiptId,'RC-')}))} displayCell={stockCells(items.data,['quantity','orderedQuantity','receivedQuantity'],r=>batch.kind==='receipt'?pos.data?.find(o=>o.orderId===r.orderId)?.itemId:r.itemId)} cols={batch.kind==='request'?[['itemName','Item'],['quantity','Quantity'],['ceilingCentavos','Budget',true],['stateLabel','Status']]:batch.kind==='order'?[['itemName','Item'],['orderedQuantity','Ordered'],['receivedQuantity','Received'],['totalCentavos','Total',true]]:[['receiptCode','Receipt'],['quantity','Quantity'],['costCentavos','Cost',true],['businessDate','Date']]}/>
 {batch.kind==='request'&&c.grant('erp','approve_purchase')&&<Btn disabled={c.busy||!complete||!lines.every(r=>r.state==='requested')} onClick={()=>setApproveBatchOpen(true)}>Approve entire batch</Btn>}
 <ConfirmDialog open={approveBatchOpen} onClose={()=>setApproveBatchOpen(false)} title="Approve purchase request batch?" subtitle={batch?`${name(parties.data,'partyId',batch.supplierId)} · ${ids.length} lines`:''} body={`This approves all ${ids.length} loaded lines in this batch independently at their displayed quantities and budget ceilings.`} confirmLabel="Approve batch" busy={c.busy} onConfirm={()=>{setApproveBatchOpen(false);submit('purchase-batch-approve');}}/>
 {batch.kind==='request'&&c.grant('erp','purchase_order')&&lines.every(r=>r.state==='approved')&&<>{lines.map(r=><Input key={id(r.requestId)} label={'Agreed amount (PHP) · '+item(r)} value={agreed[id(r.requestId)]??''} set={v=>setAgreed(x=>({...x,[id(r.requestId)]:v}))}/>)}<Btn disabled={c.busy||!complete||!lines.every(r=>agreed[id(r.requestId)]?.trim())} onClick={()=>submit('purchase-batch-order')}>Issue complete purchase order batch</Btn></>}
 {batch.kind==='order'&&c.grant('erp','purchase_receive')&&<>{lines.filter(r=>typeof r.receivedQuantity==='number'&&typeof r.orderedQuantity==='number'&&r.receivedQuantity<r.orderedQuantity).map(r=><div className="form-stack" key={id(r.orderId)}><p>{item(r)} · received {stockAmount(r.receivedQuantity,baseUnit(items.data,r.itemId))} of {stockAmount(r.orderedQuantity,baseUnit(items.data,r.itemId))}</p><Input label={'Receive quantity · '+item(r)+' · '+unitText(baseUnit(items.data,r.itemId))} value={received[id(r.orderId)]??''} set={v=>setReceived(x=>({...x,[id(r.orderId)]:v}))}/><UnitSelect label={'Receiving unit · '+item(r)} base={baseUnit(items.data,r.itemId)} value={receiptUnits[id(r.orderId)]??''} set={v=>setReceiptUnits(x=>({...x,[id(r.orderId)]:v}))} disabled={c.busy}/></div>)}<p className="muted">Leave a line blank if nothing arrived. The server validates the normalized receipt against the exact remaining quantity for every selected line. After an order revision changes, review the current received quantities and enter the next delivery separately.</p><Input label="Receipt batch business date" type="date" value={day} set={setDay}/>{receiveStockMissing&&<p role="alert">Load the selected receipt lines’ stock balances before submitting.</p>}<Btn disabled={c.busy||!complete||!day||receiveStockMissing||!Object.values(received).some(v=>v.trim())} onClick={()=>submit('purchase-batch-receive')}>Receive selected batch lines</Btn></>}</>}</section></>:<Loading q={batches}/>}</Panel>}</>;
}


// Product catalog, recipe config, modifiers, and treasury methods moved to Menu & Owner.


function SupplierDisbursements(c:Context){
 const vouchers=useErpPages(c,'disbursements','finance_read',rowId('voucherId'));
 const documents=useErpPages(c,'documents','finance_read',rowId('documentId')),parties=useErpPages(c,'parties','party_read',rowId('partyId')),accounts=useErpPages(c,'accounts','journal_read',rowId('accountId')),closes=useErpPages(c,'monthly-period-closes','journal_read',rowId('closeId'));
 const [supplier,setSupplier]=useState(''),[funding,setFunding]=useState(''),[method,setMethod]=useState(''),[description,setDescription]=useState(''),[amounts,setAmounts]=useState<Record<string,string>>({});
 const [selected,setSelected]=useState(''),[decisionReason,setDecisionReason]=useState(''),[minutes,setMinutes]=useState('10'),[paid,setPaid]=useState(''),[reference,setReference]=useState(''),[evidence,setEvidence]=useState('');
 const voucher=vouchers.data?.find(r=>r.voucherId===selected);
 const payable=(documents.data??[]).filter(r=>r.kind==='AP'&&r.partyId===supplier&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0);
 const manilaToday=new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date());
 const isFuturePaid=!!paid&&paid>manilaToday;
 const closedPaidPeriod=paid?(closes.data??[]).find(r=>typeof r.startDate==='string'&&typeof r.endDate==='string'&&paid>=r.startDate&&paid<=r.endDate):undefined;
 const partyName=(pid:unknown)=>str(parties.data?.find(r=>r.partyId===pid)?.name??`Supplier ${shortCode(pid,'#')}`);
 const docLabel=(docId:unknown)=>{const d=documents.data?.find(r=>r.documentId===docId);return d?`${shortCode(docId,'#')} (${str(d.businessDate)})`:shortCode(docId,'#');};
 function requestVoucher(){return erp('disbursement-request',{voucherId:uid(),supplierId:id(supplier),fundingAccountId:id(funding),method:bounded(method,160),description:bounded(description,160),lines:Object.entries(amounts).map(([key,value])=>{const doc=payable.find(r=>r.documentId===key);if(!doc)throw Error('Invoice changed; refresh and select current payable lines.');return {allocationId:uid(),documentId:id(doc.documentId),amountCentavos:cents(value),expectedVersion:version(doc.version)};})});}
 function decide(approve:boolean){const expiry=Number(minutes);if(!Number.isInteger(expiry)||expiry<1||expiry>15)throw Error('Approval validity must be 1 to 15 minutes.');return erp('disbursement-decision',{voucherId:id(voucher?.voucherId),approvalId:uid(),approve,reason:bounded(decisionReason,160),validityMinutes:expiry});}
 return <Panel title="Supplier payment requests"><p>A request or approval creates no payment, drawer movement or allocation. Record only an already documented actual payment; this application does not initiate bank transfers. The approved funding account must match the branch's AP payment mapping. Changed mappings or stale document budgets require reconciliation, not invented effects.</p><Freshness q={vouchers}/>
 <h3>Request a multi-invoice disbursement</h3><div className="form-stack"><Pick label="Disbursement supplier" rows={(parties.data??[]).filter(r=>r.supplier===true&&r.active===true)} field="partyId" display={r=>str(r.name)} value={supplier} set={v=>{setSupplier(v);setAmounts({});}}/><Pick label="Approved funding account" rows={(accounts.data??[]).filter(r=>r.active===true)} field="accountId" display={r=>str(r.code)+' · '+(r.classification?str(r.classification):shortCode(r.accountId,'#'))} value={funding} set={setFunding}/><Input label="Documented payment method" value={method} set={setMethod}/><Input label="Disbursement description" value={description} set={setDescription}/></div>
 {payable.map(doc=><div key={id(doc.documentId)} className="form-stack"><CheckCard label={`Invoice ${docLabel(doc.documentId)} · outstanding ${money(doc.outstandingCentavos)}`} checked={Object.prototype.hasOwnProperty.call(amounts,id(doc.documentId))} onChange={checked=>setAmounts(old=>{const next={...old};if(checked)next[id(doc.documentId)]='';else delete next[id(doc.documentId)];return next;})}/>{Object.prototype.hasOwnProperty.call(amounts,id(doc.documentId))&&<Input label={'Disbursement amount (PHP) · '+docLabel(doc.documentId)} value={amounts[id(doc.documentId)]} set={v=>setAmounts(old=>({...old,[id(doc.documentId)]:v}))}/>}</div>)}
 <Btn disabled={c.busy||!supplier||!funding||!method.trim()||!description.trim()||!Object.keys(amounts).length||!c.grant('erp','settle_document')} onClick={()=>c.run(requestVoucher)}>Submit supplier payment request</Btn>
 <MoreRecords label="Disbursement payable documents" q={documents} busy={c.busy}/><MoreRecords label="Disbursement suppliers" q={parties} busy={c.busy}/><MoreRecords label="Disbursement funding accounts" q={accounts} busy={c.busy}/>
 <h3>Review and record</h3><Pick label="Supplier payment voucher" rows={vouchers.data??[]} field="voucherId" display={r=>partyName(r.supplierId)+' · '+str(r.description)+' · '+money(r.amountCentavos)+' · '+humanStatus(r.state)} value={selected} set={v=>{setSelected(v);setDecisionReason('');setPaid('');setReference('');setEvidence('');}}/>
 {voucher&&<><p>{humanStatus(voucher.state)} · supplier {partyName(voucher.supplierId)} · method {str(voucher.method)} · approval expires {str(voucher.approvalExpiresAt)}.</p><Table rows={Array.isArray(voucher.lines)?(voucher.lines as Row[]).map(l=>({...l,invoiceLabel:docLabel(l.documentId),allocationRef:shortCode(l.allocationId,'#')})):[]} cols={[["invoiceLabel","Invoice"],["allocationRef","Allocation ref"],["amountCentavos","Requested amount",true]]}/>
 {['Pending','Expired'].includes(str(voucher.state))&&c.grant('erp','approve_finance')&&<div className="form-stack"><Input label="Supplier payment decision reason" value={decisionReason} set={setDecisionReason}/><Input label="Finance approval validity (minutes)" value={minutes} set={setMinutes}/><Btn disabled={c.busy||voucher.requestedBy===c.actor||!decisionReason.trim()} onClick={()=>c.run(()=>decide(true))}>Approve supplier payment request</Btn><button type="button" className="secondary" disabled={c.busy||voucher.requestedBy===c.actor||!decisionReason.trim()} onClick={()=>c.run(()=>decide(false))}>Reject supplier payment request</button></div>}
 {voucher.state==='Approved'&&c.grant('erp','settle_document')&&<div className="form-stack"><p>Only record funds that actually moved. The recorder must differ from the approver. Server checks live authority, approval expiry, original funding, invoice versions and all balances again in one transaction.</p><p className="muted">Permitted actual paid date: on or before {manilaToday} (Asia/Manila) in an open accounting period.{(closes.data?.length??0)>0?' Closed months: '+closes.data!.map(r=>str(r.periodMonth??str(r.startDate).slice(0,7))).join(', ')+'.':''}</p><Input label="Disbursement actual paid date" type="date" max={manilaToday} value={paid} set={setPaid}/>{isFuturePaid&&<p role="alert">Actual paid date cannot be in the future (must be on or before {manilaToday} Asia/Manila).</p>}{!isFuturePaid&&closedPaidPeriod&&<p role="alert">Accounting period {str(closedPaidPeriod.periodMonth??paid.slice(0,7))} is closed; select a date in an open period.</p>}<Input label="Actual payment reference" value={reference} set={setReference}/><Input label="Payment evidence reference" value={evidence} set={setEvidence}/><Btn disabled={c.busy||!paid||isFuturePaid||!!closedPaidPeriod||!reference.trim()||!evidence.trim()} onClick={()=>c.run(()=>erp('disbursement-record',{voucherId:id(voucher.voucherId),approvalId:id(voucher.approvalId),actualPaidDate:businessDate(paid),paymentReference:bounded(reference,160),evidenceReference:bounded(evidence,160)}))}>Record documented supplier payment</Btn></div>}
 {voucher.state==='Recorded'&&<p>Recorded actual date {str(voucher.actualPaidDate)} · reference {str(voucher.paymentReference)} · evidence {str(voucher.evidenceReference)}. Inspect authoritative allocations and journals in Reports.</p>}</>}
 <Table rows={(vouchers.data??[]).map(r=>({...r,voucherRef:shortCode(r.voucherId,'#'),stateLabel:humanStatus(r.state)}))} cols={[["voucherRef","Voucher"],["stateLabel","Status"],["amountCentavos","Requested amount",true],["actualPaidDate","Actual paid date"],["paymentReference","Recorded payment reference"]]}/><MoreRecords label="Supplier payment vouchers" q={vouchers} busy={c.busy}/><p>Reversal of recorded disbursements remains unavailable; do not delete history or record an offsetting fake payment.</p></Panel>;
}





function InventoryLots(c:Context){
 const [asOf,setAsOf]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[horizon,setHorizon]=useState('7'),[includeDepleted,setIncludeDepleted]=useState(false);
 const [mv,setMv]=useState(''),[code,setCode]=useState(''),[qty,setQty]=useState(''),[mfg,setMfg]=useState(''),[exp,setExp]=useState('');
 const [lotId,setLotId]=useState(''),[outMv,setOutMv]=useState(''),[depKind,setDepKind]=useState('consume'),[depQty,setDepQty]=useState(''),[depReason,setDepReason]=useState('');
 const [lotDrawer,setLotDrawer]=useState<''|'register'|'deplete'>('');
 const days=/^\d+$/.test(horizon)?Number(horizon):7;
 const lots=useRead<Row[]>(c,'erp',asOf?'stock-lots?asOf='+asOf+'&expiringWithinDays='+days+'&includeDepleted='+(includeDepleted?'true':'false')+'&limit=50&offset=0':'','stock_read');
 const inboundMoves=useRead<Row[]>(c,'erp','movements?limit=100&offset=0&direction=inbound','stock_read');
 const outboundMoves=useRead<Row[]>(c,'erp','movements?limit=100&offset=0&direction=outbound','stock_read');
 const inbound=(inboundMoves.data??[]).filter(r=>typeof r.quantityDelta==='number'&&r.quantityDelta>0);
 const outbound=(outboundMoves.data??[]).filter(r=>typeof r.quantityDelta==='number'&&r.quantityDelta<0);
 const selectedIn=inbound.find(r=>r.movementId===mv);
 if(!c.grant('erp','stock_read')&&!c.grant('erp','stock_manage'))return null;
 return <Panel title="Inventory lots and expiry (FEFO)" subtitle="Optional lot/expiry tracking layered on immutable stock movements." action={c.grant('erp','stock_manage')&&<div className="action-row"><Btn disabled={c.busy} onClick={()=>setLotDrawer('register')}>+ Register lot</Btn><button type="button" className="secondary" disabled={c.busy||!(lots.data?.length)} onClick={()=>setLotDrawer('deplete')}>Record depletion</button></div>}><div className="form-stack form-grid-2"><Input label="Expiry check date" type="date" value={asOf} set={setAsOf}/><Input label="Expiring soon horizon (days)" value={horizon} set={setHorizon}/><div className="form-actions"><CheckCard compact label="Include depleted lots" checked={includeDepleted} onChange={setIncludeDepleted}/></div></div><Freshness q={lots}/>{lots.current&&lots.data?lots.data.length>0?<Table rows={lots.data.map(r=>({...r,statusLabel:humanStatus(r.status)}))} cols={[['lotCode','Lot'],['itemName','Item'],['locationName','Location'],['initialQuantity','Initial'],['depletedQuantity','Depleted'],['remainingQuantity','Remaining'],['expiryDate','Expiry'],['daysUntilExpiry','Days'],['statusLabel','Status']]}/>:<EmptyState title="No inventory lots matching filter" message="Adjust the date filter above or click + Register lot from an inbound stock movement."/>:<Loading q={lots}/>}
  <Dialog open={lotDrawer==='register'} onClose={()=>setLotDrawer('')} title="Register stock lot" subtitle="Link batch code and expiry date to an inbound stock movement" variant="drawer-right">
   <div className="form-stack" style={{marginTop:0}}>
    <Pick label="Inbound stock movement" rows={inbound} field="movementId" display={r=>humanPosting(r.effectKind)+' · +'+str(r.quantityDelta)+' · '+shortCode(r.movementId)} value={mv} set={setMv}/>
    <Input label="Lot code" value={code} set={setCode} placeholder="e.g. LOT-2026-12A"/>
    <Input label="Lot quantity (base units)" value={qty} set={setQty} inputMode="decimal"/>
    <Input label="Manufactured date (optional)" type="date" value={mfg} set={setMfg}/>
    <Input label="Expiry date (optional)" type="date" value={exp} set={setExp}/>
    <div className="action-row">
     <Btn disabled={c.busy||!selectedIn||!code.trim()||!qty.trim()} onClick={()=>void c.run(()=>{if(!selectedIn)throw Error('Select an inbound movement.');const lid=uid();return erp('stock-lot',{sourceId:lid,lotId:lid,key:key(selectedIn),movementId:id(selectedIn.movementId),lotCode:code.trim(),quantity:quantity(qty),manufacturedDate:mfg||null,expiryDate:exp||null});},{title:'Stock lot registered',onSuccess:()=>{setCode('');setQty('');setLotDrawer('');}})}>Record stock lot</Btn>
     <button type="button" className="secondary" onClick={()=>setLotDrawer('')}>Cancel</button>
    </div>
   </div>
  </Dialog>
  <Dialog open={lotDrawer==='deplete'} onClose={()=>setLotDrawer('')} title="Record lot depletion" subtitle="Attribute an outbound stock movement to a tracked lot" variant="drawer-right">
   <div className="form-stack" style={{marginTop:0}}>
    <Pick label="Lot" rows={lots.data??[]} field="lotId" display={r=>str(r.lotCode)+' · '+str(r.remainingQuantity)+' rem · '+str(r.expiryDate)} value={lotId} set={setLotId}/>
    <Pick label="Outbound stock movement" rows={outbound} field="movementId" display={r=>humanPosting(r.effectKind)+' · '+str(r.quantityDelta)+' · '+shortCode(r.movementId)} value={outMv} set={setOutMv}/>
    <label>Depletion kind<select aria-label="Depletion kind" value={depKind} onChange={e=>setDepKind(e.target.value)}><option value="consume">Consume</option><option value="waste">Waste</option><option value="return">Return</option><option value="transfer">Transfer</option><option value="adjustment">Adjustment</option></select></label>
    <Input label="Depletion quantity" value={depQty} set={setDepQty} inputMode="decimal"/>
    <Input label="Depletion reason" value={depReason} set={setDepReason}/>
    <div className="action-row">
     <Btn disabled={c.busy||!lotId||!outMv||!depQty.trim()||!depReason.trim()} onClick={()=>void c.run(()=>{const did=uid();return erp('stock-lot-depletion',{sourceId:did,depletionId:did,lotId:id(lotId),movementId:id(outMv),kind:depKind,quantity:quantity(depQty),reason:depReason.trim()});},{title:'Lot depletion recorded',onSuccess:()=>{setDepQty('');setDepReason('');setLotDrawer('');}})}>Record lot depletion</Btn>
     <button type="button" className="secondary" onClick={()=>setLotDrawer('')}>Cancel</button>
    </div>
   </div>
  </Dialog>
 </Panel>;
}


function Replenishment(c:Context){
 const permitted=c.grant('erp','procurement_read');
 const rows=useErpPages(c,permitted?'replenishment':'','stock_read',stockRowId,true);
 const [selected,setSelected]=useState(''),[reorder,setReorder]=useState(''),[target,setTarget]=useState(''),[enabled,setEnabled]=useState(true);
 const [lead,setLead]=useState(''),[windowDays,setWindowDays]=useState('');
 const days=(value:string)=>{if(!/^\d+$/.test(value))throw Error('Enter whole days.');return Number(value);};
 const choices:Row[]=(rows.data??[]).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId)}));const row=choices.find(r=>r.selection===selected);
 if(!permitted||!rows.allowed)return null;
 const amount=(x:string)=>x.trim()==='0'?0:quantity(x);
 return <Panel title="Stock replenishment"><Freshness q={rows}/><MoreRecords label="Replenishment balances" q={rows} busy={c.busy}/><p>Location-specific thresholds use persisted base units and current available stock after reservations and allocations. Outstanding purchase orders reduce the suggested quantity; unapproved or approved requests are shown separately and never counted as inbound stock. Orders are not a delivery promise. Review current procurement before requesting more.</p>
 <Table rows={rows.data??[]} cols={[["itemName","Item"],["locationName","Location"],["baseUnit","Unit"],["available","Available"],["outstandingOrderQuantity","Unreceived orders"],["pendingRequestQuantity","Unordered requests"],["reorderQuantity","Reorder level"],["targetQuantity","Target"],["suggestedPurchaseQuantity","Suggested new quantity"],["status","Status"]]}/>
 {c.grant('erp','stock_setup')&&<div className="form-stack"><Pick label="Replenishment stock balance" rows={choices} field="selection" display={r=>str(r.itemName)+' · '+str(r.locationName)+' · '+str(r.baseUnit)} value={selected} set={v=>{setSelected(v);const x=choices.find(r=>r.selection===v);setReorder(typeof x?.reorderQuantity==='number'?String(x.reorderQuantity):'');setTarget(typeof x?.targetQuantity==='number'?String(x.targetQuantity):'');setEnabled(x?.enabled!==false);setLead(typeof x?.supplierLeadTimeDays==='number'?String(x.supplierLeadTimeDays):'');setWindowDays(typeof x?.consumptionWindowDays==='number'?String(x.consumptionWindowDays):'');}}/><Input label="Reorder level in base units" value={reorder} set={setReorder}/><Input label="Replenishment target in base units" value={target} set={setTarget}/><Input label="Planned supplier lead time (days, optional)" value={lead} set={setLead}/><Input label="Consumption history window (days, required with lead time)" value={windowDays} set={setWindowDays}/> <CheckCard label="Replenishment enabled" checked={enabled} onChange={setEnabled}/><Btn disabled={c.busy||!row||!reorder.trim()||!target.trim()} onClick={()=>c.run(()=>{if(!row)throw Error('Refresh and select a stock balance.');if(Boolean(lead.trim())!==Boolean(windowDays.trim()))throw Error('Configure both lead time and consumption window, or leave both empty.');return erp('replenishment-policy',{revisionId:uid(),key:key(row),expectedRevisionId:typeof row.revisionId==='string'?id(row.revisionId):null,reorderQuantity:amount(reorder),targetQuantity:amount(target),enabled,...(lead.trim()?{supplierLeadTimeDays:days(lead.trim()),consumptionWindowDays:days(windowDays.trim())}:{})});})}>Publish replenishment revision</Btn></div>}
 <Table rows={rows.data??[]} cols={[["itemName","Item"],["supplierLeadTimeDays","Planned lead days"],["consumptionWindowDays","History days"],["consumedQuantity","Gross consumption in window"],["leadTimeDemand","Estimated lead-time demand"]]}/>
 <p>When configured, gross consumption over the selected rolling window estimates lead-time demand, rounded up to six decimal places. It raises the reorder trigger and target only when above the configured minimum. Review supplier lead time and seasonality before committing an order; this estimate is not a supplier promise.</p>
 <p>Unconfigured or disabled policies have no suggested purchase quantity. Reports do not create stock, requests or orders. Use the existing purchase request and independent approval workflow.</p></Panel>;
}


function PurchasingUnits(c:Context){
 const units=useErpPages(c,'purchasing-units','stock_read',rowId('revisionId'));
 const history=useErpPages(c,'purchasing-unit-history','procurement_read',r=>str(r.kind)+'/'+str(r.documentId)+'/'+str(r.itemId));
 const items=useErpPages(c,'items','stock_read',rowId('itemId')),locations=useErpPages(c,'locations','stock_read',rowId('locationId')),parties=useErpPages(c,'parties','party_read',rowId('partyId'));
 const stock=useErpPages(c,'stock','stock_read',stockRowId),orders=useErpPages(c,'purchase-orders','procurement_read',rowId('orderId'));
 const [item,setItem]=useState(''),[supplier,setSupplier]=useState(''),[label,setLabel]=useState(''),[factor,setFactor]=useState('');
 const [revision,setRevision]=useState(''),[location,setLocation]=useState(''),[amount,setAmount]=useState(''),[budget,setBudget]=useState('');
 const [orderId,setOrderId]=useState(''),[receiving,setReceiving]=useState(''),[day,setDay]=useState('');
 const selected=units.data?.find(r=>r.revisionId===revision),order=orders.data?.find(r=>r.orderId===orderId);
 const balance=stock.data?.find(r=>r.itemId===(order?.itemId??selected?.itemId)&&r.locationId===(order?.locationId??location));
 const eligible=(units.data??[]).filter(r=>r.itemId===(order?.itemId??selected?.itemId)&&(r.supplierId===null||r.supplierId===(order?.supplierId??supplier)));
 const itemName=(v:unknown)=>items.data?.find(i=>i.itemId===v)?.name?str(items.data.find(i=>i.itemId===v)?.name):`Ingredient ${shortCode(v,'#')}`;
 const locName=(v:unknown)=>locations.data?.find(l=>l.locationId===v)?.name?str(locations.data.find(l=>l.locationId===v)?.name):`Location ${shortCode(v,'#')}`;
 return <Panel title="Purchasing units"><p>Define bulk pack or case purchasing units in canonical base quantities.</p><Freshness q={units}/><Freshness q={history}/>
 <h3>Define a purchasing unit</h3><div className="form-stack"><Pick label="Packaging ingredient" rows={(items.data??[]).filter(r=>r.active===true)} field="itemId" display={r=>str(r.name)+' · '+unitText(r.baseUnit)} value={item} set={setItem}/><Pick label="Optional packaging supplier" rows={(parties.data??[]).filter(r=>r.supplier===true&&r.active===true)} field="partyId" display={r=>str(r.name)} value={supplier} set={setSupplier}/><Input label="Purchasing unit name" value={label} set={setLabel}/><Input label="Base quantity per purchasing unit" value={factor} set={setFactor}/><Btn disabled={c.busy||!item||!label.trim()||!factor.trim()||!c.grant('erp','stock_setup')} onClick={()=>c.run(()=>erp('purchasing-unit',{revisionId:uid(),itemId:id(item),supplierId:supplier?id(supplier):null,name:bounded(label,160),baseQuantity:quantity(factor)}))}>Publish purchasing unit</Btn></div>
 <Table rows={(units.data??[]).map(r=>({...r,ingredientLabel:itemName(r.itemId),revCode:shortCode(r.revisionId,'PU-'),retiredLabel:r.retired===true?'Retired':'Active'}))} cols={[["name","Unit"],["ingredientLabel","Ingredient"],["baseQuantity","Base quantity"],["baseUnit","Base unit"],["revCode","Unit code"],["retiredLabel","Status"]]} action={r=>r.retired!==true&&c.grant('erp','stock_setup')?<button type="button" disabled={c.busy} onClick={()=>c.run(()=>erp('retire-purchasing-unit',{revisionId:id(r.revisionId)}))}>Retire revision</button>:null}/><MoreRecords label="Purchasing unit revisions" q={units} busy={c.busy}/>
 <h3>Request stock in purchasing units</h3><p>Submit stock requests in bulk purchasing units. Supplier-bound units require selecting the matching supplier.</p><div className="form-stack"><Pick label="Request purchasing revision" rows={(units.data??[]).filter(r=>r.retired===false)} field="revisionId" display={r=>str(r.name)+' · '+itemName(r.itemId)} value={revision} set={v=>{setRevision(v);setOrderId('');setLocation('');}}/><Pick label="Request stock location" rows={(stock.data??[]).filter(r=>r.itemId===selected?.itemId)} field="locationId" display={r=>locName(r.locationId)} value={location} set={setLocation}/><Input label="Number of purchasing units requested" value={amount} set={setAmount}/><Input label="Purchasing-unit request budget (PHP)" value={budget} set={setBudget}/><Btn disabled={c.busy||!selected||!supplier||!location||!amount.trim()||!budget.trim()||!c.grant('erp','purchase_request')} onClick={()=>c.run(()=>erp('purchase-request',{requestId:uid(),supplierId:id(supplier),key:{locationId:id(location),itemId:id(selected?.itemId)},quantity:quantity(amount),approvedCeilingCentavos:cents(budget),purchasingUnitRevisionId:id(revision)}))}>Submit purchasing-unit request</Btn></div>
 <h3>Receive an existing order</h3><div className="form-stack"><Pick label="Purchasing-unit order" rows={orders.data??[]} field="orderId" display={r=>'PO '+shortCode(r.orderId,'#')+' · '+itemName(r.itemId)+' · '+str(r.receivedQuantity)+' / '+str(r.orderedQuantity)} value={orderId} set={v=>{setOrderId(v);setRevision('');setReceiving('');}}/><Pick label="Receipt purchasing revision" rows={eligible} field="revisionId" display={r=>str(r.name)+(r.retired===true?' · retired, existing order only':'')} value={revision} set={setRevision}/><Input label="Purchasing units received" value={receiving} set={setReceiving}/><Input label="Purchasing-unit receipt business date" type="date" value={day} set={setDay}/><Btn disabled={c.busy||!order||!revision||!balance||!receiving.trim()||!day||!c.grant('erp','purchase_receive')} onClick={()=>c.run(()=>erp('receiving-report',{receiptId:uid(),orderId:id(order?.orderId),quantity:quantity(receiving),purchasingUnitRevisionId:id(revision),expectedOrderVersion:version(order?.version),expectedStockVersion:version(balance?.version),businessDate:businessDate(day)}))}>Receive purchasing units</Btn></div>
 <h3>Entered-unit conversion history</h3><Table rows={(history.data??[]).map(r=>({...r,stageLabel:humanStatus(r.kind),docCode:shortCode(r.documentId,'#'),revCode:shortCode(r.revisionId,'PU-')}))} cols={[["stageLabel","Stage"],["docCode","Document"],["revCode","Unit code"],["enteredQuantity","Entered quantity"],["baseQuantity","Canonical quantity"]]}/>
 <MoreRecords label="Purchasing unit history" q={history} busy={c.busy}/></Panel>;
}


function CycleCountSessions({c,stocks}:{c:Context;stocks:Row[]}){
 const sessions=useRead<Row[]>(c,'erp',qualification?'cycle-counts?limit=25&offset=0':'','stock_read',false);
 const [mode,setMode]=useState<'Full'|'Selective'|'Continuous'>('Selective'),[freeze,setFreeze]=useState(false),[ccReason,setCcReason]=useState('Scheduled weekly cycle count'),[ccLocation,setCcLocation]=useState(''),[ccItem,setCcItem]=useState(''),[countSession,setCountSession]=useState(''),[countItem,setCountItem]=useState(''),[countQty,setCountQty]=useState('');
 if(!qualification)return null;
 const countLocations=stocks.filter((s,i,a)=>a.findIndex(x=>x.locationId===s.locationId)===i);
 const openCountSessions=(sessions.data??[]).filter(s=>s.state==='Open');
 const selectedCount=openCountSessions.find(s=>s.sessionId===countSession);
 const countLines=Array.isArray(selectedCount?.lines)?selectedCount.lines as Row[]:[];
 return <div className="thermal-stack">
  {c.grant('erp','stock_read')&&<Panel title="Cycle count sessions"><p className="muted">Full, selective, or continuous cycle counts with optional item freeze and committed movement accounting.</p><Freshness q={sessions}/>{c.grant('erp','stock_manage')&&<div className="form-stack"><div className="action-row"><label>Count mode<select value={mode} onChange={e=>setMode(e.target.value as 'Full'|'Selective'|'Continuous')}><option value="Selective">Selective</option><option value="Full">Full branch</option><option value="Continuous">Continuous</option></select></label><CheckCard compact label="Freeze counted items during session" checked={freeze} onChange={setFreeze}/></div><Pick label="Active count location" rows={countLocations} field="locationId" display={r=>str(r.locationName)} value={ccLocation} set={v=>{setCcLocation(v);setCcItem('');}}/>{mode!=='Full'&&<Pick label="Active count item" rows={stocks.filter(s=>s.locationId===ccLocation)} field="itemId" display={r=>str(r.itemName)} value={ccItem} set={setCcItem}/>}<Input label="Cycle count reason" value={ccReason} set={setCcReason}/><Btn disabled={c.busy||!ccLocation||(mode!=='Full'&&!ccItem)||!ccReason.trim()} onClick={()=>void c.run(()=>erp('cycle-count-start',{sessionId:uid(),mode,locationId:id(ccLocation),itemIds:mode==='Full'?[]:[id(ccItem)],freezeItems:freeze,reason:ccReason.trim()}))}>Start cycle count session</Btn></div>}{sessions.data?<Table rows={sessions.data} cols={[['mode','Mode'],['state','State'],['freezeItems','Frozen'],['reason','Reason'],['createdAt','Started']]} action={c.grant('erp','approve_finance')?r=>r.state==='Open'?<Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('cycle-count-close',{sessionId:id(r.sessionId),reason:'Approved cycle count closure'}),{critical:true,confirmTitle:'Close cycle count session?',confirmBody:'Closing commits count adjustments and unfreezes counted items.',confirmLabel:'Close session'})}>Close session</Btn>:null:undefined}/>:<Loading q={sessions}/>}</Panel>}
  {c.grant('erp','stock_manage')&&openCountSessions.length>0&&<Panel title="Record cycle count quantities"><Pick label="Open count session" rows={openCountSessions} field="sessionId" display={r=>str(r.reason)} value={countSession} set={v=>{setCountSession(v);setCountItem('');setCountQty('');}}/><Pick label="Counted item" rows={countLines} field="itemId" display={r=>str(stocks.find(s=>s.itemId===r.itemId)?.itemName??r.itemId)} value={countItem} set={setCountItem}/><Input label="Counted physical quantity" value={countQty} set={setCountQty} inputMode="decimal"/><Btn disabled={c.busy||!countSession||!countItem||!countQty.trim()} onClick={()=>void c.run(()=>erp('cycle-count-line',{sessionId:id(countSession),itemId:id(countItem),countedQuantity:quantity(countQty)}),{onSuccess:()=>setCountQty('')})}>Record count line</Btn></Panel>}
 </div>;
}

function DirectPurchasePanel({c,stocks,parties}:{c:Context;stocks:Row[];parties:Row[]}){
 const manilaToday=new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date());
 const [dpSupp,setDpSupp]=useState(''),[dpStock,setDpStock]=useState(''),[dpQty,setDpQty]=useState(''),[dpCost,setDpCost]=useState(''),[dpDay,setDpDay]=useState(manilaToday),[dpRef,setDpRef]=useState(''),[dpReason,setDpReason]=useState('');
 if(!qualification||!c.grant('erp','purchase_receive'))return null;
 const selStock=stocks.find(s=>s.selection===dpStock);
 return <Panel title="Direct purchase under threshold"><p className="muted">Record small-value direct supplier purchases within the branch direct-purchase limit without a formal PO. Inactive ingredients and suppliers are excluded.</p><div className="form-stack"><Pick label="Active supplier" rows={parties.filter(p=>p.supplier===true&&p.active===true)} field="partyId" display={r=>str(r.name)} value={dpSupp} set={setDpSupp}/><Pick label="Active stock balance" rows={stocks} field="selection" display={r=>str(r.itemName)+' · '+str(r.locationName)} value={dpStock} set={setDpStock}/><div className="form-stack form-grid-2"><Input label="Quantity (base unit)" value={dpQty} set={setDpQty} inputMode="decimal"/><Input label="Total cost (PHP)" value={dpCost} set={setDpCost} inputMode="decimal"/><Input label="Business date" type="date" value={dpDay} set={setDpDay}/><Input label="Receipt / invoice ref" value={dpRef} set={setDpRef}/><Input label="Purchase reason" value={dpReason} set={setDpReason}/></div><Btn disabled={c.busy||!dpSupp||!selStock||!dpQty.trim()||!dpCost.trim()||!dpRef.trim()||!dpReason.trim()} onClick={()=>void c.run(()=>erp('direct-purchase',{purchaseId:uid(),apDocumentId:uid(),supplierId:id(dpSupp),key:key(selStock!),quantity:quantity(dpQty),costCentavos:cents(dpCost),expectedStockVersion:version(selStock!.version),businessDate:businessDate(dpDay),supplierReference:dpRef.trim(),reason:dpReason.trim()}),{critical:true,onSuccess:()=>{setDpQty('');setDpCost('');setDpRef('');setDpReason('');}})}>Record direct purchase</Btn></div></Panel>;
}

export function Erp(c:Context){
 const locations=useErpPages(c,'locations','stock_read',rowId('locationId')),items=useErpPages(c,'items','stock_read',rowId('itemId'));
 const readiness=useRead<Row>(c,'erp',qualification&&c.grant('erp','stock_read')?'setup-readiness':'','stock_read',false);
 const [locationName,setLocationName]=useState(''),[itemName,setItemName]=useState(''),[unit,setUnit]=useState('each'),[itemCategory,setItemCategory]=useState(''),[itemType,setItemType]=useState('ingredient'),[itemBrand,setItemBrand]=useState(''),[locEdit,setLocEdit]=useState<Row|null>(null),[itemEdit,setItemEdit]=useState<Row|null>(null),[locActive,setLocActive]=useState(true),[itemActive,setItemActive]=useState(true);
 const [requestUnit,setRequestUnit]=useState(''),[receiveUnit,setReceiveUnit]=useState('');
 const [partyPrior,setPartyPrior]=useState<Row|null>(null);
 const grouped=useErpPages(c,'purchase-batches','procurement_read',rowId('batchId'),true);
 const groupedLine=(v:unknown)=>grouped.data?.some(r=>Array.isArray(r.lineIds)&&r.lineIds.includes(v))??false;
 const stock=useErpPages(c,'stock','stock_read',stockRowId),parties=useErpPages(c,'parties','party_read',rowId('partyId')),prs=useErpPages(c,'purchase-requests','procurement_read',rowId('requestId')),pos=useErpPages(c,'purchase-orders','procurement_read',rowId('orderId')),rrs=useErpPages(c,'receiving-reports','procurement_read',rowId('receiptId')),invoices=useErpPages(c,'supplier-invoices','finance_read',rowId('invoiceId')),docs=useErpPages(c,'documents','finance_read',rowId('documentId')),moves=useRead<Row[]>(c,'erp','movements','stock_read');
 const [stockId,setStockId]=useState(''),[party,setParty]=useState(''),[name,setName]=useState(''),[supplier,setSupplier]=useState(true),[customer,setCustomer]=useState(false),[active,setActive]=useState(true),[stockQty,setStockQty]=useState(''),[cost,setCost]=useState(''),[day,setDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[vendor,setVendor]=useState(''),[req,setReq]=useState(''),[po,setPo]=useState(''),[rr,setRr]=useState(''),[doc,setDoc]=useState(''),[reference,setReference]=useState('');
 const [requestQty,setRequestQty]=useState(''),[requestBudget,setRequestBudget]=useState(''),[orderTotal,setOrderTotal]=useState(''),[receiveQty,setReceiveQty]=useState(''),[purchaseStockId,setPurchaseStockId]=useState(''),[stockSearch,setStockSearch]=useState(''),[stockLocation,setStockLocation]=useState(''),[stockTypeFilter,setStockTypeFilter]=useState('all'),[showInactive,setShowInactive]=useState(false),[receiveDay,setReceiveDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[invoiceDay,setInvoiceDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[invoiceAmount,setInvoiceAmount]=useState('');
 const [settlementAmount,setSettlementAmount]=useState(''),[settlementDay,setSettlementDay]=useState('');
 const [matchOpen,setMatchOpen]=useState(false);
 const [actualReceipt,setActualReceipt]=useState(false),[actualReceiptCost,setActualReceiptCost]=useState('');
 const [receiptUnconfirmed,setReceiptUnconfirmed]=useState(false);
 const [drawer,setDrawer]=useState<''|'guided-add'|'direct-receive'|'quick-adjust'|'pr'|'po-approve'|'po-receive'|'invoice'|'settle'|'party'|'location'|'item'>('');
 const [adjStockSel,setAdjStockSel]=useState(''),[adjKind,setAdjKind]=useState<'waste'|'count'|'transfer'>('waste'),[adjDestSel,setAdjDestSel]=useState(''),[adjQty,setAdjQty]=useState(''),[adjReason,setAdjReason]=useState(''),[adjDay,setAdjDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date())),[adjErr,setAdjErr]=useState('');
 const [guidedStep,setGuidedStep]=useState<'item'|'location'|'opening'|'review'>('item');
 const [countModeTab,setCountModeTab]=useState<'quick'|'cycle'>('quick');
 const [replenTab,setReplenTab]=useState<'direct'|'reorder'>('direct');
 const [gItemMode,setGItemMode]=useState<'new'|'existing'>('new'),[gItemId,setGItemId]=useState(''),[gItemName,setGItemName]=useState(''),[gUnit,setGUnit]=useState('each'),[gItemType,setGItemType]=useState('ingredient'),[gCategory,setGCategory]=useState('Coffee & Tea'),[gBrand,setGBrand]=useState('');
 const [gLocMode,setGLocMode]=useState<'existing'|'new'>('existing'),[gLocId,setGLocId]=useState(''),[gLocName,setGLocName]=useState('');
 const [gIncludeOpening,setGIncludeOpening]=useState(true),[gQty,setGQty]=useState(''),[gCost,setGCost]=useState(''),[gDay,setGDay]=useState(()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date()));
 const [gProgress,setGProgress]=useState<{itemId?:string;locationId?:string;balanceReady?:boolean;received?:boolean}>({});
 const stockRows=stock.data??[],partyRows=parties.data??[];
 const activeItems=(items.data??[]).filter(r=>r.active===true),activeLocations=(locations.data??[]).filter(r=>r.active===true);
 const activeItemIds=new Set(activeItems.map(r=>str(r.itemId))),activeLocationIds=new Set(activeLocations.map(r=>str(r.locationId)));
 const itemRowMap=new Map((items.data??[]).map(x=>[str(x.itemId),x]));
 const itemLabel=(v:unknown)=>str(itemRowMap.get(str(v))?.name??v);
 const locationLabel=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
 const supplierLabel=(v:unknown)=>str(parties.data?.find(x=>x.partyId===v)?.name??v);
 const allStocks:Row[]=stockRows.map(r=>{
  const meta=itemRowMap.get(str(r.itemId));
  const rawType=typeof meta?.itemType==='string'?meta.itemType:'ingredient';
  const catText=typeof meta?.category==='string'&&meta.category.trim()?meta.category.trim():'';
  const brandText=typeof meta?.brand==='string'&&meta.brand.trim()?meta.brand.trim():'';
  return{
   ...r,
   selection:str(r.locationId)+'/'+str(r.itemId),
   itemName:itemLabel(r.itemId),
   locationName:locationLabel(r.locationId),
   itemCategory:catText||'—',
   itemType:rawType,
   itemTypeLabel:ITEM_TYPE_LABELS[rawType]??rawType,
   itemBrand:brandText||'—',
   itemClassification:[brandText,catText].filter(Boolean).join(' · ')||(ITEM_TYPE_LABELS[rawType]??'Ingredient'),
   isActive:activeItemIds.has(str(r.itemId))&&activeLocationIds.has(str(r.locationId)),
  };
 });
 const stocks:Row[]=allStocks.filter(r=>r.isActive===true);
 const adjSourceRow=stocks.find(r=>r.selection===adjStockSel);
 const adjDestRow=stocks.find(r=>r.selection===adjDestSel);
 const searchLower=stockSearch.trim().toLowerCase();
 const visibleStocks=allStocks.filter(r=>
  (showInactive||r.isActive===true)&&
  (!stockLocation||r.locationId===stockLocation)&&
  (stockTypeFilter==='all'||r.itemType===stockTypeFilter)&&
  (!searchLower||`${str(r.itemName)} ${str(r.itemBrand)} ${str(r.itemCategory)} ${str(r.locationName)}`.toLowerCase().includes(searchLower))
 );
 const stockRow=stocks.find(r=>str(r.locationId)+'/'+str(r.itemId)===stockId);
 const pr=grouped.data?prs.data?.find(r=>r.requestId===req&&!groupedLine(r.requestId)):undefined,order=grouped.data?pos.data?.find(r=>r.orderId===po&&!groupedLine(r.orderId)):undefined,receipt=rrs.data?.find(r=>r.receiptId===rr),document=docs.data?.find(r=>r.documentId===doc);
 const purchaseStock=stocks.find(r=>str(r.locationId)+'/'+str(r.itemId)===purchaseStockId);
 const orderStock=stockRows.find(r=>r.locationId===order?.locationId&&r.itemId===order?.itemId);
 const orderUnit=baseUnit(items.data,order?.itemId);
 useEffect(()=>{setReceiveQty('');setReceiveUnit('');setActualReceiptCost('');},[po,order?.version]);
 useEffect(()=>{setSettlementAmount('');setSettlementDay('');},[doc,document?.version]);
 const selectedStock=()=>{if(!stockRow)throw new Error('Select an active stock balance.');return stockRow;};

 const checks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
 const hasCheck=(k:string)=>checks.find(x=>str(x.key)===k||str(x.label).toLowerCase().includes(k.toLowerCase()))?.ready===true;
 const accountingReady=!qualification||!readiness.data||(hasCheck('chart of accounts')&&hasCheck('posting maps')&&hasCheck('accounting period'));

 const date=()=>businessDate(day);
 const op=(action:string,make:()=>Row,meta?:TransactionMeta)=>c.run(()=>erp(action,make()),meta);
 const purchaseIdentity=(r:Row)=>supplierLabel(r.supplierId)+' · '+itemLabel(r.itemId)+' · '+locationLabel(r.locationId);
 const receiptIdentity=(r:Row)=>{const source=pos.data?.find(o=>o.orderId===r.orderId);return supplierLabel(r.supplierId)+' · '+(source?itemLabel(source.itemId)+' · '+locationLabel(source.locationId):'Order '+shortCode(r.orderId,'#'))+' · '+str(r.businessDate)+' · '+shortCode(r.receiptId,'RC-');};
 const [localDest,setLocalDest]=useState('balances');
 const activeDest=c.subRoute&&/^[a-z-]+$/.test(c.subRoute)?c.subRoute:localDest;
 const openPrs=(prs.data??[]).filter(r=>!groupedLine(r.requestId));
 const openPos=(pos.data??[]).filter(r=>!groupedLine(r.orderId));
 const matchedReceiptIds=new Set((invoices.data??[]).map(r=>str(r.receiptId)));
 const unmatchedRrs=(rrs.data??[]).filter(r=>!matchedReceiptIds.has(str(r.receiptId)));
 const pendingPrCount=openPrs.filter(r=>r.state==='requested').length;
 const openPoCount=openPos.filter(r=>typeof r.receivedQuantity==='number'&&typeof r.orderedQuantity==='number'&&r.receivedQuantity<r.orderedQuantity).length;
 const openDocsCount=(docs.data??[]).filter(r=>typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0).length;
 const openApTotal=(docs.data??[]).filter(r=>r.kind==='AP'&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0).reduce((s,r)=>s+Number(r.outstandingCentavos),0);

 useEffect(()=>{
  if(!gLocId&&activeLocations.length===1)setGLocId(str(activeLocations[0].locationId));
 },[gLocId,activeLocations.length]);

 async function runGuidedIntake(){
  let finalItemId=gProgress.itemId||(gItemMode==='existing'?gItemId:'');
  let finalLocId=gProgress.locationId||(gLocMode==='existing'?gLocId:'');
  const chosenItemName=gItemMode==='new'?gItemName.trim():itemLabel(finalItemId);
  const chosenUnit=gItemMode==='new'?gUnit:(baseUnit(items.data,finalItemId)??'units');

  if(!finalItemId){
   const newId=uid();
   const r=await c.run(()=>erp('item',{itemId:newId,name:gItemName.trim(),baseUnit:gUnit,active:true,expectedVersion:null,category:gCategory.trim()||null,itemType:gItemType,brand:gBrand.trim()||null}),{
    title:`Ingredient created — ${gItemName.trim()}`,
    summary:()=>({title:'Ingredient created',message:`${gItemName.trim()} (${gUnit}) created cleanly. Preparing storage balance next.`}),
   });
   if(!r)return;
   finalItemId=newId;
   setGProgress(p=>({...p,itemId:newId}));
  }

  if(!finalLocId){
   const newLocId=uid();
   const r=await c.run(()=>erp('location',{locationId:newLocId,name:gLocName.trim(),active:true,expectedVersion:null}),{
    title:`Storage area created — ${gLocName.trim()}`,
   });
   if(!r)return;
   finalLocId=newLocId;
   setGProgress(p=>({...p,locationId:newLocId}));
  }

  const chosenLocName=gLocMode==='new'&&!gProgress.locationId?gLocName.trim():locationLabel(finalLocId);
  const existingBal=stockRows.find(r=>r.locationId===finalLocId&&r.itemId===finalItemId);
  let balVersion=existingBal?version(existingBal.version):0;

  if(!existingBal&&!gProgress.balanceReady){
   const r=await c.run(()=>erp('stock-key',{key:{locationId:id(finalLocId),itemId:id(finalItemId)}}),{
    title:'Stock balance prepared',
    summary:()=>({title:'Stock balance prepared',message:`${chosenItemName} is now linked to ${chosenLocName}.`}),
   });
   if(!r)return;
   balVersion=0;
   setGProgress(p=>({...p,balanceReady:true}));
  }

  if(gIncludeOpening&&!gProgress.received){
   const qtyNum=quantity(gQty.trim()),costCent=cents(gCost.trim());
   const r=await c.run(()=>erp('receive',{key:{locationId:id(finalLocId),itemId:id(finalItemId)},quantity:qtyNum,costCentavos:costCent,expectedVersion:balVersion,businessDate:businessDate(gDay)}),{
    title:`Opening stock received — ${chosenItemName}`,
    critical:true,
    summary:(_res,replayed)=>({
     title:`Stock received successfully — ${chosenItemName}`,
     message:replayed?`Opening receipt for ${chosenItemName} was already confirmed earlier.`:`Added ${qtyNum} ${chosenUnit} (${money(costCent)}) to ${chosenLocName}.`,
     details:[
      {label:'Ingredient',value:chosenItemName},
      {label:'Storage location',value:chosenLocName},
      {label:'Quantity added',value:`${qtyNum} ${chosenUnit}`},
      {label:'Total acquisition cost',value:money(costCent)},
     ],
    }),
   });
   if(!r)return;
   setGProgress(p=>({...p,received:true}));
  }

  setGItemName('');setGBrand('');setGLocName('');setGQty('');setGCost('');setGProgress({});setDrawer('');
 }
 const itemsScreen=<Panel title="Ingredients & packaged items" subtitle="Organize raw ingredients, packaged retail items, and cups/packaging by category, type, and brand" action={
  <div className="action-row">
   {(c.grant('erp','stock_setup')||c.grant('erp','execute'))&&<Btn disabled={c.busy} onClick={()=>{setGProgress({});setGuidedStep('item');setGItemMode('new');setGItemName('');setGBrand('');setGQty('');setGCost('');setDrawer('guided-add');}}>+ Add with opening stock</Btn>}
   {c.grant('erp','stock_setup')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>{setItemEdit(null);setItemName('');setUnit('g');setItemType('ingredient');setItemCategory('Coffee & Tea');setItemBrand('');setItemActive(true);setDrawer('item');}}>+ Add ingredient / item</button>}
  </div>
 }>
  <p className="muted">Only active items appear in receiving, recipes, and counts. Create sellable drinks and pastries under <a href="#/menu">Menu &amp; products</a>.</p>
  <Freshness q={items}/><MoreRecords label="Ingredients" q={items} busy={c.busy}/>
  {items.data?items.data.length>0?<Table rows={items.data.map(r=>({...r,typeLabel:ITEM_TYPE_LABELS[str(r.itemType)]??'Raw ingredient',categoryLabel:typeof r.category==='string'&&r.category.trim()?r.category:'—',brandLabel:typeof r.brand==='string'&&r.brand.trim()?r.brand:'—'}))} cols={[['name','Ingredient or item'],['typeLabel','Type'],['categoryLabel','Category'],['brandLabel','Brand'],['baseUnit','Unit'],['active','Active']]} action={c.grant('erp','stock_setup')?r=><button type="button" className="secondary compact-btn" onClick={()=>{setItemEdit(r);setItemName(str(r.name));setUnit(str(r.baseUnit));setItemType(typeof r.itemType==='string'?r.itemType:'ingredient');setItemCategory(typeof r.category==='string'?r.category:'');setItemBrand(typeof r.brand==='string'?r.brand:'');setItemActive(r.active===true);setDrawer('item');}}>Edit</button>:undefined}/>:<EmptyState title="No inventory items" message="Add ingredients (beans, milk, syrups, cups) with their base units, category, and brand."/>:<Loading q={items}/>}
 </Panel>;

 const locationsScreen=<Panel title="Storage locations" subtitle="Branch bars, pantries, and storage rooms holding physical stock" action={
  c.grant('erp','stock_setup')&&<Btn disabled={c.busy} onClick={()=>{setLocEdit(null);setLocationName('');setLocActive(true);setDrawer('location');}}>+ Add location</Btn>
 }>
  <Freshness q={locations}/><MoreRecords label="Locations" q={locations} busy={c.busy}/>
  {locations.data?locations.data.length>0?<Table rows={locations.data} cols={[['name','Location'],['active','Active']]} action={c.grant('erp','stock_setup')?r=><button type="button" className="secondary compact-btn" onClick={()=>{setLocEdit(r);setLocationName(str(r.name));setLocActive(r.active===true);setDrawer('location');}}>Edit</button>:undefined}/>:<EmptyState title="No locations" message="Add your main counter, bar, or kitchen storage locations."/>:<Loading q={locations}/>}
 </Panel>;

 const stockBalancesScreen=<div className="thermal-stack">
  <StatStrip items={[
   {label:'Active stock balances',value:stocks.length},
   {label:'Open purchase orders',value:openPoCount,hint:pendingPrCount>0?`${pendingPrCount} requests pending`:undefined,onClick:()=>{setLocalDest('orders');window.location.hash='#/erp/orders';}},
   {label:'Open payables',value:money(openApTotal),onClick:()=>{setLocalDest('payables');window.location.hash='#/erp/payables';}}
  ]}/>
  <Panel title="Stock balances" subtitle="Current active ingredient and packaged stock inventory by storage location" action={
  <div className="action-row">
   {(c.grant('erp','stock_setup')||c.grant('erp','execute'))&&<Btn disabled={c.busy} onClick={()=>{setGProgress({});setGuidedStep('item');setGItemMode('new');setGItemName('');setGQty('');setGCost('');setDrawer('guided-add');}}>+ Add ingredient &amp; opening stock</Btn>}
   {c.grant('erp','execute')&&<button type="button" className="secondary" disabled={c.busy||!stocks.length} onClick={()=>{setStockId('');setStockQty('');setCost('');setDrawer('direct-receive');}}>Direct restock</button>}
  </div>
 }>
  {!accountingReady&&(
   <div className="notice" role="status">
    <div>
     <strong>Bookkeeping or open accounting month required for stock receipts</strong>
     <span>Initialize café bookkeeping and open the current month in Guided Setup before recording monetary stock receipts.</span>
    </div>
    <a className="primary-link-btn" href="#/setup">Open Guided Setup →</a>
   </div>
  )}
  <Freshness q={stock}/><MoreRecords label="Stock balances" q={stock} busy={c.busy}/>
  {stock.data?<>
   <div className="inbox-filters" role="group" aria-label="Filter stock by item type" style={{marginBottom:'10px'}}>
    {([['all','All items'],['ingredient','Raw ingredients'],['packaged_retail','Packaged retail'],['packaging','Cups & packaging'],['supply','Supplies']] as [string,string][]).map(([val,lbl])=>(
     <button key={val} type="button" className={'inbox-filter-btn'+(stockTypeFilter===val?' active':'')} onClick={()=>setStockTypeFilter(val)}>
      <span>{lbl}</span>
     </button>
    ))}
   </div>
   <div className="form-stack form-grid-2">
    <Input label="Find ingredient, brand, or category" value={stockSearch} set={setStockSearch} placeholder="Search Espresso Beans, Oatside, Dairy…"/>
    <Pick label="Filter storage location" rows={locations.data??[]} field="locationId" display={r=>str(r.name)+(r.active===false?' (Inactive)':'')} value={stockLocation} set={setStockLocation}/>
   </div>
   <div className="action-row" style={{justifyContent:'space-between',marginBottom:'10px'}}>
    <CheckCard compact label="Show inactive items & locations (read-only history)" checked={showInactive} onChange={setShowInactive}/>
    <div className="action-row">
     {qualification&&<a className="secondary-link-btn" href="#/fulfillment/popups">Pop-Up Stalls →</a>}
     <a className="secondary-link-btn" href="#/erp/orders">Purchase orders →</a>
     <a className="secondary-link-btn" href="#/erp/activity">Stock movements →</a>
    </div>
   </div>
   {visibleStocks.length>0?(
    <Table
     rows={visibleStocks}
     displayCell={stockCells(items.data,['onHand','reserved','allocated','available'])}
     rowState={r=>r.isActive===false?'inactive':typeof r.available==='number'&&r.available<=0?'out':'active'}
     cols={[['itemName','Item'],['itemClassification','Brand & category'],['locationName','Location'],['onHand','On hand'],['available','Available'],['valueCentavos','Carrying value',true]]}
     action={(c.grant('erp','execute')||c.grant('erp','stock_manage'))?r=>r.isActive===true?(
      <div className="action-row">
       {c.grant('erp','execute')&&<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setStockId(str(r.selection));setStockQty('');setCost('');setDrawer('direct-receive');}}>Restock</button>}
       {c.grant('erp','stock_manage')&&<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setAdjStockSel(str(r.selection));setAdjKind('waste');setAdjDestSel('');setAdjQty('');setAdjReason('');setAdjErr('');setDrawer('quick-adjust');}}>Adjust</button>}
      </div>
     ):<span className="muted" style={{fontSize:'12px'}}>Inactive</span>:undefined}
    />
   ):<EmptyState title="No matching active stock balances" message="Add an ingredient with opening stock above, or clear search filters." action={(c.grant('erp','stock_setup')||c.grant('erp','execute'))?<Btn disabled={c.busy} onClick={()=>{setGProgress({});setGuidedStep('item');setDrawer('guided-add');}}>+ Add ingredient &amp; opening stock</Btn>:undefined}/>}
  </>:<Loading q={stock}/>}
  </Panel>
 </div>;

 const partiesScreen=<Panel title="Suppliers & customers directory" subtitle="Manage vendors for ingredients and approved customer credit accounts" action={
  c.grant('erp','party_write')&&<Btn disabled={c.busy} onClick={()=>{setPartyPrior(null);setParty('');setName('');setSupplier(true);setCustomer(false);setActive(true);setDrawer('party');}}>+ Add supplier / customer</Btn>
 }>
  <Freshness q={parties}/><MoreRecords label="Suppliers and customers" q={parties} busy={c.busy}/>
  {parties.data?parties.data.length>0?<Table rows={parties.data} cols={[['name','Name'],['supplier','Supplier'],['customer','Customer'],['active','Active']]} action={c.grant('erp','party_write')?r=><button type="button" className="secondary compact-btn" onClick={()=>{setPartyPrior(r);setParty(id(r.partyId));setName(str(r.name));setSupplier(r.supplier===true);setCustomer(r.customer===true);setActive(r.active===true);setDrawer('party');}}>Edit</button>:undefined}/>:<EmptyState title="No suppliers or customers" message="Add suppliers for coffee beans, dairy, and packaging."/>:<Loading q={parties}/>}
 </Panel>;
 const ordersScreen=<Panel title="Single-item purchase orders & invoices" subtitle="Standard supplier purchasing workflow: 1. Request -> 2. Approve & issue PO -> 3. Receive delivery -> 4. Match invoice" action={
  <div className="action-row">
   {c.grant('erp','purchase_request')&&<Btn disabled={c.busy} onClick={()=>setDrawer('pr')}>1. New request</Btn>}
   {(c.grant('erp','approve_purchase')||c.grant('erp','purchase_order'))&&<button type="button" className="secondary" disabled={c.busy||!openPrs.length} onClick={()=>setDrawer('po-approve')}>2. Approve / PO{pendingPrCount?` (${pendingPrCount})`:''}</button>}
   {c.grant('erp','purchase_receive')&&<button type="button" className="secondary" disabled={c.busy||!openPoCount} onClick={()=>setDrawer('po-receive')}>3. Receive{openPoCount?` (${openPoCount})`:''}</button>}
   {c.grant('erp','ap_invoice')&&<button type="button" className="secondary" disabled={c.busy||!unmatchedRrs.length} onClick={()=>setDrawer('invoice')}>4. Match invoice{unmatchedRrs.length?` (${unmatchedRrs.length})`:''}</button>}
   {c.grant('erp','ap_invoice')&&c.grant('erp','procurement_read')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setMatchOpen(true)}>Match to order &amp; receipt</button>}
  </div>
 }>
  <Freshness q={prs}/><MoreRecords label="Purchase requests" q={prs} busy={c.busy}/><MoreRecords label="Purchase orders" q={pos} busy={c.busy}/><MoreRecords label="Receiving reports" q={rrs} busy={c.busy}/><MoreRecords label="Supplier invoices" q={invoices} busy={c.busy}/>
  {pos.data||prs.data?<>
   {openPrs.length>0&&(
    <>
     <h3>Purchase requests</h3>
     <Table rows={openPrs.map(r=>({...r,supplierName:supplierLabel(r.supplierId),itemName:itemLabel(r.itemId),stateLabel:humanStatus(r.state)}))} displayCell={stockCells(items.data,['quantity'])} cols={[['supplierName','Supplier'],['itemName','Item'],['quantity','Qty'],['ceilingCentavos','Budget',true],['stateLabel','Status']]} action={r=><button type="button" className="secondary compact-btn" onClick={()=>{setReq(id(r.requestId));setOrderTotal('');setDrawer('po-approve');}}>Review</button>}/>
    </>
   )}
   <h3>Purchase orders</h3>
   {openPos.length>0?<Table rows={openPos.map(r=>({...r,supplierName:supplierLabel(r.supplierId),itemName:itemLabel(r.itemId)}))} displayCell={stockCells(items.data,['receivedQuantity','orderedQuantity'])} cols={[['supplierName','Supplier'],['itemName','Item'],['receivedQuantity','Received'],['orderedQuantity','Ordered'],['totalCentavos','Order total',true]]} action={c.grant('erp','purchase_receive')?r=>typeof r.receivedQuantity==='number'&&typeof r.orderedQuantity==='number'&&r.receivedQuantity<r.orderedQuantity?<button type="button" className="secondary compact-btn" onClick={()=>{setPo(id(r.orderId));setReceiveQty('');setDrawer('po-receive');}}>Receive</button>:null:undefined}/>:<EmptyState title="No single-item purchase orders" message="Need direct restocking without a PO? Receive directly from Stock balances." action={<a className="secondary-link-btn" href="#/erp/balances">Go to Stock balances →</a>}/>}
  </>:<Loading q={pos}/>}
 </Panel>;

 const payablesScreen=<Panel title="Open bills, payables & settlements" subtitle="Outstanding supplier invoices and customer receivable documents" action={
  c.grant('erp','settle_document')&&<Btn disabled={c.busy||!docs.data?.some(r=>r.kind==='AP'&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0)} onClick={()=>setDrawer('settle')}>Record supplier payment</Btn>
 }>
  <Freshness q={docs}/><MoreRecords label="Open documents" q={docs} busy={c.busy}/>
  {docs.data?docs.data.length>0?<Table rows={docs.data.map(r=>({...r,partyName:partyRows.find(p=>p.partyId===r.partyId)?.name??shortCode(r.partyId),kindLabel:humanStatus(r.kind),billStatus:typeof r.outstandingCentavos==='number'&&r.outstandingCentavos<=0?'Paid':'Open'}))} cols={[['partyName','Party'],['kindLabel','Type'],['principalCentavos','Principal',true],['outstandingCentavos','Outstanding',true],['billStatus','Status'],['businessDate','Date']]} action={c.grant('erp','settle_document')?r=>r.kind==='AP'&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0?<button type="button" className="secondary compact-btn" onClick={()=>{setDoc(id(r.documentId));setSettlementAmount('');setSettlementDay('');setDrawer('settle');}}>Pay bill</button>:<span className="muted" style={{fontSize:'12px'}}>Settled</span>:undefined}/>:<EmptyState title="No open payables or receivables" message="Matched supplier invoices and customer credit accounts appear here."/>:<Loading q={docs}/>}
 </Panel>;

 const activityScreen=<Panel title="Stock movement ledger" subtitle="Immutable audit history of stock receipts, sales consumption, counts, waste, and transfers" action={
  (c.grant('erp','journal_read')||c.grant('erp','finance_read'))&&<a className="secondary-link-btn" href="#/reports">Open full financial reports →</a>
 }>
  <Freshness q={moves}/>
  {moves.data?moves.data.length>0?<Table rows={moves.data.map(r=>({...r,movementLabel:humanPosting(r.effectKind),sourceRef:shortCode(r.sourceId)}))} displayCell={stockCells(items.data,['quantityDelta'])} cols={[['movementLabel','Movement'],['quantityDelta','Quantity change'],['valueDeltaCentavos','Value change',true],['sourceRef','Reference']]}/>:<EmptyState title="No stock movements yet" message="Stock receipts, sales, and adjustments appear here once posted."/>:<Loading q={moves}/>}
 </Panel>;

 const categories:SubnavCategory[]=[
  {
   id:'stock',
   label:'Stock & lots',
   badge:stocks.length||undefined,
   items:[
    {id:'balances',label:'Stock balances',badge:stocks.length||undefined},
    ...(c.grant('erp','stock_manage')||c.grant('erp','approve_finance')||c.grant('erp','stock_read')?[{id:'counts',label:'Physical counts'}]:[]),
    ...(c.grant('erp','stock_manage')||c.grant('erp','approve_finance')?[{id:'adjustments',label:'Waste, transfers & returns'}]:[]),
    ...(qualification&&(c.grant('erp','stock_read')||c.grant('erp','stock_manage'))?[{id:'lots',label:'Lots & expiry'}]:[]),
   ],
  },
  ...(c.grant('erp','procurement_read')||c.grant('erp','purchase_request')||c.grant('erp','purchase_receive')?[{
   id:'purchasing',
   label:'Purchasing & receiving',
   badge:openPoCount+pendingPrCount||undefined,
   items:[
    {id:'orders',label:'Purchase requests & orders',badge:openPoCount+pendingPrCount||undefined},
    {id:'batches',label:'Multi-line batches'},
    ...(qualification&&c.grant('erp','procurement_read')?[{id:'replenishment',label:'Direct buy & reorder'}]:[]),
   ],
  }]:[]),
  ...(c.grant('erp','finance_read')||c.grant('erp','party_read')?[{
   id:'suppliers',
   label:'Suppliers & payables',
   badge:openDocsCount||undefined,
   items:[
    ...(c.grant('erp','finance_read')?[{id:'payables',label:'Bills & payables',badge:openDocsCount||undefined}]:[]),
    ...(c.grant('erp','party_read')?[{id:'parties',label:'Suppliers & customers'}]:[]),
    ...(qualification&&c.grant('erp','finance_read')?[{id:'disbursements',label:'Disbursements'}]:[]),
    {id:'receivables',label:'Customer receivables'},
   ],
  }]:[]),
  {
   id:'storage',
   label:'Storage & units',
   items:[
    {id:'items',label:'Ingredients & items'},
    {id:'locations',label:'Storage locations'},
    ...(qualification?[{id:'units',label:'Purchasing units'}]:[]),
   ],
  },
  {
   id:'history',
   label:'Stock activity',
   items:[{id:'activity',label:'Stock movements'}],
  },
 ];

 const allItems=categories.flatMap(cat=>cat.items);
 const currentDest=allItems.some(i=>i.id===activeDest)?activeDest:'balances';

 function renderScreen(){
  switch(currentDest){
   case 'counts':return (
    <div className="thermal-stack">
     <div className="segmented-switch" role="group" aria-label="Physical count mode">
      <button type="button" className={countModeTab==='quick'?'active':''} aria-pressed={countModeTab==='quick'} onClick={()=>setCountModeTab('quick')}>Quick physical count</button>
      <button type="button" className={countModeTab==='cycle'?'active':''} aria-pressed={countModeTab==='cycle'} onClick={()=>setCountModeTab('cycle')}>Cycle count sessions</button>
     </div>
     {countModeTab==='quick'?<StockOperations c={c} mode="count"/>:<CycleCountSessions c={c} stocks={stocks}/>}
    </div>
   );
   case 'adjustments':return <StockOperations c={c} mode="movement"/>;
   case 'lots':return <InventoryLots {...c}/>;
   case 'orders':return (
    <div className="thermal-stack">
     <InlineGuide
      title="How purchasing works (4 simple steps)"
      steps={[
       'Request: Buyer submits a Purchase Request with supplier, quantity, and max budget.',
       'Approve & PO: Manager approves the request (dual control) and issues an official Purchase Order.',
       'Receive: When supplies arrive, record the physical delivery quantity and date to add stock.',
       'Match invoice: Match the supplier’s paper/PDF bill against the receipt before paying it in Bills & payables.',
      ]}
      nextLinks={[
       {label:'Stock balances',href:'#/erp/balances'},
       {label:'Bills & payables',href:'#/erp/payables'},
      ]}
     />
     {ordersScreen}
    </div>
   );
   case 'batches':return <PurchaseBatches {...c}/>;
   case 'replenishment':return (
    <div className="thermal-stack">
     <div className="segmented-switch" role="group" aria-label="Direct purchase and reorder views">
      <button type="button" className={replenTab==='direct'?'active':''} aria-pressed={replenTab==='direct'} onClick={()=>setReplenTab('direct')}>Direct petty-cash purchase</button>
      <button type="button" className={replenTab==='reorder'?'active':''} aria-pressed={replenTab==='reorder'} onClick={()=>setReplenTab('reorder')}>Reorder levels &amp; suggestions</button>
     </div>
     {replenTab==='direct'?<DirectPurchasePanel c={c} stocks={stocks} parties={partyRows}/>:<Replenishment {...c}/>}
    </div>
   );
   case 'payables':return payablesScreen;
   case 'parties':return partiesScreen;
   case 'disbursements':return <SupplierDisbursements {...c}/>;
   case 'receivables':return <Receivables {...c}/>;
   case 'items':return itemsScreen;
   case 'locations':return locationsScreen;
   case 'units':return <PurchasingUnits {...c}/>;
   case 'activity':return activityScreen;
   default:return stockBalancesScreen;
  }
 }

 const guidedSelItem=gItemMode==='existing'?gItemId:(gProgress.itemId??'');
 const guidedSelLoc=gLocMode==='existing'?gLocId:(gProgress.locationId??'');
 const guidedUnit=gItemMode==='new'?gUnit:(baseUnit(items.data,guidedSelItem)??'base unit');
 const guidedExistingBal=guidedSelItem&&guidedSelLoc?stockRows.find(r=>r.itemId===guidedSelItem&&r.locationId===guidedSelLoc):undefined;
 const gItemReady=gItemMode==='new'?(!!gProgress.itemId||!!gItemName.trim()):!!gItemId;
 const gLocReady=gLocMode==='existing'?!!gLocId:(!!gProgress.locationId||!!gLocName.trim());
 const gOpeningReady=!gIncludeOpening||(accountingReady&&!!gQty.trim()&&!!gCost.trim()&&!!gDay);
 const guidedSteps:WizardStep[]=[
  {id:'item',title:'Item',summary:'Create a new ingredient or choose an existing active item.',done:gItemReady},
  {id:'location',title:'Location',summary:'Pick the active storage bar or pantry for this stock balance.',done:gLocReady,disabled:!gItemReady},
  {id:'opening',title:'Opening stock',summary:'Optionally receive starting quantity and acquisition cost.',done:gOpeningReady,disabled:!gItemReady||!gLocReady},
  {id:'review',title:'Review',summary:'Confirm checkpoints and save to the server.',done:false,disabled:!gItemReady||!gLocReady||!gOpeningReady},
 ];
 return (
  <div className="thermal-stack">
   <Subnav categories={categories} activeId={currentDest} baseRoute="erp" onSelect={setLocalDest} ariaLabel="Inventory and purchasing navigation"/>
   {renderScreen()}

   <Dialog open={drawer==='guided-add'} onClose={()=>setDrawer('')} title="Add ingredient & opening stock" subtitle="Stepped intake with resumable server checkpoints" variant="drawer-right" size="lg">
    {(gProgress.itemId||gProgress.locationId||gProgress.balanceReady)&&(
     <div className="notice compact-notice" role="status" style={{marginBottom:'10px'}}>
      <strong>Confirmed checkpoints preserved</strong>
      <span>{gProgress.itemId?'Ingredient saved ✓':'Ingredient pending'} · {gProgress.locationId||gLocMode==='existing'?'Location ready ✓':'Location pending'} · {gProgress.balanceReady||guidedExistingBal?'Balance prepared ✓':'Balance pending'}</span>
     </div>
    )}
    <Wizard
     ariaLabel="Add ingredient wizard"
     steps={guidedSteps}
     activeStepId={guidedStep}
     onSelectStep={sid=>setGuidedStep(sid as 'item'|'location'|'opening'|'review')}
     footer={
      guidedStep==='item'?(
       <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
        <button type="button" className="primary" disabled={!gItemReady} onClick={()=>setGuidedStep('location')}>Next: Location →</button>
       </div>
      ):guidedStep==='location'?(
       <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
        <button type="button" className="secondary" onClick={()=>setGuidedStep('item')}>← Back</button>
        <button type="button" className="primary" disabled={!gLocReady} onClick={()=>setGuidedStep('opening')}>Next: Opening stock →</button>
       </div>
      ):guidedStep==='opening'?(
       <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
        <button type="button" className="secondary" onClick={()=>setGuidedStep('location')}>← Back</button>
        <button type="button" className="primary" disabled={!gOpeningReady} onClick={()=>setGuidedStep('review')}>Next: Review →</button>
       </div>
      ):(
       <div className="action-row" style={{justifyContent:'space-between',width:'100%'}}>
        <button type="button" className="secondary" disabled={c.busy} onClick={()=>setGuidedStep('opening')}>← Back</button>
        <Btn disabled={c.busy||!gItemReady||!gLocReady||!gOpeningReady} onClick={()=>void runGuidedIntake()}>
         {c.submitting?'Saving…':gIncludeOpening?'Save & receive opening stock':'Save & prepare stock balance'}
        </Btn>
       </div>
      )
     }
    >
     {guidedStep==='item'&&(
      <div className="form-stack" style={{marginTop:0}}>
       <div className="segmented-switch" role="group" aria-label="Ingredient choice">
        <button type="button" className={gItemMode==='new'?'active':''} disabled={c.busy||!!gProgress.itemId} onClick={()=>setGItemMode('new')}>+ New ingredient</button>
        <button type="button" className={gItemMode==='existing'?'active':''} disabled={c.busy||!!gProgress.itemId||!activeItems.length} onClick={()=>setGItemMode('existing')}>Existing active item</button>
       </div>
       {gItemMode==='new'?(
        <div className="form-stack" style={{marginTop:0}}>
         <div>
          <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick café presets (auto-sets type, category &amp; unit):</small>
          <div className="action-row" style={{gap:'6px'}}>
           {QUICK_ITEM_PRESETS.map(p=>(
            <button key={p.label} type="button" className="secondary compact-btn" disabled={!!gProgress.itemId} onClick={()=>{setGUnit(p.unit);setGItemType(p.itemType);setGCategory(p.category);}}>{p.label} ({p.unit})</button>
           ))}
          </div>
         </div>
         <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <Input label="Ingredient name" value={gItemName} set={setGItemName} placeholder="e.g. Fresh Milk, Espresso Beans"/>
          <label>Base unit<select aria-label="Base unit" value={gUnit} disabled={!!gProgress.itemId} onChange={e=>setGUnit(e.target.value)}><option value="each">each (cups / pieces)</option><option value="g">g (grams)</option><option value="ml">ml (milliliters)</option></select></label>
         </div>
         <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <label>Item type
           <select aria-label="Item type" value={gItemType} disabled={!!gProgress.itemId} onChange={e=>setGItemType(e.target.value)}>
            {ITEM_TYPE_OPTIONS.map(([val,lbl])=><option key={val} value={val}>{lbl}</option>)}
           </select>
          </label>
          <label>Category
           <select aria-label="Item category" value={gCategory} disabled={!!gProgress.itemId} onChange={e=>setGCategory(e.target.value)}>
            <option value="">Uncategorized</option>
            {ITEM_CATEGORIES.map(cat=><option key={cat} value={cat}>{cat}</option>)}
           </select>
          </label>
         </div>
         <Input label="Brand (optional)" value={gBrand} set={setGBrand} placeholder="e.g. Oatside, Torani, Highland Roasters"/>
        </div>
       ):(
        <Pick label="Active ingredient" rows={activeItems} field="itemId" display={r=>`${str(r.name)}${typeof r.brand==='string'&&r.brand?' · '+r.brand:''} (${str(r.baseUnit)})`} value={gItemId} set={setGItemId}/>
       )}
      </div>
     )}
     {guidedStep==='location'&&(
      <div className="form-stack" style={{marginTop:0}}>
       <div className="segmented-switch" role="group" aria-label="Storage location choice">
        <button type="button" className={gLocMode==='existing'?'active':''} disabled={c.busy||!!gProgress.locationId} onClick={()=>setGLocMode('existing')}>Existing active location</button>
        <button type="button" className={gLocMode==='new'?'active':''} disabled={c.busy||!!gProgress.locationId} onClick={()=>setGLocMode('new')}>+ New location</button>
       </div>
       {gLocMode==='existing'?(
        <Pick label="Active storage location" rows={activeLocations} field="locationId" display={r=>str(r.name)} value={gLocId} set={setGLocId}/>
       ):(
        <Input label="New storage location name" value={gLocName} set={setGLocName} placeholder="e.g. Main Bar"/>
       )}
      </div>
     )}
     {guidedStep==='opening'&&(
      <div className="form-stack" style={{marginTop:0}}>
       <CheckCard label="Receive opening stock quantity & acquisition cost now" checked={gIncludeOpening} onChange={setGIncludeOpening}/>
       {gIncludeOpening&&(
        <>
         {!accountingReady&&(
          <div className="notice compact-notice" role="alert" style={{marginBottom:0}}>
           <strong>Bookkeeping setup needed for opening stock receipt</strong>
           <span>Uncheck opening stock to prepare just the item/balance now, or initialize bookkeeping and open the month in <a href="#/setup">Guided Setup</a> first.</span>
          </div>
         )}
         <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <Input label={`Starting quantity (${guidedUnit})`} value={gQty} set={setGQty} inputMode="decimal" placeholder="1000"/>
          <Input label="Total acquisition cost (PHP)" value={gCost} set={setGCost} inputMode="decimal" placeholder="950.00"/>
         </div>
         <Input label="Receipt date" type="date" value={gDay} set={setGDay}/>
        </>
       )}
      </div>
     )}
     {guidedStep==='review'&&(
      <div className="form-stack" style={{marginTop:0}}>
       <div className="wizard-review-grid">
        <div className="wizard-review-item"><span>Ingredient</span><strong>{gItemMode==='new'?gItemName.trim():itemLabel(gItemId)} ({guidedUnit})</strong></div>
        <div className="wizard-review-item"><span>Location</span><strong>{gLocMode==='new'?gLocName.trim():locationLabel(gLocId)}</strong></div>
        <div className="wizard-review-item"><span>Opening stock</span><strong>{gIncludeOpening?`${gQty.trim()} ${guidedUnit} · ₱${gCost.trim()}`:'Prepare balance only (0 on hand)'}</strong></div>
       </div>
       <p className="muted" style={{margin:0}}>Each server checkpoint saves independently. If a later step fails, already confirmed steps are preserved and resumed cleanly without duplicates.</p>
      </div>
     )}
    </Wizard>
   </Dialog>

   <Dialog open={drawer==='location'} onClose={()=>setDrawer('')} title={locEdit?'Edit storage location':'Add storage location'} variant="drawer-right">
    <div className="form-stack">
     <Input label="Location name" value={locationName} set={setLocationName} placeholder="e.g. Main Bar, Kitchen Store"/>
     <CheckCard label="Location active" checked={locActive} onChange={setLocActive}/>
     <Btn disabled={c.busy||!locationName.trim()||!c.grant('erp','stock_setup')} onClick={()=>void op('location',()=>({locationId:locEdit?id(locEdit.locationId):uid(),name:locationName.trim(),active:locActive,expectedVersion:locEdit?version(locEdit.version):null}),{title:`Storage location saved — ${locationName.trim()}`,onSuccess:()=>setDrawer('')})}>Save location</Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='item'} onClose={()=>setDrawer('')} title={itemEdit?'Edit inventory item':'Add ingredient / material'} subtitle="Organize by type, category & brand (base units cannot change once created)" variant="drawer-right">
    <div className="form-stack">
     {!itemEdit&&(
      <div>
       <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick café presets:</small>
       <div className="action-row" style={{gap:'6px'}}>
        {QUICK_ITEM_PRESETS.map(p=>(
         <button key={p.label} type="button" className="secondary compact-btn" onClick={()=>{setUnit(p.unit);setItemType(p.itemType);setItemCategory(p.category);}}>{p.label} ({p.unit})</button>
        ))}
       </div>
      </div>
     )}
     <Input label="Item name" value={itemName} set={setItemName} placeholder="e.g. Oat Milk 1L, Espresso Beans"/>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <label>Base unit<select aria-label="Base unit" value={unit} disabled={!!itemEdit} onChange={e=>setUnit(e.target.value)}><option>each</option><option>g</option><option>ml</option></select></label>
      <label>Item type
       <select aria-label="Item type" value={itemType} onChange={e=>setItemType(e.target.value)}>
        {ITEM_TYPE_OPTIONS.map(([val,lbl])=><option key={val} value={val}>{lbl}</option>)}
       </select>
      </label>
     </div>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <label>Category
       <select aria-label="Category" value={itemCategory} onChange={e=>setItemCategory(e.target.value)}>
        <option value="">Uncategorized</option>
        {ITEM_CATEGORIES.map(cat=><option key={cat} value={cat}>{cat}</option>)}
       </select>
      </label>
      <Input label="Brand (optional)" value={itemBrand} set={setItemBrand} placeholder="e.g. Oatside, Torani"/>
     </div>
     <CheckCard label="Item active" checked={itemActive} onChange={setItemActive}/>
     <Btn disabled={c.busy||!itemName.trim()||!c.grant('erp','stock_setup')} onClick={()=>void op('item',()=>({itemId:itemEdit?id(itemEdit.itemId):uid(),name:itemName.trim(),baseUnit:unit,active:itemActive,expectedVersion:itemEdit?version(itemEdit.version):null,category:itemCategory.trim()||null,itemType,brand:itemBrand.trim()||null}),{title:`Ingredient saved — ${itemName.trim()}`,onSuccess:()=>setDrawer('')})}>Save item</Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='quick-adjust'} onClose={()=>setDrawer('')} title={adjSourceRow?`Adjust stock · ${str(adjSourceRow.itemName)}`:'Quick stock adjustment'} subtitle="Submits a controlled stock adjustment request for manager approval (dual control)" variant="drawer-right">
    {adjSourceRow&&(()=>{
     const u=baseUnit(items.data,adjSourceRow.itemId);
     const onHand=typeof adjSourceRow.onHand==='number'?adjSourceRow.onHand:0;
     const avail=typeof adjSourceRow.available==='number'?adjSourceRow.available:0;
     const parsed=adjQty.trim()?Number(adjQty.trim()):NaN;
     const validNum=Number.isFinite(parsed)&&(adjKind==='count'?parsed>=0:parsed>0);
     const removal=validNum?(adjKind==='count'?onHand-parsed:parsed):0;
     const projectedOnHand=validNum?(adjKind==='count'?parsed:onHand-parsed):onHand;
     const overAvail=validNum&&removal>avail;
     const positiveCount=validNum&&adjKind==='count'&&removal<0;
     const destChoices=stocks.filter(r=>r.itemId===adjSourceRow.itemId&&r.locationId!==adjSourceRow.locationId);
     return (
      <div className="form-stack" style={{marginTop:0}}>
       <div className="segmented-switch" role="group" aria-label="Adjustment mode">
        <button type="button" className={adjKind==='waste'?'active':''} onClick={()=>{setAdjKind('waste');setAdjQty('');setAdjErr('');}}>Waste / Spoilage</button>
        <button type="button" className={adjKind==='count'?'active':''} onClick={()=>{setAdjKind('count');setAdjQty('');setAdjErr('');}}>Physical Count</button>
        <button type="button" className={adjKind==='transfer'?'active':''} onClick={()=>{setAdjKind('transfer');setAdjQty('');setAdjErr('');}}>Transfer</button>
       </div>
       <div className="wizard-review-grid">
        <div className="wizard-review-item"><span>Location</span><strong>{str(adjSourceRow.locationName)}</strong></div>
        <div className="wizard-review-item"><span>Current on hand</span><strong className="mono-num">{stockAmount(onHand,u)}</strong></div>
        <div className="wizard-review-item"><span>Available</span><strong className="mono-num">{stockAmount(avail,u)}</strong></div>
        <div className="wizard-review-item"><span>After adjustment</span><strong className="mono-num">{validNum?stockAmount(Math.max(0,projectedOnHand),u):'—'}</strong></div>
       </div>
       {adjKind==='transfer'&&(
        destChoices.length>0?(
         <Pick label="Destination storage area" rows={destChoices} field="selection" display={r=>`${str(r.locationName)} (${stockAmount(r.onHand,u)} on hand)`} value={adjDestSel} set={setAdjDestSel}/>
        ):(
         <div className="notice" role="alert"><strong>No second storage balance for this item</strong><span>Add or link this ingredient to a second storage location before transferring.</span></div>
        )
       )}
       <Input label={adjKind==='count'?`Actual counted quantity (${unitText(u)})`:adjKind==='transfer'?`Transfer quantity (${unitText(u)})`:`Waste / spoiled quantity (${unitText(u)})`} value={adjQty} set={v=>{setAdjQty(v);setAdjErr('');}} inputMode="decimal" placeholder={adjKind==='count'?String(onHand):'50'}/>
       {overAvail&&<div className="notice" role="alert"><strong>Exceeds available stock</strong><span>Only {stockAmount(avail,u)} is available (reserved stock cannot be removed).</span></div>}
       {positiveCount&&<div className="notice" role="alert"><strong>Count higher than current on hand</strong><span>Positive count additions require a stock receipt instead of a count adjustment.</span></div>}
       <Input label="Business date" type="date" value={adjDay} set={setAdjDay}/>
       <div>
        <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick reason:</small>
        <div className="action-row" style={{gap:'6px'}}>
         {ADJUST_REASON_PRESETS[adjKind].map(r=>(
          <button key={r} type="button" className={adjReason===r?'primary compact-btn':'secondary compact-btn'} onClick={()=>setAdjReason(r)}>{r}</button>
         ))}
        </div>
       </div>
       <Input label="Reason" value={adjReason} set={setAdjReason} placeholder="Why is stock being adjusted?"/>
       {adjErr&&<div className="notice" role="alert">{adjErr}</div>}
       <div className="action-row">
        <Btn
         className="primary"
         disabled={c.busy||!validNum||overAvail||positiveCount||!adjDay||!adjReason.trim()||(adjKind==='transfer'&&!adjDestRow)}
         onClick={()=>{
          setAdjErr('');
          try{
           const amt=adjKind==='count'&&/^0(?:\.0{1,6})?$/.test(adjQty.trim())?0:quantity(adjQty.trim());
           const cmd={
            sourceId:uid(),
            requestId:uid(),
            approvalId:uid(),
            kind:adjKind,
            key:key(adjSourceRow),
            expectedVersion:version(adjSourceRow.version),
            quantity:amt,
            destinationLocationId:adjKind==='transfer'?id(adjDestRow?.locationId):null,
            expectedDestinationVersion:adjKind==='transfer'?version(adjDestRow?.version):null,
            receiptId:null,
            businessDate:businessDate(adjDay),
            reason:bounded(adjReason,160),
           };
           void c.run(()=>erp('request-stock-operation',{command:cmd}),{
            title:`${adjKind==='count'?'Physical count':adjKind==='transfer'?'Stock transfer':'Waste'} requested — ${str(adjSourceRow.itemName)}`,
            onSuccess:()=>{setAdjQty('');setAdjReason('');setDrawer('');},
           });
          }catch(e){setAdjErr(e instanceof Error?e.message:reason(e));}
         }}
        >
         Submit adjustment request
        </Btn>
        <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
       </div>
       <p className="muted" style={{margin:0,fontSize:'12.5px'}}>After submitting, a manager approves the request in <a href={adjKind==='count'?'#/erp/counts':'#/erp/adjustments'}>{adjKind==='count'?'Physical counts':'Waste, transfers & returns'}</a>, then it posts to inventory &amp; accounting.</p>
      </div>
     );
    })()}
   </Dialog>

   <Dialog open={drawer==='direct-receive'} onClose={()=>setDrawer('')} title="Restock active ingredient" subtitle="Direct stock receipt (separate from supplier bill settlement)" variant="drawer-right">
    <div className="form-stack">
     {!accountingReady&&(
      <div className="notice" role="alert">
       <strong>Accounting setup incomplete</strong>
       <span>Initialize bookkeeping and open the current month in <a href="#/setup">Guided Setup</a> before recording stock receipts.</span>
      </div>
     )}
     <Pick label="Active stock balance" rows={stocks} field="selection" display={r=>str(r.itemName)+' · '+str(r.locationName)+' · '+stockAmount(r.available,baseUnit(items.data,r.itemId))+' avail'} value={stockId} set={setStockId}/>
     <Input label="Business date" type="date" value={day} set={setDay}/>
     <Input label={`Quantity (${unitText(baseUnit(items.data,stockRow?.itemId))})`} value={stockQty} set={setStockQty} inputMode="decimal"/>
     <Input label="Total cost (PHP)" value={cost} set={setCost} inputMode="decimal"/>
     <Btn
      disabled={c.busy||!accountingReady||!stockRow||!stockQty.trim()||!cost.trim()||!c.grant('erp','execute')}
      onClick={()=>{
       const row=selectedStock(),qtyNum=quantity(stockQty.trim()),costCent=cents(cost.trim());
       const iName=str(row.itemName),lName=str(row.locationName),uName=unitText(baseUnit(items.data,row.itemId));
       const prior=typeof row.onHand==='number'?row.onHand:0;
       void op('receive',()=>({key:key(row),quantity:qtyNum,costCentavos:costCent,expectedVersion:version(row.version),businessDate:date()}),{
        title:`Stock received — ${iName}`,
        critical:true,
        summary:(_res,replayed)=>({
         title:`Stock received successfully — ${iName}`,
         message:replayed?`This stock receipt for ${iName} was already confirmed earlier.`:`Added ${qtyNum} ${uName} (${money(costCent)}) at ${lName}.`,
         details:[
          {label:'Ingredient',value:iName},
          {label:'Location',value:lName},
          {label:'Quantity received',value:`${qtyNum} ${uName}`},
          {label:'Updated on hand',value:`${prior+qtyNum} ${uName}`},
         ],
        }),
        onSuccess:()=>{setStockQty('');setCost('');setDrawer('');},
       });
      }}
     >
      {c.submitting?'Receiving stock…':'Confirm stock receipt'}
     </Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='party'} onClose={()=>setDrawer('')} title={party?'Edit supplier / customer':'Add supplier / customer'} variant="drawer-right">
    <div className="form-stack">
     <Input label="Name" value={name} set={setName}/>
     <div className="action-row">
      <CheckCard compact label="Supplier" checked={supplier} onChange={setSupplier}/>
      <CheckCard compact label="Customer" checked={customer} onChange={setCustomer}/>
      <CheckCard compact label="Active" checked={active} onChange={setActive}/>
     </div>
     <Btn disabled={c.busy||!name.trim()||!c.grant('erp','party_write')} onClick={()=>void op('party',()=>({partyId:party||uid(),name:name.trim(),supplier,customer,active,expected:party?partyPrior:null}),{title:`Saved party — ${name.trim()}`,onSuccess:()=>setDrawer('')})}>Save party</Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='pr'} onClose={()=>setDrawer('')} title="1. Create purchase request" variant="drawer-right">
    <div className="form-stack">
     <Pick label="Active supplier" rows={partyRows.filter(r=>r.supplier===true&&r.active===true)} field="partyId" display={r=>str(r.name)} value={vendor} set={setVendor}/>
     <Pick label="Active stock item & location" rows={stocks} field="selection" display={r=>str(r.itemName)+' · '+str(r.locationName)+' · '+unitText(baseUnit(items.data,r.itemId))} value={purchaseStockId} set={v=>{setPurchaseStockId(v);setRequestQty('');setRequestUnit('');setRequestBudget('');}}/>
     <Input label="Quantity requested" value={requestQty} set={setRequestQty} inputMode="decimal"/>
     <UnitSelect label="Entered unit" base={baseUnit(items.data,purchaseStock?.itemId)} value={requestUnit} set={setRequestUnit} disabled={c.busy}/>
     <Input label="Approved budget ceiling (PHP)" value={requestBudget} set={setRequestBudget} inputMode="decimal"/>
     <Btn disabled={c.busy||!purchaseStock||!partyRows.some(r=>r.partyId===vendor&&r.active===true&&r.supplier===true)||!requestQty.trim()||!requestBudget.trim()||!c.grant('erp','purchase_request')} onClick={()=>void op('purchase-request',()=>({requestId:uid(),supplierId:id(vendor),key:key(purchaseStock!),...enteredQuantity(requestQty,requestUnit,baseUnit(items.data,purchaseStock?.itemId)),approvedCeilingCentavos:cents(requestBudget)}),{onSuccess:()=>setDrawer('')})}>Create purchase request</Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='po-approve'} onClose={()=>setDrawer('')} title="2. Approve request & issue PO" variant="drawer-right">
    <div className="form-stack">
     <Pick label="Purchase request" rows={openPrs} field="requestId" display={r=>str(r.state)+' · '+stockAmount(r.quantity,baseUnit(items.data,r.itemId))+' · '+money(r.ceilingCentavos)+' · '+purchaseIdentity(r)} value={req} set={v=>{setReq(v);setOrderTotal('');}}/>
     {pr&&<p className="muted">Requested: {purchaseIdentity(pr)} · {stockAmount(pr.quantity,baseUnit(items.data,pr.itemId))} · ceiling {money(pr.ceilingCentavos)} · {humanStatus(pr.state)}</p>}
     {pr&&pr.state==='requested'&&pr.requestedBy===c.actor&&<p className="field-error" role="alert">Dual control: a different manager must approve your own purchase request.</p>}
     {pr&&pr.state==='requested'&&c.grant('erp','approve_purchase')&&<Btn disabled={c.busy||pr.requestedBy===c.actor} onClick={()=>void op('approve-purchase',()=>({requestId:id(pr.requestId),expectedVersion:version(pr.version)}),{critical:true})}>Approve request</Btn>}
     {pr&&pr.state==='approved'&&c.grant('erp','purchase_order')&&<>
      <Input label="Agreed order total (PHP)" value={orderTotal} set={setOrderTotal} inputMode="decimal"/>
      <Btn disabled={c.busy||!orderTotal.trim()} onClick={()=>void op('purchase-order',()=>({orderId:uid(),requestId:id(pr.requestId),expectedRequestVersion:version(pr.version),agreedTotalCentavos:cents(orderTotal)}),{critical:true,onSuccess:()=>setDrawer('')})}>Issue purchase order</Btn>
     </>}
    </div>
   </Dialog>

   <Dialog open={drawer==='po-receive'} onClose={()=>setDrawer('')} title="3. Receive against purchase order" variant="drawer-right">
    <div className="form-stack">
     <Pick label="Purchase order" rows={openPos} field="orderId" display={r=>stockAmount(r.receivedQuantity,baseUnit(items.data,r.itemId))+' / '+stockAmount(r.orderedQuantity,baseUnit(items.data,r.itemId))+' received · '+money(r.totalCentavos)+' · '+purchaseIdentity(r)} value={po} set={v=>{setPo(v);setReceiveQty('');}}/>
     {order&&<p className="muted">{purchaseIdentity(order)}. Ordered {stockAmount(order.orderedQuantity,baseUnit(items.data,order.itemId))} · received {stockAmount(order.receivedQuantity,baseUnit(items.data,order.itemId))}</p>}
     <Input label="Receiving quantity" value={receiveQty} set={setReceiveQty} inputMode="decimal"/>
     <CheckCard compact label="Record actual delivery quantity and cost" checked={actualReceipt} onChange={v=>{setActualReceipt(v);setReceiveUnit('');setActualReceiptCost('');}}/>
     {actualReceipt?<><p className="muted">Enter quantity in {unitText(orderUnit)} and the documented total delivery cost. The server applies current receiving tolerances. An excess requiring independent approval must be reviewed by a manager; this form cannot grant that approval.</p><Input label="Actual delivery cost (PHP)" value={actualReceiptCost} set={setActualReceiptCost} inputMode="decimal"/></>:<UnitSelect label="Receiving unit" base={orderUnit} value={receiveUnit} set={setReceiveUnit} disabled={c.busy}/>}
     <Input label="Receiving date" type="date" value={receiveDay} set={setReceiveDay}/>
     {receiptUnconfirmed&&<p role="status">No new delivery is confirmed in this form. Close this drawer to review request status before trying again. Recheck a pending request using its original identity; your inputs are preserved.</p>}
     <p className="muted" style={{margin:0,fontSize:'12.5px'}}>Clicking <strong>Confirm PO receipt</strong> opens a final confirmation dialog — click <strong>Record delivery</strong> to post stock.</p>
     {(!pos.current||!stock.current||pos.error||stock.error)&&<p role="status">Refresh purchase orders and stock balances before receiving.</p>}
     {actualReceipt&&!orderUnit&&<p role="status">Load the ingredient's base unit before recording actual delivery quantities.</p>}
     <Btn disabled={c.busy||!pos.current||!stock.current||!!pos.error||!!stock.error||!order||!orderStock||!receiveQty.trim()||!receiveDay||(actualReceipt&&(!orderUnit||!actualReceiptCost.trim()))||typeof order.receivedQuantity!=='number'||typeof order.orderedQuantity!=='number'||order.receivedQuantity>=order.orderedQuantity||!c.grant('erp','purchase_receive')} onClick={()=>void op(actualReceipt?'receive-order-variance':'receiving-report',()=>({receiptId:uid(),orderId:id(order?.orderId),...(actualReceipt?{actualQuantity:quantity(receiveQty),actualCostCentavos:cents(actualReceiptCost),varianceApprovalId:null}:enteredQuantity(receiveQty,receiveUnit,orderUnit)),expectedOrderVersion:version(order?.version),expectedStockVersion:version(orderStock?.version),businessDate:businessDate(receiveDay)}),{title:actualReceipt?'Receive documented delivery':'Receive purchase order delivery',critical:true,confirmTitle:'Record this purchase order delivery?',confirmBody:actualReceipt?`${receiveQty} ${unitText(orderUnit)} · ${actualReceiptCost} PHP. Posts received stock and accounting at the documented cost; the server checks tolerance and current versions.`:`Receive ${receiveQty} ${unitText(orderUnit)} against the selected purchase order. The server determines the receipt cost.`,confirmLabel:'Record delivery',onSuccess:()=>{setActualReceiptCost('');setReceiptUnconfirmed(false);setDrawer('');}}).then(result=>{if(!result)setReceiptUnconfirmed(true);})}>Confirm PO receipt</Btn>
    </div>
   </Dialog>

   <InvoiceMatch c={c} open={matchOpen} onClose={()=>setMatchOpen(false)} receipts={unmatchedRrs} orders={pos.data??[]} parties={partyRows} current={rrs.current&&pos.current&&!rrs.error&&!pos.error}/>
   <Dialog open={drawer==='invoice'} onClose={()=>setDrawer('')} title="4. Match supplier invoice" variant="drawer-right">
    <div className="form-stack">
     {invoices.more&&<p className="muted" role="status">Showing unmatched receipts against the first {invoices.data?.length??0} loaded supplier invoices. Load more supplier invoices on the Orders screen if an older matched receipt still appears.</p>}
     <Pick label="Receiving report" rows={unmatchedRrs} field="receiptId" display={r=>stockAmount(r.quantity,baseUnit(items.data,pos.data?.find(o=>o.orderId===r.orderId)?.itemId))+' · '+money(r.costCentavos)+' · '+receiptIdentity(r)} value={rr} set={v=>{setRr(v);setReference('');setInvoiceAmount('');}}/>
     {receipt&&<p className="muted">Receipt value: {money(receipt.costCentavos)} · received {str(receipt.businessDate)}.</p>}
     <Input label="Supplier invoice reference" value={reference} set={setReference}/>
     <Input label="Invoice amount (PHP)" value={invoiceAmount} set={setInvoiceAmount} inputMode="decimal"/>
     <Input label="Invoice date" type="date" value={invoiceDay} set={setInvoiceDay}/>
     <Btn disabled={c.busy||!receipt||!reference.trim()||!invoiceAmount.trim()||!invoiceDay||!c.grant('erp','ap_invoice')} onClick={()=>void op('match-invoice',()=>({invoiceId:uid(),receiptId:id(receipt?.receiptId),supplierId:id(receipt?.supplierId),supplierReference:reference.trim(),amountCentavos:cents(invoiceAmount),businessDate:businessDate(invoiceDay)}),{critical:true,onSuccess:()=>setDrawer('')})}>Match supplier invoice</Btn>
    </div>
   </Dialog>

   <Dialog open={drawer==='settle'} onClose={()=>setDrawer('')} title="Record supplier settlement" variant="drawer-right">
    <div className="form-stack">
     <Pick label="Open payable bill" rows={(docs.data??[]).filter(r=>r.kind==='AP'&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0)} field="documentId" display={r=>str(r.kind)+' · '+money(r.outstandingCentavos)+' · '+supplierLabel(r.partyId)+' · '+str(r.businessDate)} value={doc} set={v=>{setDoc(v);setSettlementAmount('');setSettlementDay('');}}/>
     {document&&document.kind==='AP'&&<p className="muted">Supplier: {supplierLabel(document.partyId)} · Outstanding: {money(document.outstandingCentavos)}.</p>}
     <Input label="Settlement amount (PHP)" value={settlementAmount} set={setSettlementAmount} inputMode="decimal"/>
     <Input label="Actual paid date" type="date" value={settlementDay} set={setSettlementDay}/>
     <Btn disabled={c.busy||!document||document.kind!=='AP'||typeof document.outstandingCentavos!=='number'||document.outstandingCentavos<=0||!settlementAmount.trim()||!settlementDay||!c.grant('erp','settle_document')} onClick={()=>void op('allocate',()=>({allocationId:uid(),documentId:id(document?.documentId),partyId:id(document?.partyId),kind:1,amountCentavos:cents(settlementAmount),expectedVersion:version(document?.version),actualPaidDate:businessDate(settlementDay)}),{critical:true,onSuccess:()=>setDrawer('')})}>Record supplier settlement</Btn>
    </div>
   </Dialog>
  </div>
 );
}
