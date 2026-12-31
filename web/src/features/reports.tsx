import {businessEnabled as qualification} from '../qualification-mode';
import {useState} from 'react';
import {erp,uid,id,money,type Row} from '../qualification-api';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {ExportBar} from '../ui/ExportBar';
import {CurrencyBarChart,CompositionChart,TrendBarChart} from '../ui/Charts';
import {humanPosting,humanStatus,shortCode,splitRecordDetails} from '../ui/Humanize';
import { useRead, Panel, Input, businessDate, Freshness, Table, Loading, EmptyState, StatStrip, str, Btn, useErpPages, rowId, MoreRecords, Pick, stockCells, projectionLabel, manilaDate } from '../qualification-shared';
import type { Context } from '../qualification-shared';


const purchaseProgress=(r:Row)=>typeof r.orderedQuantity!=='number'||!Number.isFinite(r.orderedQuantity)||typeof r.receivedQuantity!=='number'||!Number.isFinite(r.receivedQuantity)||r.orderedQuantity<=0||r.receivedQuantity<0||r.receivedQuantity>r.orderedQuantity?'Unknown':r.receivedQuantity===r.orderedQuantity?'Fully received':r.receivedQuantity===0?'Awaiting delivery':'Partially received';

const unreceivedValue=(r:Row)=>typeof r.totalCentavos==='number'&&Number.isSafeInteger(r.totalCentavos)&&typeof r.receivedCentavos==='number'&&Number.isSafeInteger(r.receivedCentavos)&&r.totalCentavos>=r.receivedCentavos&&r.receivedCentavos>=0?r.totalCentavos-r.receivedCentavos:null;

const reportTypes=[
 {id:'stock',label:'Inventory balances',grant:'stock_read',cols:[['itemName','Item'],['locationName','Location'],['onHand','Physical on hand'],['reserved','Reserved'],['allocated','Allocated'],['available','Available stock'],['valueCentavos','Carrying value',true],['version','Version']]},
 {id:'movements',label:'Inventory movement history',grant:'stock_read',cols:[['itemName','Item'],['locationName','Location'],['effectKind','Effect'],['quantityDelta','Quantity change'],['reservedDelta','Reserved change'],['valueDeltaCentavos','Value change',true],['reason','Reason'],['version','Version']]},
 {id:'purchase-requests',label:'Purchase requests',grant:'procurement_read',cols:[['reference','Request'],['partyName','Supplier'],['itemName','Item'],['quantity','Requested'],['ceilingCentavos','Budget ceiling',true],['state','State'],['version','Version']]},
 {id:'purchase-orders',label:'Purchase orders',grant:'procurement_read',cols:[['reference','Order'],['partyName','Supplier'],['itemName','Item'],['orderedQuantity','Ordered'],['receivedQuantity','Received'],['remainingQuantity','Remaining'],['totalCentavos','Agreed total',true],['receivedCentavos','Received value',true],['unreceivedCentavos','Unreceived order value',true],['purchaseProgress','Receiving progress'],['version','Version']]},
 {id:'receiving-reports',label:'Receiving reports',grant:'procurement_read',cols:[['reference','Receipt'],['partyName','Supplier'],['quantity','Received'],['costCentavos','Cost',true],['businessDate','Business date']]},
 {id:'supplier-returns',label:'Original supplier returns',grant:'procurement_read',cols:[['reference','Return'],['partyName','Supplier'],['receiptId','Original receipt'],['quantity','Returned'],['costCentavos','Historical value',true],['businessDate','Business date'],['movementId','Movement']]},
 {id:'supplier-invoices',label:'Supplier invoices',grant:'finance_read',cols:[['reference','Invoice reference'],['partyName','Supplier'],['principalCentavos','Principal',true],['outstandingCentavos','Outstanding',true],['businessDate','Business date']]},
 {id:'documents',label:'AP and AR balances',grant:'finance_read',cols:[['reference','Document'],['partyName','Party'],['kind','Kind'],['principalCentavos','Principal',true],['outstandingCentavos','Outstanding',true],['businessDate','Business date']]},
 {id:'allocations',label:'Settlement allocations',grant:'finance_read',cols:[['reference','Allocation'],['partyName','Party'],['kind','Kind'],['amountCentavos','Amount',true],['actualPaidDate','Paid date'],['recordedAt','Recorded at'],['actorId','Actor']]},
 {id:'accounts',label:'Chart of accounts',grant:'journal_read',cols:[['code','Account code'],['classification','Classification'],['controlMapping','Control mapping'],['active','Active']]},
 {id:'journals',label:'Journal register',grant:'journal_read',cols:[['reference','Journal'],['postingType','Posting'],['businessDate','Business date'],['sourceId','Source'],['subjectId','Subject'],['reversalOf','Reversal of']]}
] as {id:string;label:string;grant:string;cols:[string,string,boolean?][]}[];

const manilaRange=()=>{const today=new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date());return{from:today.slice(0,8)+'01',today};};

function HistoricalSaleCosts(c:Context){
 const range=manilaRange();
 const [from,setFrom]=useState(range.from),[through,setThrough]=useState(range.today),[query,setQuery]=useState(()=>`from=${range.from}&through=${range.today}`),[selected,setSelected]=useState(''),[offset,setOffset]=useState(0);
 const rows=useRead<Row[]>(c,'erp',query?'historical-sale-costs?'+query+'&limit=50&offset='+offset:'','stock_read');
 const current=rows.current&&rows.data?rows.data:undefined;
 const detail=current?.find(r=>r.saleId===selected);
 return <Panel title="Historical sale consumption costs"><p>Immutable stock-consumption values and original linked returns, selected by the sale shift's inclusive business dates. Original bills are not net revenue; this is not current recipe cost or a complete profitability statement.</p><div className="form-stack"><Input label="Historical costs from" type="date" value={from} set={setFrom}/><Input label="Historical costs through" type="date" value={through} set={setThrough}/><button type="button" className="secondary" disabled={!from||!through||from>through} onClick={()=>{setSelected('');setOffset(0);setQuery('from='+businessDate(from)+'&through='+businessDate(through));}}>Read historical consumption costs</button></div><Freshness q={rows}/>
 {current?<><Table rows={current.map(r=>({...r,saleCode:shortCode(r.saleId),stateLabel:humanStatus(r.state),coverageLabel:projectionLabel(r.costCoverageStatus)}))} cols={[["saleCode","Order"],["stateLabel","Order state"],["saleBusinessDate","Sale date"],["originalBillCentavos","Original bill",true],["coverageLabel","Evidence"],["consumedCostCentavos","Historical consumption",true],["returnedCostCentavos","Linked return cost",true],["netInventoryCostCentavos","Net inventory cost",true]]} action={r=><button type="button" className="secondary compact-btn" onClick={()=>setSelected(id(r.saleId))}>Inspect cost lineage</button>}/><div className="action-row" style={{marginTop:'10px'}}><button type="button" className="secondary compact-btn" disabled={offset===0} onClick={()=>{setSelected('');setOffset(x=>Math.max(0,x-50));}}>Earlier page</button><button type="button" className="secondary compact-btn" disabled={current.length<50} onClick={()=>{setSelected('');setOffset(x=>x+50);}}>Next cost page</button></div></>:<Loading q={rows}/>}
 {detail&&<><p className="muted">{str(detail.limitation)}</p><Table rows={(Array.isArray(detail.components)?detail.components as Row[]:[]).map(x=>({...x,moveRef:shortCode(x.movementId),itemRef:shortCode(x.itemId,'Item '),locRef:shortCode(x.locationId,'Loc '),journalRef:shortCode(x.journalId)}))} cols={[["moveRef","Movement"],["itemRef","Ingredient"],["locRef","Location"],["consumedQuantity","Consumed"],["costCentavos","Recorded cost",true],["returnedCostCentavos","Returned cost",true],["journalRef","Journal"],["journalBusinessDate","Posting date"],["journalEvidenceValid","Journal linkage"]]}/></>}</Panel>;
}


