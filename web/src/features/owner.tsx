import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useOperationalRecovery} from '../operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {has,reason,ApiError,iam,request,change,withSessionLock,type Admin,type Effective} from '../iam';
import {read,execute,sales,erp,register,uid,id,version,cents,quantity,money,businessPath,type Operation,type Row,type Receipt} from '../qualification-api';
import {WorkspaceTabs} from '../ui/Tabs';
import {ExportBar} from '../ui/ExportBar';
import {ShiftCloseThermalPanel} from '../ui/PrintControls';
import {Dialog} from '../ui/Dialog';
import { str, Panel, Pick, Table, Input, Btn, Loading, useRead, Freshness, movementLabel, CashierExpenseRequests, Receivables, stockCells, registerName, bounded } from '../qualification-shared';
import type { Context } from '../qualification-shared';

function MixedRefundManager({c,candidates}:{c:Context;candidates:{data:Row[]|undefined;error:string;allowed:boolean}}){
 const [selected,setSelected]=useState(''),[why,setWhy]=useState(''),[references,setReferences]=useState<Record<string,string>>({}),[checked,setChecked]=useState(false),[err,setErr]=useState(''),[reviewing,setReviewing]=useState(false);const lock=useRef(false);
 const row=candidates.data?.find(r=>r.saleId===selected);
 const tenders=Array.isArray(row?.tenders)?row.tenders as Row[]:[];
 useEffect(()=>{setChecked(false);setReferences({});setWhy('');setErr('');},[selected,row?.saleVersion]);
 function label(r:Row){const list=Array.isArray(r.tenders)?r.tenders as Row[]:[];const total=list.reduce((sum,line)=>sum+(typeof line.amountCentavos==='number'&&Number.isSafeInteger(line.amountCentavos)?line.amountCentavos:0),0);return 'Order '+str(r.saleId).slice(0,8)+' · '+str(r.businessDate)+' · '+money(total);}
 async function approve(){if(!row||!checked||lock.current||c.busy)return;lock.current=true;setReviewing(true);setErr('');try{const now=await read<Row[]>(c.branch,'erp','mixed-reversal-candidates');const current=now.find(r=>r.saleId===row.saleId);if(!current||current.saleVersion!==row.saleVersion||JSON.stringify(current.tenders)!==JSON.stringify(row.tenders)){setChecked(false);setErr('Original tender or order version changed. Review the refreshed candidate before approving.');c.refresh();return;}c.run(()=>{const cashExchangeId=uid();const lines=tenders.map(line=>{const kind=str(line.kind),amountCentavos=version(line.amountCentavos);if(!amountCentavos||!['Cash','ManualClearing'].includes(kind))throw Error('Unsupported original tender');const externalReference=kind==='ManualClearing'?references[id(line.tenderId)]?.trim():null;if(kind==='ManualClearing'&&!externalReference)throw Error('Original-channel refund reference required for every clearing tender.');return{tenderId:id(line.tenderId),originalJournalId:id(line.originalJournalId),amountCentavos,evidenceId:uid(),cashExchangeId:kind==='Cash'?cashExchangeId:null,externalReference};});if(!lines.length||lines.length>100)throw Error('Missing original tenders');return erp('approve-mixed-reversal',{requesterId:id(row.requesterId),command:{sourceId:uid(),saleId:id(row.saleId),expectedSaleVersion:version(row.saleVersion),approvalId:uid(),lines,reason:why.trim(),businessDate:str(row.businessDate)}});});}catch(e){setErr(reason(e));}finally{lock.current=false;setReviewing(false);}}
 return <Panel title="Full pre-preparation reversal review"><p>All original confirmed tenders must be reversed to their original channels. No partial or post-preparation return, bank settlement or second cash payout is authorized.</p>{candidates.data?<div className="form-stack"><Pick label="Order eligible for reversal" rows={candidates.data} field="saleId" display={label} value={selected} set={setSelected}/>{row&&<><Table rows={tenders} cols={[['kind','Original tender'],['amountCentavos','Amount',true],['originalJournalId','Original journal']]}/>{tenders.filter(t=>t.kind==='ManualClearing').map(t=><label key={id(t.tenderId)}>Original-channel refund reference ({money(t.amountCentavos)})<input aria-label={'Refund reference '+str(t.tenderId).slice(0,8)} maxLength={128} value={references[id(t.tenderId)]??''} onChange={e=>setReferences(x=>({...x,[id(t.tenderId)]:e.target.value}))}/></label>)}<Input label="Full reversal reason" value={why} set={setWhy}/><label><input type="checkbox" checked={checked} onChange={e=>setChecked(e.target.checked)}/> Independently reviewed all exact original tenders and refund references; no external effects before durable intent.</label><Btn disabled={c.busy||reviewing||!checked||!why.trim()||!tenders.length||tenders.some(t=>t.kind==='ManualClearing'&&!references[id(t.tenderId)]?.trim())} onClick={()=>void approve()}>Approve full reversal</Btn>{err&&<p role="alert">{err}</p>}</>}</div>:<Loading q={candidates}/>}</Panel>;
}

function parsePolicyValue(jsonStr:string):{kind:'boolean'|'number'|'string';raw:string;boolVal:boolean}{
 try{
  const parsed=JSON.parse(jsonStr);
  if(typeof parsed==='boolean')return{kind:'boolean',raw:String(parsed),boolVal:parsed};
  if(typeof parsed==='number')return{kind:'number',raw:String(parsed),boolVal:false};
  if(typeof parsed==='string')return{kind:'string',raw:parsed,boolVal:false};
 }catch{/* fallback to raw */}
 return{kind:'string',raw:jsonStr,boolVal:false};
}

function formatPolicyDisplay(jsonStr:unknown):string{
 if(typeof jsonStr!=='string')return str(jsonStr);
 try{
  const parsed=JSON.parse(jsonStr);
  if(typeof parsed==='boolean')return parsed?'Enabled':'Disabled';
  if(typeof parsed==='number'||typeof parsed==='string')return String(parsed);
 }catch{/* fallback */}
 return jsonStr;
}

function BranchPoliciesPanel(c:Context){
 const policies=useRead<Row[]>(c,'erp','branch-policies','stock_read');
 const history=useRead<Row[]>(c,'erp','branch-policy-history?limit=25&offset=0','stock_read');
 const [policyKey,setPolicyKey]=useState(''),[val,setVal]=useState(''),[valKind,setValKind]=useState<'boolean'|'number'|'string'>('string'),[boolVal,setBoolVal]=useState(false),[why,setWhy]=useState('');
 const selected=policies.data?.find(p=>p.policyKey===policyKey);
 if(!qualification||!c.grant('erp','stock_read'))return null;
 return <Panel title="Branch business policies"><p className="muted">Configure café defaults for this branch. Centrally locked policies are managed at the company level.</p><Freshness q={policies}/>{policies.data?<Table rows={policies.data.map(p=>({...p,displayValue:formatPolicyDisplay(p.effectiveValueJson)}))} cols={[['label','Policy'],['displayValue','Current setting'],['inherited','Inherited'],['centrallyLocked','Locked']]} action={c.grant('erp','stock_setup')?r=>r.centrallyLocked===true?<span className="muted">Locked</span>:<button type="button" className="secondary compact-btn" onClick={()=>{const p=parsePolicyValue(str(r.effectiveValueJson));setPolicyKey(str(r.policyKey));setValKind(p.kind);setVal(p.raw);setBoolVal(p.boolVal);setWhy('');}}>Edit</button>:undefined}/>:<Loading q={policies}/>}
 {selected&&c.grant('erp','stock_setup')&&<div className="form-stack"><h3>Edit · {str(selected.label)}</h3>{valKind==='boolean'?<label><input type="checkbox" checked={boolVal} onChange={e=>setBoolVal(e.target.checked)}/> Enabled</label>:<Input label={valKind==='number'?'Numeric value':'Value'} value={val} set={setVal} inputMode={valKind==='number'?'decimal':'text'}/>}<Input label="Change reason" value={why} set={setWhy} placeholder="e.g. Updated receipt footer text"/><div className="action-row"><Btn disabled={c.busy||(valKind!=='boolean'&&!val.trim())||!why.trim()} onClick={()=>{const encoded=valKind==='boolean'?JSON.stringify(boolVal):valKind==='number'?JSON.stringify(Number(val)):JSON.stringify(val.trim());c.run(()=>erp('branch-policy',{revisionId:uid(),policyKey:str(selected.policyKey),expectedRevisionId:typeof selected.revisionId==='string'?id(selected.revisionId):null,valueJson:encoded,reason:why.trim()}));setPolicyKey('');}}>Save policy</Btn><button type="button" className="secondary" onClick={()=>setPolicyKey('')}>Cancel</button></div></div>}
 {history.data&&history.data.length>0&&<><h3>Policy change history</h3><Table rows={history.data.map(h=>({...h,displayValue:formatPolicyDisplay(h.valueJson)}))} cols={[['policyKey','Policy'],['displayValue','Value'],['reason','Reason'],['createdAt','Changed']]}/></>}</Panel>;
}