function AgingReport(c:Context){
 const [kind,setKind]=useState('AP'),[asOf,setAsOf]=useState(()=>manilaRange().today),[docId,setDocId]=useState(''),[due,setDue]=useState(''),[why,setWhy]=useState('');
 const report=useRead<Row>(c,'erp',asOf?'aging?kind='+kind+'&asOf='+asOf+'&limit=50&offset=0':'','finance_read');
 const rows=Array.isArray(report.data?.rows)?report.data.rows as Row[]:[];
 const selected=rows.find(r=>r.documentId===docId);
 if(!c.grant('erp','finance_read'))return null;
 return <Panel title="AP / AR aging (explicit due dates)"><p>Open document aging computed strictly from persisted explicit due dates. Documents without a due date remain in No due date and are never inferred.</p><div className="form-stack form-grid-2"><label>Ledger<select aria-label="Aging ledger" value={kind} onChange={e=>{setKind(e.target.value);setDocId('');}}><option value="AP">AP — supplier payables</option><option value="AR">AR — customer receivables</option></select></label><Input label="Aging as of" type="date" value={asOf} set={setAsOf}/></div><Freshness q={report}/>{report.current&&report.data&&<>
  <ExportBar branch={c.branch} reportBase="aging" query={'kind='+encodeURIComponent(kind)+'&asOf='+encodeURIComponent(asOf)} hasCsv={false} allowPrint/>
  <CurrencyBarChart
   title={`${kind==='AP'?'Supplier payables (AP)':'Customer receivables (AR)'} aging breakdown`}
   subtitle={`Open balances as of ${asOf}`}
   items={[
    {label:'No due date',value:typeof report.data.noDueDateCentavos==='number'?report.data.noDueDateCentavos:0,tone:'neutral'},
    {label:'Current',value:typeof report.data.currentCentavos==='number'?report.data.currentCentavos:0,tone:'accent'},
    {label:'1–30 days',value:typeof report.data.days1To30Centavos==='number'?report.data.days1To30Centavos:0,tone:'primary'},
    {label:'31–60 days',value:typeof report.data.days31To60Centavos==='number'?report.data.days31To60Centavos:0,tone:'warn'},
    {label:'61–90 days',value:typeof report.data.days61To90Centavos==='number'?report.data.days61To90Centavos:0,tone:'warn'},
    {label:'Over 90 days',value:typeof report.data.daysOver90Centavos==='number'?report.data.daysOver90Centavos:0,tone:'danger'},
   ]}
   reconciliationNote={`Total open outstanding: ${money(report.data.totalOutstandingCentavos)} (matches aging table sum).`}
   emptyMessage={`No open ${kind} balances as of ${asOf}.`}
  />
  <Table rows={[{bucket:'No explicit due date',amount:report.data.noDueDateCentavos},{bucket:'Current (not past due)',amount:report.data.currentCentavos},{bucket:'1–30 days past due',amount:report.data.days1To30Centavos},{bucket:'31–60 days past due',amount:report.data.days31To60Centavos},{bucket:'61–90 days past due',amount:report.data.days61To90Centavos},{bucket:'Over 90 days past due',amount:report.data.daysOver90Centavos},{bucket:'Total open outstanding',amount:report.data.totalOutstandingCentavos}]} cols={[['bucket','Aging bucket'],['amount','PHP',true]]}/><Table rows={rows.map(r=>({...r,bucketLabel:humanStatus(r.bucket)}))} cols={[['partyName','Party'],['businessDate','Doc date'],['dueDate','Due date'],['daysOverdue','Days past due'],['bucketLabel','Bucket'],['outstandingCentavos','Outstanding',true]]} action={c.grant('erp','settle_document')?r=><button type="button" className="secondary" onClick={()=>{setDocId(id(r.documentId));setDue(typeof r.dueDate==='string'?r.dueDate:'');setWhy('');}}>Set due date</button>:undefined}/><p>{str(report.data.limitation)}</p></>}
 {selected&&c.grant('erp','settle_document')&&<div className="form-stack"><h3>Set explicit due date · {str(selected.partyName)}</h3><Input label="Explicit due date" type="date" value={due} set={setDue}/><Input label="Terms / reason" value={why} set={setWhy}/><Btn disabled={c.busy||!due||!why.trim()} onClick={()=>c.run(()=>erp('document-due-date',{revisionId:uid(),documentId:id(selected.documentId),expectedRevisionId:typeof selected.dueDateRevisionId==='string'?id(selected.dueDateRevisionId):null,dueDate:due,reason:why.trim()}))}>Save due date revision</Btn></div>}</Panel>;
}


const statementSectionLabel=(v:unknown)=>v==='cost_of_goods'?'Cost of goods':v==='operating_expense'?'Operating expense':v==='income'?'Income':v==='unclassified'?'Unclassified':v==='asset'?'Asset':v==='liability'?'Liability':v==='equity'?'Equity':v==='expense'?'Expense':str(v);

const reportStatusLabel=(v:unknown)=>v==='no_posted_movements'?'No posted activity in this period':v==='no_posted_balances'?'No posted balances as of this date':v==='no_orders_in_period'?'No orders in this period':v==='complete_period_evidence'?'Complete period evidence':v==='classification_incomplete'?'Classification incomplete':v==='classified_posted_movements'?'Classified posted movements':v==='classified_posted_balances'?'Classified posted balances':str(v);

function HistoricalProfitability(c:Context){
 const range=manilaRange();
 const [from,setFrom]=useState(range.from),[through,setThrough]=useState(range.today);
 const summary=useRead<Row>(c,'erp',from&&through&&from<=through?'historical-profitability?from='+from+'&through='+through:'','stock_read');
 if(!c.grant('erp','stock_read')||!c.grant('sales','report.read'))return null;
 return <Panel title="Historical order margin summary"><p className="muted">Summary of original bills versus stock consumption and linked return costs across the selected date range.</p><div className="form-stack form-grid-2"><Input label="Profitability from" type="date" value={from} set={setFrom}/><Input label="Profitability through" type="date" value={through} set={setThrough}/></div>{from&&through&&from>through&&<p role="alert">Start date is after end date.</p>}<Freshness q={summary}/>{summary.current&&summary.data&&<>
  <p role={summary.data.coverageStatus==='complete_period_evidence'?'status':'alert'}>{reportStatusLabel(summary.data.coverageStatus)} · {str(summary.data.completeOrderCount)} complete of {str(summary.data.totalOrderCount)} orders ({str(summary.data.incompleteOrderCount)} incomplete).</p>
  <ExportBar branch={c.branch} reportBase="historical-profitability" query={'from='+encodeURIComponent(from)+'&through='+encodeURIComponent(through)} hasCsv={false} allowPrint/>
  {summary.data.coverageStatus==='complete_period_evidence'?(
   <CurrencyBarChart
    title="Order billing vs inventory cost"
    subtitle={`${from} through ${through} · Complete cost evidence`}
    items={[
     {label:'Original bills',value:typeof summary.data.completeOriginalBillCentavos==='number'?summary.data.completeOriginalBillCentavos:0,tone:'primary'},
     {label:'Consumed cost',value:typeof summary.data.completeConsumedCostCentavos==='number'?summary.data.completeConsumedCostCentavos:0,tone:'warn'},
     {label:'Net inventory cost',value:typeof summary.data.completeNetInventoryCostCentavos==='number'?summary.data.completeNetInventoryCostCentavos:0,tone:'neutral'},
     {label:'Bill minus cost',value:typeof summary.data.completeBillMinusInventoryCostCentavos==='number'?summary.data.completeBillMinusInventoryCostCentavos:0,tone:'accent'},
    ]}
    reconciliationNote="All values match the complete-evidence margin table below."
   />
  ):(
   <div className="notice compact-notice" role="status" style={{marginBottom:'12px'}}>
    <strong>Chart withheld — incomplete historical cost evidence</strong>
    <span>{str(summary.data.incompleteOrderCount)} orders are missing complete stock cost linkage, so margin charting is suppressed to prevent misleading totals.</span>
   </div>
  )}
  <Table rows={[{measure:'Complete-evidence original bills',amount:summary.data.completeOriginalBillCentavos},{measure:'Complete-evidence consumed cost',amount:summary.data.completeConsumedCostCentavos},{measure:'Complete-evidence returned cost',amount:summary.data.completeReturnedCostCentavos},{measure:'Complete-evidence net inventory cost',amount:summary.data.completeNetInventoryCostCentavos},{measure:'Complete-evidence bill minus inventory cost',amount:summary.data.completeBillMinusInventoryCostCentavos},{measure:'Full-period bill minus inventory cost (unknown if incomplete)',amount:summary.data.fullPeriodBillMinusInventoryCostCentavos}]} cols={[["measure","Historical measure"],["amount","PHP",true]]}/><p className="muted">{str(summary.data.limitation)}</p></>}</Panel>;
}


function IncomeStatement(c:Context){
 const range=manilaRange();
 const [from,setFrom]=useState(range.from),[through,setThrough]=useState(range.today);
 const valid=!!from&&!!through&&from<=through;
 const report=useRead<Row>(c,'erp',valid?'income-statement?from='+from+'&through='+through:'','journal_read');
 const rows=Array.isArray(report.data?.accounts)?report.data.accounts as Row[]:[];
 if(!report.allowed&&!c.grant('erp','journal_read'))return null;
 return <Panel title="Posted income statement"><div className="form-stack form-grid-2"><Input label="Income statement from" type="date" value={from} set={setFrom}/><Input label="Income statement through" type="date" value={through} set={setThrough}/></div>{from&&through&&from>through&&<p role="alert">Start date is after end date.</p>}<Freshness q={report}/>{report.current&&report.data&&<>
  <p role={report.data.status==='classification_incomplete'?'alert':'status'}>{reportStatusLabel(report.data.status)} · unclassified movement accounts: {str(report.data.unclassifiedMovementAccountCount)}.</p>
  <ExportBar branch={c.branch} reportBase="income-statement" query={'from='+encodeURIComponent(from)+'&through='+encodeURIComponent(through)} allowPrint/>
  {report.data.status!=='classification_incomplete'?(
   <CurrencyBarChart
    title="Income vs cost & operating expense"
    subtitle={`${from} through ${through}`}
    items={[
     {label:'Classified income',value:typeof report.data.totalIncomeCentavos==='number'?report.data.totalIncomeCentavos:0,tone:'primary'},
     {label:'Cost of goods',value:typeof report.data.totalCostOfGoodsCentavos==='number'?report.data.totalCostOfGoodsCentavos:0,tone:'warn'},
     {label:'Operating expenses',value:typeof report.data.totalOperatingExpenseCentavos==='number'?report.data.totalOperatingExpenseCentavos:0,tone:'neutral'},
     {label:'Net operating result',value:typeof report.data.netOperatingResultCentavos==='number'?report.data.netOperatingResultCentavos:0,tone:(typeof report.data.netOperatingResultCentavos==='number'&&report.data.netOperatingResultCentavos<0)?'danger':'accent'},
    ]}
    reconciliationNote="Derived directly from posted income statement totals below."
   />
  ):(
   <div className="notice compact-notice" role="status" style={{marginBottom:'12px'}}>
    <strong>Chart withheld — unclassified accounts present</strong>
    <span>Assign statement classifications to all active movement accounts before charting operating margin.</span>
   </div>
  )}
  <Table rows={[{measure:'Classified income',amount:report.data.totalIncomeCentavos},{measure:'Classified cost of goods',amount:report.data.totalCostOfGoodsCentavos},{measure:'Classified gross margin (unknown when incomplete)',amount:report.data.grossMarginCentavos},{measure:'Classified operating expenses',amount:report.data.totalOperatingExpenseCentavos},{measure:'Classified net operating result (unknown when incomplete)',amount:report.data.netOperatingResultCentavos}]} cols={[["measure","Posted period measure"],["amount","PHP",true]]}/><Table rows={rows.map(r=>({...r,classificationLabel:statementSectionLabel(r.classification),sectionLabel:statementSectionLabel(r.section)}))} cols={[["code","Account"],["classificationLabel","Current class"],["sectionLabel","Statement section"],["active","Active"],["movementDebitCentavos","Debit",true],["movementCreditCentavos","Credit",true],["sectionAmountCentavos","Section amount",true]]}/><p className="muted">{str(report.data.limitation).replace(/\bcost_of_goods\b/g,'Cost of Goods')}</p></>}</Panel>;
}