function MerchantSettlementAndGovernancePanel(c:Context&{section:'treasury'|'accounting'|'tables'|'policies'}){
 const policies=useRead<Row[]>(c,'erp','merchant-settlement-policies','finance_read',true);
 const clearing=useRead<Row[]>(c,'erp','merchant-clearing-queue?limit=50&offset=0','finance_read',true);
 const batches=useRead<Row[]>(c,'erp','merchant-settlement-batches?limit=50&offset=0','finance_read',true);
 const refunds=useRead<Row[]>(c,'erp','historical-refunds?limit=25&offset=0','finance_read',true);
 const refundCandidates=useRead<Row[]>(c,'erp','historical-refund-candidates?limit=50&offset=0','finance_read',false);
 const discountRules=useRead<Row[]>(c,'erp','discount-rules?limit=50&offset=0','approve-cash-operation',false,'sales');
 const procPolicies=useRead<Row[]>(c,'erp','procurement-policies','procurement_read',false);
 const fiscal=useRead<Row>(c,'erp','fiscal-compliance-status','finance_read',false);
 const stdAcc=useRead<Row>(c,'erp','standard-accounting-profile','finance_read',false);
 const monthCloses=useRead<Row[]>(c,'erp','monthly-period-closes?limit=24&offset=0','journal_read',false);
 const periods=useRead<Row[]>(c,'erp','accounting-periods?limit=24&offset=0','journal_read',false);
 const adjustments=useRead<Row[]>(c,'erp','balance-adjustments?limit=25&offset=0','finance_read',false);
 const advances=useRead<Row[]>(c,'erp','party-advances?limit=25&offset=0','finance_read',false);
 const openDocs=useRead<Row[]>(c,'erp','documents?limit=50&offset=0','finance_read',false);
 const accounts=useRead<Row[]>(c,'erp','accounts?limit=50&offset=0','journal_read',false);
 const parties=useRead<Row[]>(c,'erp','parties?limit=50&offset=0','party_read',false);
 const menu=useRead<Row[]>(c,'sales','menu','menu.read',false);
 const tables=useRead<Row[]>(c,'erp','cafe-tables?limit=50&offset=0','menu.read',false,'sales');
 const reservations=useRead<Row[]>(c,'erp','cafe-reservations?limit=50&offset=0','booking.read',false,'sales');
 const now=new Date(),ym=`${now.getFullYear()}-${String(now.getMonth()+1).padStart(2,'0')}`,lastDay=new Date(now.getFullYear(),now.getMonth()+1,0).getDate(),today=`${ym}-${String(now.getDate()).padStart(2,'0')}`;
 const [decisionReason,setDecisionReason]=useState(''),[allowFeeVar,setAllowFeeVar]=useState(false);
 const [payFrom,setPayFrom]=useState(`${ym}-01`),[payThrough,setPayThrough]=useState(`${ym}-${String(lastDay).padStart(2,'0')}`);
 const [drawer,setDrawer]=useState<''|'batch'|'refund'|'adj'|'alloc'|'terms'|'month'|'table'|'xfer'|'res'|'pricing'|'discount'>('');
 const [ch,setCh]=useState('GCASH'),[stmtRef,setStmtRef]=useState(''),[depDate,setDepDate]=useState(today),[depAmt,setDepAmt]=useState(''),[feeAmt,setFeeAmt]=useState('0'),[pickedTenders,setPickedTenders]=useState<string[]>([]);
 const [refSale,setRefSale]=useState(''),[refAmt,setRefAmt]=useState(''),[refFund,setRefFund]=useState('TreasuryCash'),[refFundAcc,setRefFundAcc]=useState(''),[refExtRef,setRefExtRef]=useState(''),[refReason,setRefReason]=useState('');
 const [adjDoc,setAdjDoc]=useState(''),[adjKind,setAdjKind]=useState('BadDebtWriteOff'),[adjOff,setAdjOff]=useState(''),[adjAmt,setAdjAmt]=useState(''),[adjReason,setAdjReason]=useState('');
 const [allocParty,setAllocParty]=useState(''),[allocKind,setAllocKind]=useState<'AR'|'AP'>('AR'),[allocAmt,setAllocAmt]=useState(''),[allocRef,setAllocRef]=useState(''),[allocReason,setAllocReason]=useState('Oldest-first assisted allocation');
 const [termParty,setTermParty]=useState(''),[termRole,setTermRole]=useState<'Customer'|'Supplier'>('Customer'),[termLimit,setTermLimit]=useState('5000.00'),[termDays,setTermDays]=useState('7'),[termGrace,setTermGrace]=useState('2'),[termBlock,setTermBlock]=useState(true);
 const [mYear,setMYear]=useState(String(now.getFullYear())),[mMonth,setMMonth]=useState(String(now.getMonth()+1)),[closePeriodId,setClosePeriodId]=useState(''),[closeReason,setCloseReason]=useState('');
 const [tblLabel,setTblLabel]=useState(''),[tblSeats,setTblSeats]=useState('4');
 const [xferFrom,setXferFrom]=useState(''),[xferTo,setXferTo]=useState(''),[xferReason,setXferReason]=useState('Guests relocated to larger table');
 const [resName,setResName]=useState(''),[resContact,setResContact]=useState(''),[resWhen,setResWhen]=useState(`${today}T14:00`),[resGuests,setResGuests]=useState('2'),[resTbl,setResTbl]=useState('');
 const [priceVar,setPriceVar]=useState(''),[priceScope,setPriceScope]=useState<'CompanyBase'|'BranchOverride'|'ChannelOverride'>('BranchOverride'),[priceAmt,setPriceAmt]=useState(''),[priceReason,setPriceReason]=useState('Scheduled branch price update');
 const [discCode,setDiscCode]=useState(''),[discName,setDiscName]=useState(''),[discKind,setDiscKind]=useState<'Scheduled'|'Product'|'Customer'|'Quantity'|'Discretionary'>('Scheduled'),[discPct,setDiscPct]=useState('10'),[discFixed,setDiscFixed]=useState('0'),[discReason,setDiscReason]=useState('Promotional discount rule');
 if(!qualification||(!c.grant('erp','finance_read')&&!c.grant('erp','procurement_read')&&!c.grant('sales','booking.read')&&!c.grant('sales','menu.read')))return null;

 const activePolicy=(policies.data??[]).find(p=>str(p.channel).toUpperCase()===ch.toUpperCase()&&p.enabled===true);
 const clearingForChannel=(clearing.data??[]).filter(t=>str(t.channel).toUpperCase()===ch.toUpperCase()&&!t.activeBatchState);
 function toggleTender(tid:string){
  const next=pickedTenders.includes(tid)?pickedTenders.filter(x=>x!==tid):[...pickedTenders,tid];
  setPickedTenders(next);
  const rows=(clearing.data??[]).filter(t=>next.includes(str(t.tenderId)));
  const sumNet=rows.reduce((a,r)=>a+(typeof r.expectedNetCentavos==='number'?r.expectedNetCentavos:0),0);
  const sumFee=rows.reduce((a,r)=>a+(typeof r.expectedFeeCentavos==='number'?r.expectedFeeCentavos:0),0);
  if(next.length>0){setDepAmt((sumNet/100).toFixed(2));setFeeAmt((sumFee/100).toFixed(2));}
 }
 const selectedRefundOrder=(refundCandidates.data??[]).find(o=>str(o.saleId)===refSale);
 const refundTenders=Array.isArray(selectedRefundOrder?.tenders)?selectedRefundOrder.tenders as Row[]:[];
 const plannedRefund=(()=>{
  let rem=0;try{rem=refAmt.trim()?cents(refAmt.trim()):0;}catch{return[];}
  const plan:{tenderId:string;kind:string;channel:string;amount:number}[]=[];
  for(const t of refundTenders){
   if(rem<=0)break;
   const cap=typeof t.remainingCentavos==='number'?t.remainingCentavos:0;
   if(cap<=0)continue;
   const take=Math.min(rem,cap);
   plan.push({tenderId:str(t.tenderId),kind:str(t.kind),channel:str(t.channel),amount:take});
   rem-=take;
  }
  return plan;
 })();
 const refundNeedsClearingRef=plannedRefund.some(x=>x.kind==='ManualClearing');
 const refundNeedsCashFunding=plannedRefund.some(x=>x.kind==='Cash');
 const cashFundingAccounts=(accounts.data??[]).filter(a=>a.active!==false&&(['treasury_cash','cash_drawer'].includes(str(a.controlMapping))||str(a.code).includes('TREASURY')||str(a.code).includes('CASH')));
 const openPeriods=(periods.data??[]).filter(p=>p.locked!==true);
 const selectedPeriod=openPeriods.find(p=>str(p.periodId)===closePeriodId);
 const occupiedTables=(tables.data??[]).filter(t=>t.status==='Occupied');
 const availableTables=(tables.data??[]).filter(t=>t.status==='Available'&&t.enabled!==false);
 const fromTblObj=occupiedTables.find(t=>str(t.tableId)===xferFrom);
 const toTblObj=availableTables.find(t=>str(t.tableId)===xferTo);
 const openArAp=(openDocs.data??[]).filter(d=>typeof d.outstandingCentavos==='number'&&d.outstandingCentavos>0);
 const offsetAccounts=(accounts.data??[]).filter(a=>a.active!==false&&!['cash_drawer','treasury_cash','bank_settlement','merchant_clearing','accounts_receivable','accounts_payable'].includes(str(a.controlMapping)));

 return <>
  {c.section==='treasury'&&c.grant('erp','finance_read')&&<Panel title="Merchant settlement & clearing reconciliation"><p>Payment confirmation posts to clearing only; bank settlement requires assisted deposit matching and independent authorization. Unexpected clearing shortages cannot auto-write-off.</p>
   <div className="action-row">
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('batch')}>Prepare settlement batch</Btn>}
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('refund')}>Request historical refund</Btn>}
    {c.grant('sales','menu.read')&&c.grant('erp','catalog_write')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setDrawer('pricing')}>Publish price schedule</button>}
    {c.grant('sales','approve-cash-operation')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setDrawer('discount')}>Publish discount rule</button>}
   </div>
   <h3>Configured channel policies</h3><Freshness q={policies}/>{policies.data?<Table rows={policies.data} cols={[['channel','Channel'],['settlementDelayDays','Delay (days)'],['feeBasisPoints','Fee (bps)'],['fixedFeeCentavos','Fixed fee',true],['feeRoundingMode','Rounding'],['varianceToleranceCentavos','Tolerance',true],['enabled','Enabled']]}/>:<Loading q={policies}/>}
   <h3>Unsettled confirmed clearing queue</h3><Freshness q={clearing}/>{clearing.data?<Table rows={clearing.data} cols={[['channel','Channel'],['evidenceReference','Reference'],['businessDate','Sale date'],['expectedSettlementDate','Expected payout date'],['grossCentavos','Gross',true],['expectedFeeCentavos','Expected fee',true],['expectedNetCentavos','Expected net',true],['activeBatchState','Batch state']]}/>:<Loading q={clearing}/>}
   <h3>Settlement batches & review</h3><Freshness q={batches}/>{c.grant('erp','approve_finance')&&<div className="form-stack"><Input label="Independent settlement decision reason" value={decisionReason} set={setDecisionReason}/><label><input type="checkbox" checked={allowFeeVar} onChange={e=>setAllowFeeVar(e.target.checked)}/> Authorize balanced fee variance (never writes off unexplained deposit gaps)</label></div>}
   {batches.data?<Table rows={batches.data} cols={[['channel','Channel'],['statementReference','Statement'],['depositDate','Deposit date'],['grossCentavos','Gross',true],['expectedNetCentavos','Expected net',true],['actualDepositCentavos','Actual deposit',true],['actualFeeCentavos','Actual fee',true],['varianceCentavos','Variance',true],['state','State']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingReview'||r.state==='DiscrepancyReview'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('merchant-settlement-decide',{batchId:id(r.batchId),approve:true,allowFeeVariance:allowFeeVar,reason:decisionReason.trim()}))}>Approve & post</Btn><button type="button" className="secondary" disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('merchant-settlement-decide',{batchId:id(r.batchId),approve:false,allowFeeVariance:false,reason:decisionReason.trim()}))}>Reject</button></div>:null:undefined}/>:<Loading q={batches}/>}
   <h3>Historical clearing-first refunds</h3><Freshness q={refunds}/>{refunds.data?<Table rows={refunds.data.map(r=>({...r,saleCode:'#'+str(r.saleId).slice(0,6).toUpperCase()}))} cols={[['saleCode','Order'],['refundBusinessDate','Refund date'],['requestedAmountCentavos','Total',true],['clearingAmountCentavos','Clearing',true],['cashAmountCentavos','Cash',true],['cashFundingSource','Cash funding'],['state','State']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingApproval'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('historical-refund-decide',{refundId:id(r.refundId),approve:true,reason:decisionReason.trim()}))}>Approve refund</Btn><button type="button" className="secondary" disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('historical-refund-decide',{refundId:id(r.refundId),approve:false,reason:decisionReason.trim()}))}>Reject</button></div>:null:undefined}/>:<Loading q={refunds}/>}
   {c.grant('sales','approve-cash-operation')&&<><h3>Active discount rules</h3><Freshness q={discountRules}/>{discountRules.data?<Table rows={discountRules.data.map(r=>({...r,valueLabel:typeof r.percentageBps==='number'&&r.percentageBps>0?`${(r.percentageBps/100).toFixed(2)}%`:money(r.fixedCentavos)}))} cols={[['code','Code'],['name','Rule name'],['kind','Kind'],['valueLabel','Discount'],['priority','Priority'],['enabled','Enabled']]}/>:<Loading q={discountRules}/>}</>}
  </Panel>}
  {c.section==='policies'&&c.grant('erp','procurement_read')&&<Panel title="Procurement pathway & three-way match policies"><Freshness q={procPolicies}/>{procPolicies.data?<Table rows={procPolicies.data} cols={[['directPurchaseLimitCentavos','Direct purchase limit',true],['receivingQtyToleranceBps','Recv qty tol (bps)'],['receivingPriceToleranceBps','Recv price tol (bps)'],['threeWayMatchMode','Three-way mode'],['invoiceVarianceToleranceCentavos','Invoice tol',true],['enabled','Enabled'],['reason','Reason']]}/>:<Loading q={procPolicies}/>}</Panel>}
  {c.section==='accounting'&&c.grant('erp','finance_read')&&<Panel title="Standard accounting, monthly closure, AP/AR adjustments & payroll export">
   {fiscal.data&&<p><strong>Internal-only accounting mode:</strong> {String(fiscal.data.accountingDisclaimer||'Internal management accounting only; statutory invoicing gated.')}</p>}
   {stdAcc.data&&<div className="action-row"><span>Bookkeeping template: {Number(stdAcc.data.activeAccountCount)>0?`${String(stdAcc.data.activeAccountCount)} active accounts · ${String(stdAcc.data.approvedPostingMapCount)} posting rules`:'Not initialized yet'}</span>{c.grant('erp','approve_finance')&&<Btn disabled={c.busy} onClick={()=>{if(window.confirm('Initialize standard café chart of accounts and posting rules for this branch?'))c.run(()=>erp('standard-accounting-provision',{setupId:uid(),reason:'Provision standard cafe chart and posting rules'}));}}>Provision standard café accounts</Btn>}</div>}
   <div className="action-row">
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('adj')}>Request balance adjustment</Btn>}
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('alloc')}>Assisted AP/AR allocation</Btn>}
    {c.grant('erp','approve_finance')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setDrawer('terms')}>Party credit terms</button>}
    {c.grant('erp','approve_finance')&&<Btn disabled={c.busy} onClick={()=>setDrawer('month')}>Open / close accounting month</Btn>}
   </div>
   <h3>Controlled AP/AR balance adjustments</h3><Freshness q={adjustments}/>{adjustments.data?<Table rows={adjustments.data} cols={[['documentKind','Kind'],['adjustmentKind','Adjustment'],['partyName','Party'],['amountCentavos','Amount',true],['businessDate','Date'],['requestReason','Reason'],['state','State']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingApproval'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('balance-adjustment-decide',{adjustmentId:id(r.adjustmentId),expectedDocumentVersion:version(r.documentVersion??0),approve:true,reason:decisionReason.trim()}))}>Approve</Btn><button type="button" className="secondary" disabled={c.busy||!decisionReason.trim()} onClick={()=>c.run(()=>erp('balance-adjustment-decide',{adjustmentId:id(r.adjustmentId),expectedDocumentVersion:version(r.documentVersion??0),approve:false,reason:decisionReason.trim()}))}>Reject</button></div>:null:undefined}/>:<Loading q={adjustments}/>}
   <h3>Customer & supplier advances / unapplied balances</h3><Freshness q={advances}/>{advances.data?<Table rows={advances.data} cols={[['kind','Kind'],['partyName','Party'],['reference','Ref'],['originalCentavos','Original',true],['remainingCentavos','Remaining',true],['businessDate','Date']]}/>:<Loading q={advances}/>}
   {c.grant('erp','journal_read')&&<><h3>Monthly accounting period closures</h3><Freshness q={monthCloses}/>{monthCloses.data?<Table rows={monthCloses.data} cols={[['periodMonth','Month'],['startDate','Start'],['endDate','End'],['journalCount','Journals'],['totalDebitCentavos','Debits',true],['openShiftCountAtClose','Open shifts'],['reason','Close reason']]}/>:<Loading q={monthCloses}/>}</>}
   <h3>External payroll working-hour export (no internal payroll calculation)</h3>
   <div className="action-row"><Input label="From (YYYY-MM-DD)" value={payFrom} set={setPayFrom}/><Input label="Through (YYYY-MM-DD)" value={payThrough} set={setPayThrough}/><a className="secondary" download={`payroll-hours-${payFrom}-to-${payThrough}.csv`} href={`/api/v1${businessPath(c.branch,'erp','payroll-working-hours.csv')}?from=${encodeURIComponent(payFrom)}&through=${encodeURIComponent(payThrough)}`}>Download CSV</a><a className="secondary" download={`payroll-hours-${payFrom}-to-${payThrough}.xlsx`} href={`/api/v1${businessPath(c.branch,'erp','payroll-working-hours.xlsx')}?from=${encodeURIComponent(payFrom)}&through=${encodeURIComponent(payThrough)}`}>Download XLSX</a></div>
  </Panel>}
  {c.section==='tables'&&(c.grant('sales','menu.read')||c.grant('sales','booking.read'))&&<Panel title="Cafe table workspace & reservations">
   <div className="action-row">
    {c.grant('sales','booking-revise')&&<Btn disabled={c.busy} onClick={()=>setDrawer('table')}>Add / update table</Btn>}
    {c.grant('sales','confirm-cart')&&<button type="button" className="secondary" disabled={c.busy||!occupiedTables.length||!availableTables.length} onClick={()=>setDrawer('xfer')}>Transfer table order</button>}
    {c.grant('sales','booking-reserve')&&<Btn disabled={c.busy} onClick={()=>setDrawer('res')}>New reservation</Btn>}
   </div>
   {c.grant('sales','menu.read')&&<><h3>Tables</h3><Freshness q={tables}/>{tables.data?<Table rows={tables.data} cols={[['label','Table'],['seats','Seats'],['status','Status'],['enabled','Enabled']]} action={c.grant('sales','confirm-cart')?r=><div className="action-row">{r.status!=='Available'&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>c.run(()=>erp('cafe-table-status',{tableId:id(r.tableId),status:'Available',activeDraftId:null,expectedVersion:version(r.version)}))}>Mark available</button>}</div>:undefined}/>:<Loading q={tables}/>}</>}
   {c.grant('sales','booking.read')&&<><h3>Reservations</h3><Freshness q={reservations}/>{reservations.data?<Table rows={reservations.data} cols={[['customerName','Customer'],['contactInfo','Contact'],['reservedFor','When'],['guestCount','Guests'],['tableLabel','Table'],['status','Status']]} action={c.grant('sales','booking-revise')?r=>r.status==='Pending'||r.status==='Confirmed'?<div className="action-row"><Btn disabled={c.busy} onClick={()=>c.run(()=>erp('cafe-reservation-update',{reservationId:id(r.reservationId),nextStatus:r.status==='Pending'?'Confirmed':'Seated',tableId:r.tableId??null,bookingId:r.bookingId??null,expectedVersion:version(r.version),notes:'Operator status update',cancellationReason:null}))}>{r.status==='Pending'?'Confirm':'Seat'}</Btn><button type="button" className="secondary" disabled={c.busy} onClick={()=>c.run(()=>erp('cafe-reservation-update',{reservationId:id(r.reservationId),nextStatus:'Cancelled',tableId:r.tableId??null,bookingId:r.bookingId??null,expectedVersion:version(r.version),notes:null,cancellationReason:decisionReason.trim()||'Customer requested cancellation'}))}>Cancel</button></div>:null:undefined}/>:<Loading q={reservations}/>}</>}
  </Panel>}

  <Dialog open={drawer==='batch'} onClose={()=>setDrawer('')} title="Prepare merchant settlement batch" subtitle="Select confirmed clearing tenders from queue" variant="drawer-right">
   <div className="form-stack">
    <label>Channel<select value={ch} onChange={e=>{setCh(e.target.value);setPickedTenders([]);}}>{['GCASH','MAYA','CARD','BANK'].map(x=><option key={x} value={x}>{x}</option>)}</select></label>
    {!activePolicy&&<p role="alert">No active merchant settlement policy configured for {ch}.</p>}
    <div className="picker-list">
     {clearingForChannel.length===0?<span className="muted">No unsettled {ch} tenders awaiting batching.</span>:clearingForChannel.map(t=><label className="picker-row" key={str(t.tenderId)}><input type="checkbox" checked={pickedTenders.includes(str(t.tenderId))} onChange={()=>toggleTender(str(t.tenderId))}/><span>{str(t.evidenceReference)} · {str(t.businessDate)} · Net {money(t.expectedNetCentavos)}</span></label>)}
    </div>
    <Input label="Bank statement reference" value={stmtRef} set={setStmtRef}/>
    <Input label="Deposit date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Actual bank deposit (PHP)" value={depAmt} set={setDepAmt}/>
    <Input label="Actual merchant fee (PHP)" value={feeAmt} set={setFeeAmt}/>
    <Btn disabled={c.busy||!activePolicy||!stmtRef.trim()||!depAmt.trim()||!pickedTenders.length} onClick={()=>{if(!activePolicy)return;const batchId=uid();c.run(()=>erp('merchant-settlement-prepare',{sourceId:batchId,batchId,channel:ch,expectedPolicyRevisionId:id(activePolicy.revisionId),tenderIds:pickedTenders.map(x=>id(x)),actualDepositCentavos:cents(depAmt.trim()),actualFeeCentavos:cents(feeAmt.trim()||'0'),depositDate:depDate.trim(),statementReference:stmtRef.trim(),discrepancyReason:null}));setPickedTenders([]);setDrawer('');}}>Submit batch for review</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='refund'} onClose={()=>setDrawer('')} title="Request historical clearing-first refund" subtitle="Select paid/fulfilled order (original channel enforced)" variant="drawer-right">
   <div className="form-stack">
    <label>Order to refund<select value={refSale} onChange={e=>setRefSale(e.target.value)}><option value="">Select branch order…</option>{(refundCandidates.data??[]).map(o=><option key={str(o.saleId)} value={str(o.saleId)}>Order #{str(o.saleId).slice(0,6).toUpperCase()} · {str(o.businessDate)} · {str(o.state)} · Refundable {money(o.refundableCentavos)}</option>)}</select></label>
    <Input label="Refund date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Refund amount (PHP)" value={refAmt} set={setRefAmt}/>
    {refundNeedsClearingRef&&<Input label="Original-channel refund reference" value={refExtRef} set={setRefExtRef}/>}
    {refundNeedsCashFunding&&<>
     <label>Cash funding source<select value={refFund} onChange={e=>setRefFund(e.target.value)}><option value="TreasuryCash">TreasuryCash</option><option value="CurrentDrawer">CurrentDrawer</option></select></label>
     <label>Cash funding account<select value={refFundAcc} onChange={e=>setRefFundAcc(e.target.value)}><option value="">Select cash/treasury account…</option>{cashFundingAccounts.map(a=><option key={str(a.accountId)} value={str(a.accountId)}>{str(a.code)}</option>)}</select></label>
    </>}
    <Input label="Refund reason" value={refReason} set={setRefReason}/>
    <Btn disabled={c.busy||!refSale||!refAmt.trim()||!refReason.trim()||!plannedRefund.length||(refundNeedsClearingRef&&!refExtRef.trim())||(refundNeedsCashFunding&&!refFundAcc)} onClick={()=>{const refundId=uid();const channelEvidence=plannedRefund.map(p=>({tenderId:id(p.tenderId),refundChannel:p.channel,externalReference:p.kind==='ManualClearing'?refExtRef.trim():null}));c.run(()=>erp('historical-refund-request',{sourceId:refundId,refundId,saleId:id(refSale),refundBusinessDate:depDate.trim(),requestedAmountCentavos:cents(refAmt.trim()),cashFundingSource:refundNeedsCashFunding?refFund:null,fundingAccountId:refundNeedsCashFunding?id(refFundAcc):null,fundingShiftId:null,channelEvidence,reason:refReason.trim()}));setDrawer('');}}>Submit refund request</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='discount'} onClose={()=>setDrawer('')} title="Publish discount rule" subtitle="Server-validated promotional or customer discount" variant="drawer-right">
   <div className="form-stack">
    <Input label="Discount code (e.g. HAPPY10)" value={discCode} set={setDiscCode}/>
    <Input label="Rule name" value={discName} set={setDiscName}/>
    <label>Discount kind<select value={discKind} onChange={e=>setDiscKind(e.target.value as 'Scheduled'|'Product'|'Customer'|'Quantity'|'Discretionary')}><option value="Scheduled">Scheduled promotion</option><option value="Product">Product discount</option><option value="Customer">Customer discount</option><option value="Quantity">Quantity discount</option><option value="Discretionary">Discretionary</option></select></label>
    <Input label="Percentage off (0-100)" value={discPct} set={setDiscPct}/>
    <Input label="Fixed amount off (PHP, optional)" value={discFixed} set={setDiscFixed}/>
    <Input label="Reason" value={discReason} set={setDiscReason}/>
    <Btn disabled={c.busy||!discCode.trim()||!discName.trim()||!discReason.trim()} onClick={()=>{const ruleId=uid();const bps=Math.round((Number(discPct)||0)*100);const fixed=cents(discFixed.trim()||'0');c.run(()=>erp('discount-rule',{sourceId:ruleId,ruleId,code:discCode.trim().toUpperCase(),name:discName.trim(),kind:discKind,percentageBps:bps,fixedCentavos:fixed,minQuantity:1,variantId:null,customerId:null,effectiveFrom:today,effectiveTo:null,priority:10,stackable:false,compatibilityGroup:null,requiresApproval:false,maxDiscountCentavos:null,enabled:true,reason:discReason.trim()}));setDrawer('');}}>Publish discount rule</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='adj'} onClose={()=>setDrawer('')} title="Request controlled AP/AR balance adjustment" subtitle="Non-control offset account validated server-side" variant="drawer-right">
   <div className="form-stack">
    <label>Open AP/AR document<select value={adjDoc} onChange={e=>setAdjDoc(e.target.value)}><option value="">Select open document…</option>{openArAp.map(d=><option key={str(d.documentId)} value={str(d.documentId)}>{str(d.kind)} · {str(d.reference)} · Bal {money(d.outstandingCentavos)}</option>)}</select></label>
    <label>Adjustment type<select value={adjKind} onChange={e=>setAdjKind(e.target.value)}><option value="BadDebtWriteOff">Bad debt write-off (AR · expense)</option><option value="SupplierCreditNote">Supplier credit note (AP)</option><option value="NegotiatedSettlement">Negotiated settlement</option><option value="BalanceCorrection">Balance correction</option></select></label>
    <label>Offset GL account<select value={adjOff} onChange={e=>setAdjOff(e.target.value)}><option value="">Select non-control account…</option>{offsetAccounts.map(a=><option key={str(a.accountId)} value={str(a.accountId)}>{str(a.code)} ({str(a.classification)})</option>)}</select></label>
    <Input label="Amount (PHP)" value={adjAmt} set={setAdjAmt}/>
    <Input label="Business date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Documented reason" value={adjReason} set={setAdjReason}/>
    <Btn disabled={c.busy||!adjDoc||!adjOff||!adjAmt.trim()||!adjReason.trim()} onClick={()=>{c.run(()=>erp('balance-adjustment-request',{adjustmentId:uid(),documentId:id(adjDoc),adjustmentKind:adjKind,offsetAccountId:id(adjOff),amountCentavos:cents(adjAmt.trim()),businessDate:depDate.trim(),reason:adjReason.trim()}));setDrawer('');}}>Submit adjustment request</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='alloc'} onClose={()=>setDrawer('')} title="Assisted oldest-first AP/AR allocation" subtitle="Allocates oldest open documents first; excess recorded as unapplied advance" variant="drawer-right">
   <div className="form-stack">
    <label>Ledger side<select value={allocKind} onChange={e=>setAllocKind(e.target.value as 'AR'|'AP')}><option value="AR">Customer collection (AR)</option><option value="AP">Supplier payment (AP)</option></select></label>
    <label>Party<select value={allocParty} onChange={e=>setAllocParty(e.target.value)}><option value="">Select customer/supplier…</option>{(parties.data??[]).filter(p=>allocKind==='AR'?p.customer===true:p.supplier===true).map(p=><option key={str(p.partyId)} value={str(p.partyId)}>{str(p.name)}</option>)}</select></label>
    <Input label="Total settlement amount (PHP)" value={allocAmt} set={setAllocAmt}/>
    <Input label="Receipt / voucher reference" value={allocRef} set={setAllocRef}/>
    <Input label="Business date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Reason" value={allocReason} set={setAllocReason}/>
    <Btn disabled={c.busy||!allocParty||!allocAmt.trim()||!allocRef.trim()||!allocReason.trim()} onClick={()=>{c.run(()=>erp('allocate-assisted',{partyId:id(allocParty),kind:allocKind,mode:'OldestFirst',totalAmountCentavos:cents(allocAmt.trim()),businessDate:depDate.trim(),reference:allocRef.trim(),reason:allocReason.trim(),manualLines:null,advanceId:null,cashAccountId:null,advanceAccountId:null}));setDrawer('');}}>Execute oldest-first allocation</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='terms'} onClose={()=>setDrawer('')} title="Publish party credit terms" subtitle="Per-party credit limits, payment days & overdue block" variant="drawer-right">
   <div className="form-stack">
    <label>Role<select value={termRole} onChange={e=>setTermRole(e.target.value as 'Customer'|'Supplier')}><option value="Customer">Customer</option><option value="Supplier">Supplier</option></select></label>
    <label>Party<select value={termParty} onChange={e=>setTermParty(e.target.value)}><option value="">Select party…</option>{(parties.data??[]).map(p=><option key={str(p.partyId)} value={str(p.partyId)}>{str(p.name)}</option>)}</select></label>
    <Input label="Credit limit (PHP)" value={termLimit} set={setTermLimit}/>
    <Input label="Payment term days" value={termDays} set={setTermDays}/>
    <Input label="Grace days" value={termGrace} set={setTermGrace}/>
    <label><input type="checkbox" checked={termBlock} onChange={e=>setTermBlock(e.target.checked)}/> Block new credit when past grace</label>
    <Btn disabled={c.busy||!termParty} onClick={()=>{const revisionId=uid();c.run(()=>erp('party-credit-terms',{sourceId:revisionId,revisionId,partyId:id(termParty),expectedRevisionId:null,role:termRole,creditLimitCentavos:cents(termLimit.trim()||'0'),paymentTermsDays:Number(termDays)||7,gracePeriodDays:Number(termGrace)||0,blockOnOverdue:termBlock,enabled:true,reason:'Updated via operator workspace'}));setDrawer('');}}>Publish credit terms</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='month'} onClose={()=>setDrawer('')} title="Monthly accounting period open / close" subtitle="Refuses close while any Open or Counted shift exists in the period" variant="drawer-right">
   <div className="form-stack">
    <h4>Open calendar-month period</h4>
    <Input label="Year" value={mYear} set={setMYear}/>
    <Input label="Month (1-12)" value={mMonth} set={setMMonth}/>
    <Btn disabled={c.busy} onClick={()=>{c.run(()=>erp('monthly-period-open',{periodId:uid(),year:Number(mYear),month:Number(mMonth)}));setDrawer('');}}>Open monthly period</Btn>
    <h4>Close open period</h4>
    <label>Open accounting period<select value={closePeriodId} onChange={e=>setClosePeriodId(e.target.value)}><option value="">Select open period…</option>{openPeriods.map(p=><option key={str(p.periodId)} value={str(p.periodId)}>{str(p.startDate)} to {str(p.endDate)} (v{str(p.version)})</option>)}</select></label>
    <Input label="Close reason" value={closeReason} set={setCloseReason}/>
    <Btn disabled={c.busy||!selectedPeriod||!closeReason.trim()} onClick={()=>{if(!selectedPeriod)return;c.run(()=>erp('monthly-period-close',{closeId:uid(),periodId:id(selectedPeriod.periodId),expectedPeriodVersion:version(selectedPeriod.version),reason:closeReason.trim(),requireAllShiftsClosed:true}));setDrawer('');}}>Close accounting month</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='table'} onClose={()=>setDrawer('')} title="Add / update cafe table" variant="drawer-right">
   <div className="form-stack">
    <Input label="Table label (e.g. T-01)" value={tblLabel} set={setTblLabel}/>
    <Input label="Seats" value={tblSeats} set={setTblSeats}/>
    <Btn disabled={c.busy||!tblLabel.trim()} onClick={()=>{c.run(()=>erp('cafe-table',{tableId:uid(),expectedVersion:null,label:tblLabel.trim(),seats:Number(tblSeats)||4,enabled:true}));setDrawer('');}}>Save table</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='xfer'} onClose={()=>setDrawer('')} title="Transfer table order" subtitle="Deadlock-safe transfer; refuses overwriting unrelated active reservations" variant="drawer-right">
   <div className="form-stack">
    <label>Origin occupied table<select value={xferFrom} onChange={e=>setXferFrom(e.target.value)}><option value="">Select occupied table…</option>{occupiedTables.map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · v{str(t.version)})</option>)}</select></label>
    <label>Destination available table<select value={xferTo} onChange={e=>setXferTo(e.target.value)}><option value="">Select available table…</option>{availableTables.map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · v{str(t.version)})</option>)}</select></label>
    <Input label="Transfer reason" value={xferReason} set={setXferReason}/>
    <Btn disabled={c.busy||!fromTblObj||!toTblObj||!xferReason.trim()} onClick={()=>{if(!fromTblObj||!toTblObj)return;c.run(()=>erp('cafe-table-transfer',{transferId:uid(),fromTableId:id(fromTblObj.tableId),expectedFromVersion:version(fromTblObj.version),toTableId:id(toTblObj.tableId),expectedToVersion:version(toTblObj.version),fromNextStatus:'AwaitingCleaning',reason:xferReason.trim()}));setDrawer('');}}>Transfer table</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='res'} onClose={()=>setDrawer('')} title="New cafe reservation" variant="drawer-right">
   <div className="form-stack">
    <Input label="Customer name" value={resName} set={setResName}/>
    <Input label="Contact info" value={resContact} set={setResContact}/>
    <Input label="Reserved date and time" type="datetime-local" value={resWhen} set={setResWhen}/>
    <Input label="Guest count" value={resGuests} set={setResGuests}/>
    <label>Assign table (optional)<select value={resTbl} onChange={e=>setResTbl(e.target.value)}><option value="">No table pre-assigned</option>{(tables.data??[]).filter(t=>t.enabled!==false).map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · {str(t.status)})</option>)}</select></label>
    <Btn disabled={c.busy||!resName.trim()||!resContact.trim()||!resWhen.trim()} onClick={()=>{const ts=resWhen.includes('Z')||resWhen.includes('+')?resWhen.trim():`${resWhen.trim()}:00+08:00`;c.run(()=>erp('cafe-reservation',{reservationId:uid(),customerName:resName.trim(),contactInfo:resContact.trim(),reservedFor:ts,guestCount:Number(resGuests)||2,tableId:resTbl?id(resTbl):null,bookingId:null,initialStatus:'Confirmed',notes:'Created via operator workspace'}));setDrawer('');}}>Create reservation</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='pricing'} onClose={()=>setDrawer('')} title="Publish scheduled price override" subtitle="Immutable price schedule (Channel > Branch > Company)" variant="drawer-right">
   <div className="form-stack">
    <label>Menu variant<select value={priceVar} onChange={e=>setPriceVar(e.target.value)}><option value="">Select menu item…</option>{(menu.data??[]).map(m=><option key={str(m.variantId)} value={str(m.variantId)}>{str(m.description)} · current {money(m.unitCentavos)}</option>)}</select></label>
    <label>Price scope<select value={priceScope} onChange={e=>setPriceScope(e.target.value as 'CompanyBase'|'BranchOverride'|'ChannelOverride')}><option value="CompanyBase">Company base price</option><option value="BranchOverride">Branch price override</option><option value="ChannelOverride">Sales channel override</option></select></label>
    <Input label="New unit price (PHP)" value={priceAmt} set={setPriceAmt}/>
    <Input label="Reason" value={priceReason} set={setPriceReason}/>
    <Btn disabled={c.busy||!priceVar||!priceAmt.trim()||!priceReason.trim()} onClick={()=>{const priceId=uid();c.run(()=>erp('price-schedule',{sourceId:priceId,priceId,variantId:id(priceVar),scope:priceScope,channel:priceScope==='ChannelOverride'?'DineIn':'All',unitCentavos:cents(priceAmt.trim()),effectiveFrom:today,effectiveTo:null,enabled:true,reason:priceReason.trim()}));setDrawer('');}}>Publish price schedule</Btn>
   </div>
  </Dialog>
 </>;
}