function FinancialPosition(c:Context){
 const [asOf,setAsOf]=useState(()=>manilaRange().today);const report=useRead<Row>(c,'erp',asOf?'financial-position?asOf='+asOf:'','journal_read');
 const rows=Array.isArray(report.data?.accounts)?report.data.accounts as Row[]:[];
 if(!report.allowed&&!c.grant('erp','journal_read'))return null;
 return <Panel title="Posted financial position"><div className="form-stack"><Input label="Financial position as of" type="date" value={asOf} set={setAsOf}/></div><Freshness q={report}/><p className="muted">Complete posted branch chart through the selected business date. Accumulated posted income/expenses remain separate from posted equity.</p>{report.current&&report.data&&<>
  <p role={report.data.status==='classification_incomplete'?'alert':'status'}>{reportStatusLabel(report.data.status)} · unclassified accounts with balances: {str(report.data.unclassifiedBalanceAccountCount)}.</p>
  <ExportBar branch={c.branch} reportBase="financial-position" query={'asOf='+encodeURIComponent(asOf)} allowPrint/>
  {report.data.status!=='classification_incomplete'?(
   <CompositionChart
    title="Assets, liabilities & equity composition"
    subtitle={`As of ${asOf}`}
    segments={[
     {label:'Classified assets',value:typeof report.data.classifiedAssetCentavos==='number'?Math.max(0,report.data.classifiedAssetCentavos):0,color:'#1a4332'},
     {label:'Classified liabilities',value:typeof report.data.classifiedLiabilityCentavos==='number'?Math.max(0,report.data.classifiedLiabilityCentavos):0,color:'#b45309'},
     {label:'Posted equity',value:typeof report.data.classifiedEquityCentavos==='number'?Math.max(0,report.data.classifiedEquityCentavos):0,color:'#4b5563'},
     {label:'Accumulated result',value:typeof report.data.classifiedAccumulatedResultCentavos==='number'?Math.max(0,report.data.classifiedAccumulatedResultCentavos):0,color:'#15803d'},
    ]}
    totalLabel="Total classified balance sheet bases"
    reconciliationNote="Positive classified totals shown; review exact signed figures in table below."
   />
  ):(
   <div className="notice compact-notice" role="status" style={{marginBottom:'12px'}}>
    <strong>Chart withheld — unclassified balance accounts</strong>
    <span>Classify all balance-carrying accounts to visualize asset/liability/equity composition.</span>
   </div>
  )}
  <Table rows={[{measure:'Classified assets',amount:report.data.classifiedAssetCentavos},{measure:'Classified liabilities',amount:report.data.classifiedLiabilityCentavos},{measure:'Classified posted equity',amount:report.data.classifiedEquityCentavos},{measure:'Classified accumulated posted result',amount:report.data.classifiedAccumulatedResultCentavos},{measure:'Accounting equation difference (unknown when incomplete)',amount:report.data.accountingEquationDifferenceCentavos}]} cols={[["measure","Complete posted measure"],["amount","PHP",true]]}/><Table rows={rows.map(r=>({...r,classificationLabel:statementSectionLabel(r.classification),groupLabel:statementSectionLabel(r.group)}))} cols={[["code","Account"],["classificationLabel","Current class"],["groupLabel","Statement group"],["active","Active"],["signedDebitBalanceCentavos","Signed debit balance",true]]}/><p className="muted">{str(report.data.limitation)}</p></>}</Panel>;
}


function GeneralLedger(c:Context&{openJournal:(journal:string)=>void}){
 const accounts=useErpPages(c,'accounts','journal_read',rowId('accountId'));
 const range=manilaRange();
 const [account,setAccount]=useState(''),[from,setFrom]=useState(range.from),[through,setThrough]=useState(range.today),[offset,setOffset]=useState(0);
 const report=useRead<Row>(c,'erp',account&&from&&through&&from<=through?'general-ledger?accountId='+encodeURIComponent(account)+'&from='+from+'&through='+through+'&limit=25&offset='+offset:'','journal_read');
 const rows=Array.isArray(report.data?.entries)?report.data.entries as Row[]:[];
 if(!accounts.allowed)return null;
 return <Panel title="General ledger account"><MoreRecords label="General ledger accounts" q={accounts} busy={c.busy}/><p className="muted">Complete posted account opening, period and closing totals. Positive signed balance = debit; negative = credit.</p><div className="form-stack form-grid-2"><Pick label="General ledger account" rows={accounts.data??[]} field="accountId" display={r=>str(r.code)+(r.active===false?' (inactive)':'')} value={account} set={v=>{setAccount(v);setOffset(0);}}/><Input label="General ledger from" type="date" value={from} set={v=>{setFrom(v);setOffset(0);}}/><Input label="General ledger through" type="date" value={through} set={v=>{setThrough(v);setOffset(0);}}/></div><Freshness q={report}/>{report.current&&report.data&&<><p>{str(report.data.code)} · classification {str(report.data.classification)} · {str(report.data.entryCount)} period entries.</p><ExportBar branch={c.branch} reportBase="general-ledger" query={'accountId='+encodeURIComponent(account)+'&from='+encodeURIComponent(from)+'&through='+encodeURIComponent(through)} allowPrint/><Table rows={[{measure:'Opening signed debit balance',amount:report.data.openingBalanceCentavos},{measure:'Period debit',amount:report.data.periodDebitCentavos},{measure:'Period credit',amount:report.data.periodCreditCentavos},{measure:'Closing signed debit balance',amount:report.data.closingBalanceCentavos}]} cols={[["measure","Complete account measure"],["amount","PHP",true]]}/><Table rows={rows.map(r=>({...r,postingLabel:humanPosting(r.postingType),sourceRef:shortCode(r.sourceId),subjectRef:shortCode(r.subjectId),reversalRef:r.reversalOf?shortCode(r.reversalOf):'—'}))} cols={[["businessDate","Business date"],["recordedAt","Recorded"],["postingLabel","Posting"],["sourceRef","Source"],["subjectRef","Subject"],["debitCentavos","Debit",true],["creditCentavos","Credit",true],["runningBalanceCentavos","Running signed balance",true],["reversalRef","Reversal of"]]} action={r=><button type="button" className="secondary compact-btn" onClick={()=>c.openJournal(id(r.journalId))}>Open journal</button>}/><div className="action-row"><button type="button" className="secondary" disabled={offset===0} onClick={()=>setOffset(x=>Math.max(0,x-25))}>Previous ledger entries</button><button type="button" className="secondary" disabled={rows.length<25||typeof report.data.entryCount!=='number'||offset+25>=report.data.entryCount} onClick={()=>setOffset(x=>x+25)}>Next ledger entries</button></div><p className="muted">{str(report.data.limitation)}</p></>}</Panel>;
}


export function ErpReports(c:Context){
 const available=reportTypes.filter(x=>c.grant('erp',x.grant));
 const hasFinanceOrJournal=c.grant('erp','journal_read')||c.grant('erp','finance_read');
 const categories:SubnavCategory[]=[
  ...(hasFinanceOrJournal?[{
   id:'statements',
   label:'Financial statements',
   items:[
    {id:'trial-balance',label:c.grant('erp','journal_read')?'Trial balance & party statements':'Party statements'},
    ...(qualification&&c.grant('erp','journal_read')?[{id:'income',label:'Income statement'},{id:'position',label:'Financial position'}]:[]),
   ],
  }]:[]),
  {
   id:'ledgers',
   label:'Ledgers & aging',
   items:[
    ...(qualification&&c.grant('erp','journal_read')?[{id:'ledger',label:'General ledger'}]:[]),
    ...(qualification&&c.grant('erp','finance_read')?[{id:'aging',label:'AP / AR aging'}]:[]),
    ...(c.grant('erp','journal_read')?[{id:'reconciliation',label:'Ledger reconciliation'}]:[]),
   ],
  },
  ...(qualification&&c.grant('erp','stock_read')&&c.grant('sales','report.read')?[{
   id:'profitability',
   label:'Margins & costs',
   items:[{id:'margins',label:'Margin summary'},{id:'sale-costs',label:'Historical sale costs'}],
  }]:[]),
  ...(available.length>0?[{
   id:'records',
   label:'Records browser',
   items:[{id:'records',label:'Branch records'}],
  }]:[]),
 ].filter(cat=>cat.items.length>0);
 const allDest=categories.flatMap(cat=>cat.items);
 const defaultDest=allDest[0]?.id??'records';
 const [localDest,setLocalDest]=useState(defaultDest);
 const requestedDest=c.subRoute&&/^[a-z-]+$/.test(c.subRoute)?c.subRoute:localDest;
 const currentDest=allDest.some(i=>i.id===requestedDest)?requestedDest:defaultDest;
 const [selected,setSelected]=useState(''),[offset,setOffset]=useState(0),[search,setSearch]=useState(''),[kind,setKind]=useState('All'),[from,setFrom]=useState(''),[to,setTo]=useState(''),[detail,setDetail]=useState<Row|null>(null),[journal,setJournal]=useState('');
 const report=available.find(x=>x.id===selected)??available[0];const pageSize=25;
 const rows=useRead<Row[]>(c,'erp',report?report.id+'?limit='+pageSize+'&offset='+offset:'',report?.grant??'',true);
 const items=useErpPages(c,'items','stock_read',rowId('itemId')),locations=useErpPages(c,'locations','stock_read',rowId('locationId')),parties=useErpPages(c,'parties','party_read',rowId('partyId')),accounts=useErpPages(c,'accounts','journal_read',rowId('accountId'));
 const journalDetail=useRead<{header:Row;lines:Row[]}>(c,'erp',journal?'journals/'+journal:'','journal_read');
 const name=(list:Row[]|undefined,key:string,value:unknown)=>list?.find(x=>x[key]===value)?.name??(typeof value==='string'?value:'Unavailable');
 const short=(v:unknown)=>typeof v==='string'?shortCode(v,''):'Unavailable';
 const decorate=(r:Row)=>({...r,...(report?.id==='purchase-orders'?{purchaseProgress:purchaseProgress(r),unreceivedCentavos:unreceivedValue(r)}:{}),...(report?.id==='accounts'?{classification:statementSectionLabel(r.classification),controlMapping:humanStatus(r.controlMapping)}:{}),...(report?.id==='journals'?{postingType:humanPosting(r.postingType)}:{}),...(report?.id==='movements'?{effectKind:humanPosting(r.effectKind)}:{}),itemName:name(items.data,'itemId',r.itemId),locationName:name(locations.data,'locationId',r.locationId),partyName:name(parties.data,'partyId',r.partyId??r.supplierId),reference:r.reference??short(r.returnId??r.requestId??r.orderId??r.receiptId??r.documentId??r.allocationId??r.journalId),remainingQuantity:typeof r.orderedQuantity==='number'&&typeof r.receivedQuantity==='number'?Number((r.orderedQuantity-r.receivedQuantity).toFixed(6)):null});
 const pageRows=rows.current?rows.data:undefined;
 const visible=(pageRows??[]).map(decorate).filter(r=>{const v=r as Row;const date=v.businessDate??v.actualPaidDate;return(!search.trim()||Object.values(v).some(x=>typeof x==='string'&&x.toLowerCase().includes(search.trim().toLowerCase())))&&(kind==='All'||(report?.id==='purchase-orders'?v.purchaseProgress===kind:v.kind===kind))&&(!from||(typeof date==='string'&&date>=from))&&(!to||(typeof date==='string'&&date<=to));});
 const sum=(key:string,subset:Row[]=visible)=>{let total=0;for(const r of subset){const n=r[key];if(typeof n!=='number'||!Number.isSafeInteger(n)||!Number.isSafeInteger(total+n))return null;total+=n;}return total;};
 const dateFilter=!!report?.cols.some(([k])=>k==='businessDate'||k==='actualPaidDate');
 const currentJournal=journalDetail.current&&journalDetail.data?.header.journalId===journal?journalDetail.data:undefined;
 function changeReport(value:string){setSelected(value);setOffset(0);setSearch('');setKind('All');setFrom('');setTo('');setDetail(null);setJournal('');}
 const recordsScreen=<div className="thermal-stack"><Panel title="Inventory and financial records"><p className="muted">Authoritative branch records, paginated. Refresh before financial decisions.</p><div className="form-stack form-grid-2"><label>Report<select aria-label="Report" value={report?.id??''} onChange={e=>changeReport(e.target.value)}>{available.map(x=><option key={x.id} value={x.id}>{x.label}</option>)}</select></label><Input label="Search current page" value={search} set={setSearch}/>{report?.id==='documents'&&<label>Document type<select aria-label="Document type" value={kind} onChange={e=>setKind(e.target.value)}><option>All</option><option>AP</option><option>AR</option></select></label>}{report?.id==='purchase-orders'&&<label>Receiving progress<select aria-label="Receiving progress" value={kind} onChange={e=>setKind(e.target.value)}><option>All</option><option>Awaiting delivery</option><option>Partially received</option><option>Fully received</option><option>Unknown</option></select></label>}{dateFilter&&<><Input label={report?.id==='allocations'?'From actual paid date':'From business date'} type="date" value={from} set={setFrom}/><Input label={report?.id==='allocations'?'Through actual paid date':'Through business date'} type="date" value={to} set={setTo}/></>}</div><MoreRecords label="Report ingredient names" q={items}/><MoreRecords label="Report location names" q={locations}/><MoreRecords label="Report party names" q={parties}/><MoreRecords label="Report accounts" q={accounts}/>{from&&to&&from>to&&<p role="alert">Start date is after end date.</p>}<Freshness q={{...rows,data:pageRows}}/>{pageRows&&report?<><div className="report-summary"><strong>{visible.length} displayed of {pageRows.length} returned records</strong>{report.id==='stock'&&<span>Displayed carrying value {money(sum('valueCentavos'))}</span>}{report.id==='documents'&&<><span>Displayed AP outstanding {money(sum('outstandingCentavos',visible.filter(r=>(r as Row).kind==='AP')))}</span><span>Displayed AR outstanding {money(sum('outstandingCentavos',visible.filter(r=>(r as Row).kind==='AR')))}</span></>}{report.id==='purchase-orders'&&<><span>Displayed agreed order value {money(sum('totalCentavos'))}</span><span>Displayed received value {money(sum('receivedCentavos'))}</span><span>Displayed unreceived order value {money(sum('unreceivedCentavos'))}</span></>}{report.id==='supplier-invoices'&&<span>Displayed supplier outstanding {money(sum('outstandingCentavos'))}</span>}</div><Table rows={visible} cols={report.cols} displayCell={stockCells(items.data,report.id==='stock'?['onHand','reserved','allocated','available']:report.id==='movements'?['quantityDelta','reservedDelta']:['purchase-requests','purchase-orders','receiving-reports','supplier-returns'].includes(report.id)?['quantity','orderedQuantity','receivedQuantity','remainingQuantity']:[])} action={r=><button type="button" className="secondary compact-btn" onClick={()=>{setDetail(r);setJournal(typeof r.journalId==='string'&&c.grant('erp','journal_read')?id(r.journalId):'');}}>View record</button>}/><div className="panel-head"><button type="button" className="secondary" disabled={offset===0} onClick={()=>{setOffset(x=>Math.max(0,x-pageSize));setDetail(null);setJournal('');}}>Previous page</button><span>Page {offset/pageSize+1}</span><button type="button" className="secondary" disabled={pageRows.length<pageSize} onClick={()=>{setOffset(x=>x+pageSize);setDetail(null);setJournal('');}}>Next page</button></div></>:<Loading q={rows}/>}</Panel>
   {detail&&report&&c.grant('erp',report.grant)&&pageRows&&(()=>{
    const split=splitRecordDetails(detail);
    return (
     <Panel title="Record detail">
      <button type="button" className="secondary" onClick={()=>{setDetail(null);setJournal('');}}>Close record detail</button>
      {split.business.length>0&&(
       <dl className="report-detail">
        {split.business.map(entry=>(
         <div key={entry.key}>
          <dt>{entry.label}</dt>
          <dd>{entry.value}</dd>
         </div>
        ))}
       </dl>
      )}
      {split.audit.length>0&&(
       <details className="audit-disclosure" style={{marginTop:'12px'}}>
        <summary>Technical &amp; audit references ({split.audit.length})</summary>
        <dl className="report-detail" style={{marginTop:'10px'}}>
         {split.audit.map(entry=>(
          <div key={entry.key}>
           <dt>{entry.label}</dt>
           <dd className="mono-num">{entry.value}</dd>
          </div>
         ))}
        </dl>
       </details>
      )}
     </Panel>
    );
   })()}
   {journal&&journalDetail.allowed&&<Panel title={`Posted journal detail · ${shortCode(journal)}`}><Freshness q={journalDetail}/>{currentJournal?<><p><strong>{humanPosting(currentJournal.header.postingType)}</strong> · {str(currentJournal.header.businessDate)}</p><details className="audit-disclosure" style={{marginBottom:'10px'}}><summary>Technical &amp; audit references</summary><dl className="report-detail" style={{marginTop:'8px'}}><div><dt>Journal ID</dt><dd className="mono-num">{journal}</dd></div><div><dt>Source reference</dt><dd className="mono-num">{str(currentJournal.header.sourceId)}</dd></div><div><dt>Subject reference</dt><dd className="mono-num">{str(currentJournal.header.subjectId)}</dd></div></dl></details>{typeof currentJournal.header.reversalOf==='string'&&<Btn onClick={()=>setJournal(id(currentJournal.header.reversalOf))}>View original journal</Btn>}<Table rows={currentJournal.lines.map(r=>({...r,accountCode:accounts.data?.find(a=>a.accountId===r.accountId)?.code??shortCode(r.accountId)}))} cols={[['accountCode','Account'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]}/>{(()=>{const debit=sum('debitCentavos',currentJournal.lines),credit=sum('creditCentavos',currentJournal.lines);return <p role={debit!==credit?'alert':'status'}>Journal debit {money(debit)} · Credit {money(credit)} · {debit!==null&&credit!==null&&debit===credit?'Balanced':'Not verified'}</p>;})()}</>:<Loading q={journalDetail}/>}</Panel>}</div>;

 function renderReport(){
  switch(currentDest){
   case 'income':return <IncomeStatement {...c}/>;
   case 'position':return <FinancialPosition {...c}/>;
   case 'ledger':return <GeneralLedger {...c} openJournal={j=>{setJournal(j);location.hash='#/reports/records';setLocalDest('records');}}/>;
   case 'aging':return <AgingReport {...c}/>;
   case 'reconciliation':return <LedgerReconciliation {...c}/>;
   case 'margins':return <HistoricalProfitability {...c}/>;
   case 'sale-costs':return <HistoricalSaleCosts {...c}/>;
   case 'records':return recordsScreen;
   default:return <AuthoritativeReports {...c}/>;
  }
 }

 return (
  <div className="thermal-stack">
   {categories.length>0?<Subnav categories={categories} activeId={currentDest} baseRoute="reports" onSelect={setLocalDest} ariaLabel="Financial report sections"/>:<EmptyState title="No reports authorized" message="Ask an administrator to grant financial or branch record report permissions."/>}
   {renderReport()}
  </div>
 );
}

function LedgerReconciliation(c:Context){
 const ledger=useRead<Row>(c,'erp','ledger-reconciliation','journal_read');
 const salesReport=useRead<{closedShifts:Row[]}>(c,'sales',c.grant('sales','report.read')?'report':'','report.read');
 const value=ledger.data;
 const safe=(x:unknown):x is number=>typeof x==='number'&&Number.isSafeInteger(x);
 const controls=value&&Array.isArray(value.controls)?value.controls as Row[]:[];
 const compare=(a:unknown,b:unknown)=>safe(a)&&safe(b)&&Number.isSafeInteger(a-b)?a-b:null;
 const stockDifference=safe(value?.stockMovementDifferenceCentavos)?value.stockMovementDifferenceCentavos:compare(value?.stockValueCentavos,value?.stockMovementValueCentavos);
 const inventoryDifference=compare(value?.stockValueCentavos,value?.currentInventoryLedgerCentavos);
 const closedShifts=Array.isArray(salesReport.data?.closedShifts)?salesReport.data.closedShifts:[];
 const shiftTrend=closedShifts.slice(-8).map(r=>({
  label:str(r.businessDate).slice(5)||shortCode(r.shiftId),
  primaryValue:typeof r.actualCentavos==='number'?r.actualCentavos:0,
  secondaryValue:typeof r.expectedCentavos==='number'?r.expectedCentavos:0,
  tooltip:`${str(r.businessDate)} · Counted ${money(r.actualCentavos)} vs Expected ${money(r.expectedCentavos)}`,
 }));
 return <>{ledger.allowed&&<Panel title="Current ledger reconciliation"><p>All-posted current branch snapshot, not an arbitrary historical valuation. Historical inventory account changes, shared AP/AR accounts and missing lineage require review; a balanced journal alone does not establish control reconciliation.</p><Freshness q={ledger}/>{value?<>
  <div className="chart-grid-2" style={{marginBottom:'14px'}}>
   <CurrencyBarChart
    title="Inventory value vs ledger balance"
    subtitle="Snapshot across stock valuation, cumulative movements, and posted inventory account"
    items={[
     {label:'Stock carrying value',value:safe(value.stockValueCentavos)?value.stockValueCentavos:0,tone:'primary'},
     {label:'Stock movement value',value:safe(value.stockMovementValueCentavos)?value.stockMovementValueCentavos:0,tone:'accent'},
     {label:'Inventory account',value:safe(value.currentInventoryLedgerCentavos)?value.currentInventoryLedgerCentavos:0,tone:'neutral'},
    ]}
    reconciliationNote={`Stock-to-movement diff ${money(stockDifference)} · Account diff ${money(inventoryDifference)}.`}
   />
   {c.grant('sales','report.read')&&(
    salesReport.error?(
     <div className="panel" style={{margin:0}}>
      <h4 style={{margin:'0 0 6px'}}>Closed-shift cash reconciliation trend</h4>
      <Freshness q={salesReport}/>
     </div>
    ):!salesReport.data?(
     <div className="panel" style={{margin:0}}>
      <h4 style={{margin:'0 0 6px'}}>Closed-shift cash reconciliation trend</h4>
      <Loading q={salesReport}/>
     </div>
    ):(
     <TrendBarChart
      title="Closed-shift cash reconciliation trend"
      subtitle="Counted cash (green) vs expected drawer cash (stone) for recent closed shifts"
      points={shiftTrend}
      reconciliationNote={`Showing latest ${shiftTrend.length} of ${closedShifts.length} closed shifts.`}
      emptyMessage="Close a counter shift to plot drawer cash trends."
     />
    )
   )}
  </div>
  <Table rows={[{measure:'Stock carrying value',amount:value.stockValueCentavos},{measure:'Stock movement value',amount:value.stockMovementValueCentavos},{measure:'Stock-to-movement difference',amount:stockDifference},{measure:'Current inventory account',amount:value.currentInventoryLedgerCentavos},{measure:'Current account difference',amount:inventoryDifference}]} cols={[['measure','Measure'],['amount','PHP',true]]}/><p>Stock key mismatches: {str(value.stockKeyMismatches)} · Historical inventory accounts: {str(value.historicalInventoryAccountCount)} · Unlinked documents: {str(value.unlinkedDocumentCount)} · Applied drawer movements without posted journal: {str(value.unpostedDrawerMovementCount)}</p><p>Inventory control status: {projectionLabel(value.inventoryStatus)} · Historical mapping mismatch: {str(value.historicalInventoryMappingMismatch)} · Control mismatches: {str(value.controlMismatchCount)} · Document allocation mismatches: {str(value.documentAllocationMismatchCount)} · Historical stock journal mismatches: {str(value.historicalStockJournalMismatchCount)} · Allocation journal mismatches: {str(value.allocationJournalMismatchCount)}</p><p role={value.hasFinancialReconciliationExceptions===true?'alert':'status'}>{value.hasFinancialReconciliationExceptions===true?'Server reports financial reconciliation exceptions — review required':value.hasFinancialReconciliationExceptions===false?'No detected exceptions in the current reconciliation projection (not complete financial assurance)':'Complete exception status unavailable'}</p><h3>AP and AR controls</h3><Table rows={controls.map(r=>({...r,difference:r.sharedControlAccount===true?null:safe(r.differenceCentavos)?r.differenceCentavos:compare(r.outstandingCentavos,r.ledgerCentavos),finding:typeof r.status==='string'?projectionLabel(r.status):r.sharedControlAccount===true?'Shared control account — review separately':compare(r.outstandingCentavos,r.ledgerCentavos)===0?'Display comparison matches; server status unavailable':'Review required'}))} cols={[['kind','Type'],['code','Account'],['outstandingCentavos','Outstanding',true],['ledgerCentavos','Ledger',true],['difference','Difference',true],['finding','Finding']]}/><p role={value.stockKeyMismatches===0&&stockDifference===0?'status':'alert'}>{value.stockKeyMismatches===0&&stockDifference===0?'Stock balances match movement value and quantities':'Stock movement reconciliation requires review'}</p></>:<Loading q={ledger}/>}</Panel>}</>;
}


// CX-02: consume the server's additive trial-balance operating summary, never derive it from journal pages.
function PeriodOperatingReport({report}:{report:Row}){
 const raw=report.operatingSummary;
 const summary=raw&&typeof raw==='object'&&!Array.isArray(raw)?raw as Row:undefined;
 const [group,setGroup]=useState('All');
 const labels:Record<string,string>={income:'Income',expense:'Expense / recognized cost',balance_sheet:'Balance sheet',unclassified:'Unclassified'};
 const statuses:Record<string,string>={classified_posted_movements:'Classified posted movements',classification_incomplete:'Classification incomplete — result withheld',no_posted_movements:'No posted movements in this period'};
 const accounts=Array.isArray(report.accounts)?report.accounts as Row[]:[];
 const status=summary?.status;
 const supported=!!summary&&summary.basis==='posted_journal_business_dates'&&typeof status==='string'&&Object.prototype.hasOwnProperty.call(statuses,status);
 const resultAvailable=supported&&(status==='classified_posted_movements'||status==='no_posted_movements')&&summary?.unclassifiedMovementAccountCount===0&&typeof summary.operatingResultCentavos==='number'&&Number.isSafeInteger(summary.operatingResultCentavos);
 return <section aria-label="Period operating report"><h3>Period operating report</h3><p>{str(report.from)} through {str(report.through)} · inclusive business dates · posted journal movements only.</p>
 {!supported||!summary?<p role="status">Server operating summary unavailable for this response. No income, expense or operating result is inferred from the trial balance.</p>:<>
 <p role={status==='classification_incomplete'?'alert':'status'}>{statuses[str(status)]}</p>
 <div className="report-summary"><span>Classified income {money(summary.classifiedIncomeCentavos)}</span><span>Classified expense / recognized cost {money(summary.classifiedExpenseCentavos)}</span><strong>Posted operating result {resultAvailable?money(summary.operatingResultCentavos):'Unavailable'}</strong></div>
 <p>{summary.costCoverageStatus==='not_assessed'?'Historical cost coverage has not been assessed.':'Historical cost coverage unavailable.'} {typeof summary.limitation==='string'?summary.limitation:'Not a cash balance, gross profit, tax report or proof of complete recognition.'}</p>
 <Table rows={[summary]} cols={[['unclassifiedMovementAccountCount','Unclassified accounts with movement'],['unclassifiedMovementDebitCentavos','Unclassified debit',true],['unclassifiedMovementCreditCentavos','Unclassified credit',true]]}/>
 {status==='classification_incomplete'&&<p>Review account classifications with an authorized accountant. Offsetting unclassified postings can still prevent a reliable operating result. The classified income and expense figures exclude unclassified movements.</p>}
 <div className="form-stack"><label>Operating report account group<select aria-label="Operating report account group" value={group} onChange={e=>setGroup(e.target.value)}><option value="All">All accounts</option>{Object.entries(labels).map(([value,label])=><option key={value} value={value}>{label}</option>)}</select></label></div>
 <p>Account detail uses the current chart classification, including inactive historical accounts. Contribution is signed and supplied by the server; balance-sheet activity does not represent operating expense or income. Filtering this table does not change the period totals.</p>
 <Table tableIdentity="period-operating-accounts" rows={accounts.filter(r=>group==='All'||r.reportingGroup===group)} rowIdentity={r=>str(r.accountId)} displayCell={(r,k)=>k==='classification'?statementSectionLabel(r.classification):k==='reportingGroup'?(typeof r.reportingGroup==='string'&&Object.prototype.hasOwnProperty.call(labels,r.reportingGroup)?labels[r.reportingGroup]:'Unavailable'):k==='active'?(r.active===true?'Active':r.active===false?'Inactive — historical':'Unavailable'):undefined} cols={[['code','Account'],['classification','Chart class'],['reportingGroup','Reporting group'],['active','Account status'],['movementDebit','Period debit',true],['movementCredit','Period credit',true],['operatingContributionCentavos','Signed operating contribution',true]]}/>
 </>}
 </section>;
}

function AuthoritativeReports(c:Context){
 const range=manilaRange();
 const [from,setFrom]=useState(range.from),[through,setThrough]=useState(range.today),[party,setParty]=useState(''),[partySearch,setPartySearch]=useState(''),[kind,setKind]=useState('AR'),[query,setQuery]=useState<{from:string;through:string;party:string;kind:string}|null>(null),[offset,setOffset]=useState(0),[journal,setJournal]=useState('');
 const parties=useErpPages(c,'parties','party_read',rowId('partyId'));
 const dates=query?'from='+encodeURIComponent(query.from)+'&through='+encodeURIComponent(query.through):'';
 const balance=useRead<Row>(c,'erp',query?'trial-balance?'+dates:'','journal_read');
 const statement=useRead<Row>(c,'erp',query?.party?'party-statement?partyId='+encodeURIComponent(query.party)+'&kind='+query.kind+'&'+dates+'&limit=25&offset='+offset:'','finance_read');
 const detail=useRead<{header:Row;lines:Row[]}>(c,'erp',journal?'journals/'+journal:'','journal_read');
 const good=/^\d{4}-\d{2}-\d{2}$/.test(from)&&/^\d{4}-\d{2}-\d{2}$/.test(through)&&from<=through;
 // Never display the previous party or date range under a newly submitted query.
 const tb=query&&balance.current&&balance.data?.from===query.from&&balance.data.through===query.through?balance.data:undefined;
 const st=query&&statement.current&&statement.data?.partyId===query.party&&statement.data.kind===query.kind&&statement.data.from===query.from&&statement.data.through===query.through?statement.data:undefined;
 const journalData=detail.current&&detail.data?.header.journalId===journal?detail.data:undefined;
 const changed=!!query&&(query.from!==from||query.through!==through||query.party!==party||query.kind!==kind);
 const totals=(r:Row)=>[['openingDebit','openingCredit'],['movementDebit','movementCredit'],['closingDebit','closingCredit']].every(([d,k])=>typeof r[d]==='number'&&Number.isSafeInteger(r[d])&&r[d]===r[k]);
 return <>{(c.grant('erp','journal_read')||c.grant('erp','finance_read'))&&<Panel title="Authoritative period reports"><p className="muted">Inclusive business dates. Download real PDF or Excel (.xlsx) statements directly once run.</p><div className="form-stack form-grid-2"><Input label="Report period from" type="date" value={from} set={setFrom}/><Input label="Report period through" type="date" value={through} set={setThrough}/>{c.grant('erp','finance_read')&&<><label>Statement type<select aria-label="Statement type" value={kind} onChange={e=>{setKind(e.target.value);setParty('');setPartySearch('');}}><option value="AR">AR — customer receivables</option><option value="AP">AP — supplier payables</option></select></label><Input label="Find statement party" value={partySearch} set={setPartySearch}/><Pick label="Statement party" rows={(parties.data??[]).filter(r=>(kind==='AR'?r.customer===true:r.supplier===true)&&(r.partyId===party||str(r.name).toLowerCase().includes(partySearch.trim().toLowerCase())))} field="partyId" display={r=>str(r.name)} value={party} set={setParty}/></>}<div className="form-actions"><Btn disabled={!good||(!party&&!c.grant('erp','journal_read'))} onClick={()=>{setQuery({from,through,party,kind});setOffset(0);setJournal('');c.refresh();}}>Run authoritative reports</Btn></div></div><MoreRecords label="Statement parties" q={parties}/>{changed&&<p role="status">Report controls changed. Run reports to replace the displayed period and party.</p>}{query&&<><p>Report period {query.from} through {query.through}{query.party?' · '+query.kind+' statement':' · trial balance only'}</p>{balance.allowed&&<section aria-label="Trial balance"><h3>Trial balance</h3><Freshness q={{...balance,data:tb}}/>{tb&&Array.isArray(tb.accounts)?<><PeriodOperatingReport report={tb}/>{qualification&&<ExportBar branch={c.branch} reportBase="trial-balance" query={dates} allowPrint/>}<Table rows={(tb.accounts as Row[]).map(r=>({...r,classificationLabel:statementSectionLabel(r.classification)}))} cols={[['code','Account'],['classificationLabel','Class'],['openingDebit','Opening Dr',true],['openingCredit','Opening Cr',true],['movementDebit','Movement Dr',true],['movementCredit','Movement Cr',true],['closingDebit','Closing Dr',true],['closingCredit','Closing Cr',true]]}/><Table rows={[{...tb,code:'Total'}]} cols={[['code','Total'],['openingDebit','Opening Dr',true],['openingCredit','Opening Cr',true],['movementDebit','Movement Dr',true],['movementCredit','Movement Cr',true],['closingDebit','Closing Dr',true],['closingCredit','Closing Cr',true]]}/><p role={totals(tb)?'status':'alert'}>{totals(tb)?'Server period totals balanced':'Period balance not verified in browser'}</p></>:<Loading q={balance}/>}</section>}
 {query.party&&statement.allowed&&<section aria-label="Party statement"><h3>Party statement</h3><p className="muted">{query.kind==='AP'?'Supplier payable statement':'Customer receivable statement'}.</p><Freshness q={{...statement,data:st}}/>{st&&Array.isArray(st.entries)?<><p>{str(st.partyName)} · {str(st.kind)} · {str(st.entryCount)} total entries</p>{qualification&&<ExportBar branch={c.branch} reportBase="party-statement" query={'partyId='+encodeURIComponent(query.party)+'&kind='+encodeURIComponent(query.kind)+'&'+dates} hasCsv={false} allowPrint/>}<Table tableIdentity="party-statement-summary" rows={[st]} cols={[['openingCentavos','Opening',true],['chargesCentavos','Charges',true],['settledCentavos','Settled',true],['closingCentavos','Closing',true]]}/><Table rows={(st.entries as Row[]).map(r=>({...r,statementEntry:r.entryKind==='origin'?(query.kind==='AP'?'Payable originated':'Receivable originated'):r.entryKind==='settlement'?'Settlement':str(r.entryKind),dateMeaning:r.entryKind==='settlement'?'Actual paid date':r.entryKind==='origin'?'Business date':'Date',documentBusinessDate:r.documentBusinessDate??(r.entryKind==='origin'?r.businessDate:null),actualPaidDate:r.actualPaidDate??(r.entryKind==='settlement'?r.businessDate:null),recordedAt:manilaDate(r.recordedAt),settlementTiming:r.entryKind!=='settlement'?'Not applicable':r.settlementBeforeDocument===true?'Paid before document date':r.settlementBeforeDocument===false?'No earlier paid date reported':'Timing check unavailable'}))} cols={[['businessDate','Effective date'],['dateMeaning','Date basis'],['statementEntry','Entry'],['documentBusinessDate','Document date'],['actualPaidDate','Actual paid date'],['recordedAt','Recorded at (Manila)'],['increaseCentavos','Increase',true],['decreaseCentavos','Decrease',true],['runningBalanceCentavos','Server running balance',true],['documentId','Document'],['allocationId','Allocation'],['sourceId','Source'],['settlementTiming','Settlement timing']]} action={r=>c.grant('erp','journal_read')?<button type="button" className="secondary compact-btn" onClick={()=>setJournal(id(r.journalId))}>View journal</button>:null}/><div className="panel-head"><button type="button" className="secondary" disabled={offset===0} onClick={()=>{setOffset(x=>Math.max(0,x-25));setJournal('');}}>Previous statement page</button><span>Page {offset/25+1} · {st.entries.length?offset+1:0}–{offset+st.entries.length} of {str(st.entryCount)} entries</span><button type="button" className="secondary" disabled={typeof st.entryCount!=='number'||offset+25>=st.entryCount} onClick={()=>{setOffset(x=>x+25);setJournal('');}}>Next statement page</button></div></>:<Loading q={statement}/>}</section>}
 {journal&&detail.allowed&&<section aria-label="Statement source journal"><h3>Statement source journal</h3><Freshness q={{...detail,data:journalData}}/>{journalData?<><p>{str(journalData.header.postingType)} · {str(journalData.header.sourceId)}</p><Table rows={journalData.lines} cols={[['accountId','Account'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]}/></>:<Loading q={detail}/>}</section>}</>}</Panel>}</>;
}