function SetupReadinessAndDrafts(c:Context){
 const readiness=useRead<Row>(c,'erp','setup-readiness','stock_read');
 const drafts=useRead<Row[]>(c,'erp',operational?'':'setup-drafts','stock_read');
 const [draftKey,setDraftKey]=useState('onboarding'),[step,setStep]=useState('step-1-branch'),[payload,setPayload]=useState('{"notes":""}');
 const existing=drafts.data?.find(d=>d.draftKey===draftKey);
 if(!qualification||!c.grant('erp','stock_read'))return null;
 const checks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
 return <Panel title={operational?'Branch readiness checklist':'Qualification readiness & engineering draft store'}><p>{operational?'Server-verified branch configuration readiness. Physical thermal printers, fiscal registration and production activation remain separate.':'Server-verified persisted branch configuration readiness and recoverable engineering setup drafts (qualification only; ordinary staff onboarding uses First-run setup). Physical thermal printers, fiscal registration and production activation remain separate.'}</p><Freshness q={readiness}/>{readiness.current&&readiness.data&&<><p role={readiness.data.configurationReady?'status':'alert'}>Core configuration ready: {str(readiness.data.configurationReady)}</p><Table rows={checks} cols={[['label','Check'],['ready','Ready'],['actualCount','Count'],['detail','Detail']]}/>{typeof readiness.data.limitation==='string'&&<p className="muted">{readiness.data.limitation}</p>}</>}
 {!operational&&<><h3>Engineering setup draft store (qualification only)</h3><Freshness q={drafts}/>{drafts.data?<Table rows={drafts.data} cols={[['draftKey','Draft'],['stepName','Step'],['version','Version'],['updatedAt','Saved']]} action={r=><button type="button" className="secondary" onClick={()=>{setDraftKey(str(r.draftKey));setStep(str(r.stepName));setPayload(str(r.payloadJson));}}>Resume draft</button>}/>:<Loading q={drafts}/>}
 {c.grant('erp','stock_setup')&&<div className="form-stack"><Input label="Draft key" value={draftKey} set={setDraftKey}/><Input label="Current setup step" value={step} set={setStep}/><label>Setup draft JSON<textarea aria-label="Setup draft JSON" value={payload} onChange={e=>setPayload(e.target.value)}/></label><Btn disabled={c.busy||!draftKey.trim()||!step.trim()||!payload.trim()} onClick={()=>c.run(()=>erp('setup-draft',{draftKey:draftKey.trim(),stepName:step.trim(),payloadJson:payload,expectedVersion:existing?version(existing.version):null}))}>Save setup draft</Btn></div>}</>}</Panel>;
}


export function Owner(c:Context){
 const regs=useRead<{qualificationTerminalId:string|null;registers:Row[]}>(c,'sales','register-admin','register.manage'),report=useRead<{closedShifts:Row[];stock:Row[];journals:Row[]}>(c,'sales','report','report.read',true),review=useRead<Row[]>(c,'sales','close-queue','close-review',true);
 const accounts=useRead<Row[]>(c,'erp','accounts','journal_read'),items=useRead<Row[]>(c,'erp','items','stock_read'),locations=useRead<Row[]>(c,'erp','locations','stock_read');
 const [registerLabel,setRegisterLabel]=useState(''),[editingRegister,setEditingRegister]=useState<Row|null>(null),[closedFrom,setClosedFrom]=useState(''),[closedThrough,setClosedThrough]=useState('');
 const [recipeVariant,setRecipeVariant]=useState(''),[recipeVersion,setRecipeVersion]=useState('');const bindings=useRead<Row[]>(c,'sales','recipe-bindings','recipe.manage'),recipeVersions=useRead<Row[]>(c,'erp',bindings.allowed?'recipes':'','catalog_read');
 const [movementChecking,setMovementChecking]=useState(false),[movementError,setMovementError]=useState('');const movementLock=useRef(false);
 const [why,setWhy]=useState(''),[selectedReviewShiftId,setSelectedReviewShiftId]=useState(''),[reviewReason,setReviewReason]=useState(''),[drawerReason,setDrawerReason]=useState(''),[movementAmount,setMovementAmount]=useState(''),[movementKind,setMovementKind]=useState('Drop'),[journal,setJournal]=useState('');
 const selectedReview=review.data?.find(r=>str(r.shiftId)===selectedReviewShiftId)??null;
 const financeCandidates=useRead<Row[]>(c,'erp','mixed-reversal-candidates','approve_finance',true);
 const financeCustody=financeCandidates.data!==undefined;
 const evidence=useRead<Row[]>(c,'sales','evidence-queue','evidence-resolve',true),drawerReview=useRead<Row[]>(c,'sales','drawer-review','approve-cash-operation',true),journalDetail=useRead<{header:Row;lines:Row[]}>(c,'erp',journal?'journals/'+journal:'','journal_read');
 async function verifyMovement(row:Row,action:'approve'|'cancel'){if(movementLock.current||c.busy)return;movementLock.current=true;setMovementChecking(true);setMovementError('');try{const snapshot=await read<Row[]>(c.branch,'sales','drawer-review');const latest=snapshot.find(x=>x.shiftId===row.shiftId);if(!latest||latest.shiftVersion!==row.shiftVersion||JSON.stringify(latest.pendingOperation)!==JSON.stringify(row.pendingOperation)){setMovementError('Drawer custody changed. Review the refreshed shift version and submit again. No approval or cancellation was sent.');c.refresh();return;}if(action==='approve'){if(movementKind==='Expense'&&!financeCustody)throw Error('Expense accounting unavailable. Refresh finance authority.');c.run(()=>sales('approve-cash-operation',{shiftId:id(row.shiftId),shiftVersion:version(row.shiftVersion),operationId:uid(),kind:movementKind,amountCentavos:cents(movementAmount),approvalId:uid(),reason:drawerReason.trim()}));}else{const pending=row.pendingOperation as Row;c.run(()=>sales('drawer-operation-cancel',{shiftId:id(row.shiftId),shiftVersion:version(row.shiftVersion),operationId:id(pending.operationId),reason:drawerReason.trim()}));}}catch(e){setMovementError(reason(e));c.onError(e);}finally{movementLock.current=false;setMovementChecking(false);}}
 const [ownerTab,setOwnerTab]=useState('overview');
 const readiness=useRead<Row>(c,'erp',qualification&&c.grant('erp','stock_read')?'setup-readiness':'','stock_read');
 const readinessChecks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
 const completedChecks=readinessChecks.filter(ch=>ch.ready===true).length;
 const incompleteChecks=readinessChecks.filter(ch=>ch.ready!==true);
 const approvalBadge=(review.data?.length??0)+(evidence.data?.length??0)+(drawerReview.data?.filter(r=>!!r.pendingOperation).length??0);
 const ownerTabs=[
  {id:'overview',label:'Business overview',content:<div className="operational-grid">
   <Panel title="Daily operations">
    <p className="muted">Jump straight into daily café service or review today&rsquo;s numbers.</p>
    <div className="rows">
     {c.grant('sales','shift.read')&&<div><div><strong>Point of Sale</strong><small className="muted">Take orders, collect payments &amp; run shifts</small></div><a className="secondary-link-btn" href="#/pos">Open</a></div>}
     {c.grant('sales','kitchen.read')&&<div><div><strong>Kitchen Board</strong><small className="muted">Track drink &amp; food preparation tickets</small></div><a className="secondary-link-btn" href="#/kitchen">Open</a></div>}
     {c.grant('erp','catalog_read')&&<div><div><strong>Menu &amp; Products</strong><small className="muted">Manage drinks, pastries, prices &amp; recipes</small></div><a className="secondary-link-btn" href="#/menu">Open</a></div>}
     {c.grant('erp','stock_read')&&<div><div><strong>Inventory &amp; Purchasing</strong><small className="muted">Stock levels, receiving &amp; suppliers</small></div><a className="secondary-link-btn" href="#/erp">Open</a></div>}
     {(c.grant('erp','journal_read')||c.grant('erp','finance_read'))&&<div><div><strong>Financial Reports</strong><small className="muted">Sales, cash reconciliation &amp; ledger exports</small></div><a className="secondary-link-btn" href="#/reports">Open</a></div>}
    </div>
   </Panel>
   <Panel title="Branch administration">
    <p className="muted">Approvals, staff access, and counter register setup.</p>
    <div className="rows">
     <div><div><strong>Pending approvals</strong><small className="muted">{approvalBadge>0?`${approvalBadge} ${approvalBadge===1?'item':'items'} waiting for manager review`:'All shift counts, payment evidence, and drawer movements are clear.'}</small></div><button type="button" className={approvalBadge>0?'primary compact-btn':'secondary compact-btn'} onClick={()=>setOwnerTab('approvals')}>{approvalBadge>0?`Review (${approvalBadge})`:'View queue'}</button></div>
     {c.grant('iam','admin')&&<div><div><strong>Staff &amp; roles</strong><small className="muted">Add named cashiers, baristas, and shift managers</small></div><a className="secondary-link-btn" href="#/admin">Manage</a></div>}
     {(c.grant('iam','admin')||c.grant('platform','device.pair'))&&<div><div><strong>Terminals &amp; pairing</strong><small className="muted">Issue 5-minute pairing codes for counter browsers</small></div><a className="secondary-link-btn" href="#/devices">Open</a></div>}
     <div><div><strong>Registers &amp; printers</strong><small className="muted">{regs.data?`${regs.data.registers.filter(r=>r.enabled===true).length} active counter ${regs.data.registers.filter(r=>r.enabled===true).length===1?'register':'registers'}`:'Configure cash drawers and thermal printers'}</small></div><button type="button" className="secondary compact-btn" onClick={()=>setOwnerTab('registers')}>Configure</button></div>
    </div>
   </Panel>
  </div>},
  {id:'approvals',label:'Approvals queue',badge:approvalBadge||undefined,content:<div className="operational-grid">{review.allowed&&<Panel title="Shift count review"><Freshness q={review}/>{review.data?review.data.length>0?<><p className="muted">Select a counted shift below to verify variance and record your approval reason before confirming.</p><Table rows={review.data.map(r=>({...r,shiftLabel:'Shift #'+str(r.shiftId).slice(0,6).toUpperCase()}))} cols={[['shiftLabel','Shift'],['expectedCentavos','Expected',true],['actualCentavos','Actual',true],['varianceCentavos','Variance',true]]} action={r=><button type="button" className={selectedReviewShiftId===str(r.shiftId)?'primary compact-btn':'secondary compact-btn'} onClick={()=>{setSelectedReviewShiftId(str(r.shiftId));setWhy('');}}>{selectedReviewShiftId===str(r.shiftId)?'Reviewing':'Review shift'}</button>}/>{selectedReview&&<div className="review-confirm-box" role="region" aria-label="Confirm shift variance approval"><h3>Selected shift variance review</h3><dl className="report-detail"><div><dt>Shift</dt><dd>Shift #{str(selectedReview.shiftId).slice(0,6).toUpperCase()}</dd></div><div><dt>Cashier</dt><dd>{typeof selectedReview.cashierName==='string'&&selectedReview.cashierName.trim()?selectedReview.cashierName:'Not projected in close queue'}</dd></div><div><dt>Register</dt><dd>{typeof selectedReview.registerLabel==='string'&&selectedReview.registerLabel.trim()?selectedReview.registerLabel:'Not projected in close queue'}</dd></div><div><dt>Expected cash</dt><dd>{money(selectedReview.expectedCentavos)}</dd></div><div><dt>Counted cash</dt><dd>{money(selectedReview.actualCentavos)}</dd></div><div><dt>Variance</dt><dd><strong>{money(selectedReview.varianceCentavos)}</strong></dd></div></dl><div className="form-stack"><Input label="Approval reason for this shift" value={why} set={setWhy}/><div className="action-row"><Btn disabled={c.busy||!why.trim()||!c.grant('sales','approve-close')} onClick={()=>{if(window.confirm(`Approve variance of ${money(selectedReview.varianceCentavos)} for shift ${str(selectedReview.shiftId).slice(0,8)}?`)){c.run(()=>sales('approve-close',{shiftId:id(selectedReview.shiftId),countVersion:version(selectedReview.countVersion),approvalId:uid(),reason:why.trim()}));setSelectedReviewShiftId('');setWhy('');}}}>Approve difference ({money(selectedReview.varianceCentavos)})</Btn><button type="button" className="secondary" onClick={()=>{setSelectedReviewShiftId('');setWhy('');}}>Cancel</button></div></div></div>}</>:<p className="muted">No counted shifts waiting for variance approval.</p>:<Loading q={review}/>}</Panel>}
   {evidence.allowed&&<Panel title="Payment evidence review">{evidence.data?evidence.data.length>0?<><div className="form-stack"><Input label="Evidence review reason" value={reviewReason} set={setReviewReason}/></div><Table rows={evidence.data} cols={[['channel','Channel'],['evidenceReference','Evidence'],['amountCentavos','Amount',true]]} action={r=><div className="action-row">{[true,false].map(confirm=><Btn key={String(confirm)} disabled={c.busy||!reviewReason.trim()} onClick={()=>{if(window.confirm(confirm?'Confirm only after independent verification of actual payment evidence?':'Reject only after verifying no payment or duplicate evidence?'))c.run(()=>sales('evidence-resolve',{saleId:id(r.saleId),saleVersion:version(r.saleVersion),tenderId:id(r.tenderId),confirm,reason:reviewReason.trim()}));}}>{confirm?'Confirm evidence':'Reject evidence'}</Btn>)}</div>}/></>:<p className="muted">No payment evidence waiting for review.</p>:<Loading q={evidence}/>}</Panel>}
   {drawerReview.allowed&&<Panel title="Drawer movement review"><Freshness q={drawerReview}/>{movementError&&<p role="alert">{movementError}</p>}{drawerReview.data?drawerReview.data.length>0?<><div className="form-stack"><label>Movement kind<select aria-label="Movement kind" value={movementKind} onChange={e=>setMovementKind(e.target.value)}>{[...['CashIn','CashOut','Drop'],...(financeCustody?['Expense']:[])].map(x=><option key={x} value={x}>{movementLabel(x)}</option>)}</select></label><Input label="Movement amount (PHP)" value={movementAmount} set={setMovementAmount}/><Input label="Movement review reason" value={drawerReason} set={setDrawerReason}/>{financeCustody?<p className="muted">Review the named cashier and shift version before approving the exact amount and reason.</p>:<p className="muted">Expense accounting unavailable; existing movement types are custody only.</p>}</div><Table rows={drawerReview.data} cols={[['cashierName','Cashier'],['shiftVersion','Version']]} action={r=>{const pending=r.pendingOperation as Row|null;return pending?<div className="form-stack"><p>{movementLabel(pending.kind)} · {money(pending.amountCentavos)} · {str(pending.reason)}</p><Btn disabled={c.busy||movementChecking||!drawerReason.trim()||!c.grant('sales','drawer-operation-cancel')} onClick={()=>{if(window.confirm('Cancel only after independently verifying no cash was moved?'))void verifyMovement(r,'cancel');}}>Cancel pending movement</Btn></div>:<Btn disabled={c.busy||movementChecking||!drawerReason.trim()||!movementAmount} onClick={()=>void verifyMovement(r,'approve')}>Approve movement</Btn>;}}/></>:<p className="muted">No active shifts with drawer movements to review.</p>:<Loading q={drawerReview}/>}</Panel>}
   {qualification&&<CashierExpenseRequests {...c}/>}
   {financeCustody&&<MixedRefundManager c={c} candidates={financeCandidates}/>}
   {!review.allowed&&!evidence.allowed&&!drawerReview.allowed&&!financeCustody&&!c.grant('erp','approve_finance')&&<Panel title="Approvals queue"><p className="muted">No pending owner or supervisor approvals authorized for this account.</p></Panel>}</div>},
  {id:'activity',label:'Closed shifts & trace',content:<div className="thermal-stack">{report.allowed&&<div className="operational-grid"><Panel title="Closed drawer reconciliation"><Freshness q={report}/><div className="form-stack form-grid-2"><Input label="Closed shifts from" type="date" value={closedFrom} set={setClosedFrom}/><Input label="Closed shifts through" type="date" value={closedThrough} set={setClosedThrough}/><div className="form-actions"><button type="button" className="secondary" onClick={()=>{setClosedFrom('');setClosedThrough('');}}>Clear closed shift dates</button></div></div>{closedFrom&&closedThrough&&closedFrom>closedThrough&&<p role="alert">Start date is after end date.</p>}{report.data?<Table tableIdentity="closed-shifts-table" rowIdentity={r=>'closed-shift-'+id(r.shiftId)} rows={report.data.closedShifts.filter(r=>(!closedFrom||typeof r.businessDate==='string'&&r.businessDate>=closedFrom)&&(!closedThrough||typeof r.businessDate==='string'&&r.businessDate<=closedThrough)).map(r=>({...r,varianceCentavos:typeof r.expectedCentavos==='number'&&typeof r.actualCentavos==='number'&&Number.isSafeInteger(r.actualCentavos-r.expectedCentavos)?r.actualCentavos-r.expectedCentavos:null}))} cols={[['businessDate','Business date'],['openingCentavos','Float',true],['expectedCentavos','Expected',true],['actualCentavos','Actual',true],['varianceCentavos','Variance',true],['approvedBy','Approval actor']]}/>:<Loading q={report}/>}</Panel><Panel title="Stock and journal trace">{report.data?<><Table displayCell={stockCells(items.data,['quantity','reserved','allocated'])} rows={report.data.stock.map(r=>({...r,itemName:items.data?.find(i=>i.itemId===r.itemId)?.name??'Item '+str(r.itemId).slice(0,8),locationName:locations.data?.find(i=>i.locationId===r.locationId)?.name??'Location '+str(r.locationId).slice(0,8)}))} cols={[['itemName','Item'],['locationName','Location'],['quantity','Physical on hand'],['reserved','Reserved'],['allocated','Allocated'],['valueCentavos','Value',true]]}/><Table rows={report.data.journals} cols={[['postingType','Posting'],['sourceId','Source'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]} action={c.grant('erp','journal_read')?r=><button type="button" className="secondary" onClick={()=>setJournal(id(r.journalId))}>View journal</button>:undefined}/>{journal&&<section aria-label="Journal detail"><h3>Journal detail</h3><button type="button" className="secondary" onClick={()=>setJournal('')}>Close journal detail</button>{journalDetail.data?<><p>{str(journalDetail.data.header.postingType)} · {str(journalDetail.data.header.businessDate)}</p><dl><dt>Source</dt><dd>{str(journalDetail.data.header.sourceId)}</dd><dt>Subject</dt><dd>{str(journalDetail.data.header.subjectId)}</dd><dt>Reversal of</dt><dd>{str(journalDetail.data.header.reversalOf)} {typeof journalDetail.data.header.reversalOf==='string'&&<button type="button" className="secondary" onClick={()=>setJournal(id(journalDetail.data?.header.reversalOf))}>View original journal</button>}</dd></dl><Table rows={journalDetail.data.lines.map(r=>({...r,accountLabel:accounts.data?.find(a=>a.accountId===r.accountId)?.code??'Account '+str(r.accountId).slice(0,8)}))} cols={[['accountLabel','Account'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]}/></>:<Loading q={journalDetail}/>}</section>}</>:<Loading q={report}/>}</Panel></div>}</div>},
  {id:'registers',label:'Registers & printers',content:<div className="thermal-stack"><div className="operational-grid">{regs.allowed&&<Panel title="Register configuration"><Freshness q={regs}/>{regs.data?<><p>{operational?'New registers receive a unique terminal identity. Pair a named operator in Device custody.':'Bound synthetic terminal: '+regs.data.qualificationTerminalId}</p><div className="form-stack"><Input label="Register label" value={registerLabel} set={setRegisterLabel}/>{editingRegister&&<p>Renaming {registerName(editingRegister)}. Active shifts prevent register configuration changes.</p>}<div className="action-row"><Btn disabled={c.busy||!registerLabel.trim()||registerLabel.trim().length>100} onClick={()=>c.run(()=>{if(editingRegister){const current=regs.data?.registers.find(r=>r.drawerId===editingRegister.drawerId);if(!current||current.label!==editingRegister.label||current.enabled!==editingRegister.enabled)throw Error('Register changed; reselect the current record.');return register(id(current.drawerId),id(current.terminalId),current.enabled===true,bounded(registerLabel,100));}return register(uid(),operational?uid():id(regs.data!.qualificationTerminalId),true,bounded(registerLabel,100));})}>{editingRegister?'Save register label':'Create register'}</Btn><button type="button" className="secondary" onClick={()=>{setEditingRegister(null);setRegisterLabel('');}}>New register</button></div></div><Table rows={regs.data.registers.map(r=>({...r,registerName:registerName(r),availability:r.enabled===true?'Enabled':'Disabled'}))} cols={operational?[['registerName','Register'],['terminalId','Terminal identity'],['availability','Status']]:[['registerName','Register'],['availability','Status']]} action={r=><div className="action-row"><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setEditingRegister(r);setRegisterLabel(typeof r.label==='string'?r.label:'');}}>Rename</button><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{if(window.confirm('Change register availability?'))c.run(()=>register(id(r.drawerId),id(r.terminalId),r.enabled!==true));}}>{r.enabled===true?'Disable':'Enable'}</button></div>}/></>:<Loading q={regs}/>}</Panel>}
   {bindings.allowed&&<Panel title="Menu recipe bindings"><Freshness q={bindings}/><p className="muted">Choose a published recipe revision or the supported packaged-stock binding.</p><div className="form-stack">{bindings.data?<Pick label="Menu variant" rows={bindings.data} field="variantId" display={r=>str(r.description)+(r.recipeVersionId?' · recipe-linked menu item':' · packaged menu item')} value={recipeVariant} set={v=>{setRecipeVariant(v);setRecipeVersion(str(bindings.data?.find(r=>r.variantId===v)?.recipeVersionId??''));}}/>:<Loading q={bindings}/>}<label>Recipe version<select aria-label="Recipe version" value={recipeVersion} onChange={e=>setRecipeVersion(e.target.value)}><option value="">Packaged menu item (no recipe)</option>{recipeVersions.data?.map(r=><option key={str(r.versionId)} value={str(r.versionId)}>{str(r.description)} · yield {str(r.yield)} · {str(r.versionId).slice(0,8)}</option>)}</select></label>{!recipeVersions.data&&<Loading q={recipeVersions}/>}<Btn disabled={c.busy||!recipeVariant||!bindings.data||!recipeVersions.data||!!recipeVersion&&!recipeVersions.data.some(r=>r.versionId===recipeVersion)} onClick={()=>c.run(()=>{const row=bindings.data?.find(r=>r.variantId===recipeVariant);if(!row)throw Error('Select current menu variant.');const revisionId=uid();return{module:'sales',path:'recipe-bindings/'+id(row.variantId),method:'PUT',body:{key:uid(),sourceId:revisionId,expectedRevisionId:id(row.revisionId),revisionId,recipeVersionId:recipeVersion?id(recipeVersion):null}};})}>Publish menu binding revision</Btn></div></Panel>}</div>{qualification&&<ShiftCloseThermalPanel branch={c.branch} effective={c.effective} terminalId={regs.data?.qualificationTerminalId??undefined} rev={c.rev} last={c.last} busy={c.busy} run={c.run} onError={c.onError}/>}</div>},
  ...(qualification&&c.grant('erp','finance_read')?[{id:'treasury',label:'Treasury & refunds',content:<div className="thermal-stack"><MerchantSettlementAndGovernancePanel {...c} section="treasury"/></div>}]:[]),
  ...(qualification&&c.grant('erp','finance_read')?[{id:'accounting',label:'Accounting & close',content:<div className="thermal-stack"><MerchantSettlementAndGovernancePanel {...c} section="accounting"/></div>}]:[]),
  ...(qualification&&(c.grant('sales','menu.read')||c.grant('sales','booking.read'))?[{id:'tables',label:'Tables & reservations',content:<div className="thermal-stack"><MerchantSettlementAndGovernancePanel {...c} section="tables"/></div>}]:[]),
  {id:'setup',label:'Policies & readiness',content:<div className="operational-grid">{qualification&&<><SetupReadinessAndDrafts {...c}/><BranchPoliciesPanel {...c}/><MerchantSettlementAndGovernancePanel {...c} section="policies"/></>}{(regs.allowed||bindings.allowed||report.allowed)&&<Panel title="Quick workspace shortcuts"><p>Prepare inventory, named terminal custody, and authoritative reports from the dedicated workspaces below.</p><div className="form-stack">{c.grant('erp','stock_read')&&<a href="#/erp">Inventory, receiving, recipes and menu setup</a>}{c.grant('platform','device.pair')&&<a href="#/devices">Named device custody and pairing</a>}{(c.grant('erp','journal_read')||c.grant('erp','finance_read'))&&<a href="#/reports">{qualification?'Financial reports (PDF, Excel, CSV)':'Financial reports'}</a>}</div></Panel>}</div>}
 ];
 return (
  <div className="owner-workspace">
   {qualification&&readiness.data&&readiness.data.configurationReady===false&&(
    <section className="setup-welcome-banner" role="region" aria-label="First-time café setup">
     <div className="setup-welcome-copy">
      <h2>Finish setting up your café ({completedChecks} of {readinessChecks.length} ready)</h2>
      <p>Complete {incompleteChecks.length} remaining {incompleteChecks.length===1?'step':'steps'} before opening daily service: {incompleteChecks.slice(0,3).map(ch=>str(ch.label)).join(', ')}{incompleteChecks.length>3?` and ${incompleteChecks.length-3} more`:''}.</p>
      {readinessChecks.length>0&&(
       <div className="setup-progress-track" aria-hidden="true">
        <div className="setup-progress-fill" style={{width:`${Math.round((completedChecks/readinessChecks.length)*100)}%`}}/>
       </div>
      )}
     </div>
     <div className="setup-welcome-actions">
      <a href="#/setup" className="primary-link-btn">Continue café setup</a>
      <a href="#/devices" className="secondary-link-btn">Terminals &amp; pairing</a>
     </div>
    </section>
   )}
   {report.data&&(
    <section className="owner-snapshot-strip" aria-label="Branch business summary">
     <div className="snapshot-stat"><span>Pending approvals</span><strong>{approvalBadge}</strong></div>
     <div className="snapshot-stat"><span>Closed shifts</span><strong>{report.data.closedShifts.length}</strong></div>
     <div className="snapshot-stat"><span>Stocked items</span><strong>{report.data.stock.length}</strong></div>
     <div className="snapshot-stat"><span>Posted journals</span><strong>{report.data.journals.length}</strong></div>
    </section>
   )}
   <WorkspaceTabs label="Overview and approval sections" idPrefix="owner" tabs={ownerTabs} activeId={ownerTab} onSelect={setOwnerTab}/>
  </div>
 );
}
