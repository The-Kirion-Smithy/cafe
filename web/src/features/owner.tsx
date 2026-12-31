import {PolicyReview} from './policy-review';
import {CustodyGovernance} from './custody-governance';
import {CreditPreparationEvidence} from './credit-preparation';
import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useOperationalRecovery} from '../operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {has,reason,ApiError,iam,request,change,withSessionLock,type Admin,type Effective} from '../iam';
import {read,execute,sales,erp,register,uid,id,version,cents,quantity,money,businessPath,type Operation,type Row,type Receipt} from '../qualification-api';
import {RecoveryReviews} from './recovery-reviews';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {InlineGuide} from '../ui/GuideDrawer';
import {Dialog} from '../ui/Dialog';
import {CheckCard} from '../ui/FormControls';
import {CurrencyBarChart,TrendBarChart} from '../ui/Charts';
import {humanActionName,humanPosting,humanStatus,shortCode} from '../ui/Humanize';
import { str, Panel, Pick, Table, Input, Btn, Loading, EmptyState, StatStrip, useRead, Freshness, movementLabel, CashierExpenseRequests, stockCells, registerName, bounded } from '../qualification-shared';
import type { Context } from '../qualification-shared';

function manilaDateOffset(daysAgo:number):string{
 const d=new Date(Date.now()-daysAgo*86400000);
 return new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila',year:'numeric',month:'2-digit',day:'2-digit'}).format(d);
}

function MixedRefundManager({c,candidates}:{c:Context;candidates:{data:Row[]|undefined;error:string;allowed:boolean}}){
 const [selected,setSelected]=useState(''),[why,setWhy]=useState(''),[references,setReferences]=useState<Record<string,string>>({}),[checked,setChecked]=useState(false),[err,setErr]=useState(''),[reviewing,setReviewing]=useState(false);const lock=useRef(false);
 const row=candidates.data?.find(r=>r.saleId===selected);
 const tenders=Array.isArray(row?.tenders)?row.tenders as Row[]:[];
 useEffect(()=>{setChecked(false);setReferences({});setWhy('');setErr('');},[selected,row?.saleVersion]);
 function label(r:Row){const list=Array.isArray(r.tenders)?r.tenders as Row[]:[];const total=list.reduce((sum,line)=>sum+(typeof line.amountCentavos==='number'&&Number.isSafeInteger(line.amountCentavos)?line.amountCentavos:0),0);return 'Order '+str(r.saleId).slice(0,8)+' · '+str(r.businessDate)+' · '+money(total);}
 async function approve(){if(!row||!checked||lock.current||c.busy)return;lock.current=true;setReviewing(true);setErr('');try{const now=await read<Row[]>(c.branch,'erp','mixed-reversal-candidates');const current=now.find(r=>r.saleId===row.saleId);if(!current||current.saleVersion!==row.saleVersion||JSON.stringify(current.tenders)!==JSON.stringify(row.tenders)){setChecked(false);setErr('Original tender or order version changed. Review the refreshed candidate before approving.');c.refresh();return;}c.run(()=>{const cashExchangeId=uid();const lines=tenders.map(line=>{const kind=str(line.kind),amountCentavos=version(line.amountCentavos);if(!amountCentavos||!['Cash','ManualClearing'].includes(kind))throw Error('Unsupported original tender');const externalReference=kind==='ManualClearing'?references[id(line.tenderId)]?.trim():null;if(kind==='ManualClearing'&&!externalReference)throw Error('Original-channel refund reference required for every clearing tender.');return{tenderId:id(line.tenderId),originalJournalId:id(line.originalJournalId),amountCentavos,evidenceId:uid(),cashExchangeId:kind==='Cash'?cashExchangeId:null,externalReference};});if(!lines.length||lines.length>100)throw Error('Missing original tenders');return erp('approve-mixed-reversal',{requesterId:id(row.requesterId),command:{sourceId:uid(),saleId:id(row.saleId),expectedSaleVersion:version(row.saleVersion),approvalId:uid(),lines,reason:why.trim(),businessDate:str(row.businessDate)}});});}catch(e){setErr(reason(e));}finally{lock.current=false;setReviewing(false);}}
 return <Panel title="Full pre-preparation reversal review"><p>All original confirmed tenders must be reversed to their original channels. No partial or post-preparation return, bank settlement or second cash payout is authorized.</p>{candidates.data?<div className="form-stack"><Pick label="Order eligible for reversal" rows={candidates.data} field="saleId" display={label} value={selected} set={setSelected}/>{row&&<><Table rows={tenders.map(t=>({...t,kindLabel:humanActionName(t.kind),journalCode:shortCode(t.originalJournalId)}))} cols={[['kindLabel','Original tender'],['amountCentavos','Amount',true],['journalCode','Journal ref']]}/>{tenders.filter(t=>t.kind==='ManualClearing').map(t=><label key={id(t.tenderId)}>Original-channel refund reference ({money(t.amountCentavos)})<input aria-label={'Refund reference '+str(t.tenderId).slice(0,8)} maxLength={128} value={references[id(t.tenderId)]??''} onChange={e=>setReferences(x=>({...x,[id(t.tenderId)]:e.target.value}))}/></label>)}<Input label="Full reversal reason" value={why} set={setWhy}/><label className={'verify-checkbox-card'+(checked?' checked':'')}><input type="checkbox" checked={checked} onChange={e=>setChecked(e.target.checked)}/> <span>Independently reviewed all exact original tenders and refund references; no external effects before durable intent.</span></label><Btn disabled={c.busy||reviewing||!checked||!why.trim()||!tenders.length||tenders.some(t=>t.kind==='ManualClearing'&&!references[id(t.tenderId)]?.trim())} onClick={()=>void approve()}>Approve full reversal</Btn>{err&&<p role="alert">{err}</p>}</>}</div>:<Loading q={candidates}/>}</Panel>;
}

export type OwnerFinanceSection='settlements'|'refunds'|'tmethods'|'accounting'|'tables'|'reservations'|'policies';

export function MerchantSettlementAndGovernancePanel(c:Context&{section:OwnerFinanceSection}){
 const isTreasury=c.section==='settlements'||c.section==='refunds'||c.section==='tmethods';
 const policies=useRead<Row[]>(c,'erp',c.section==='settlements'?'merchant-settlement-policies':'','finance_read',c.section==='settlements');
 const clearing=useRead<Row[]>(c,'erp',c.section==='settlements'?'merchant-clearing-queue?limit=50&offset=0':'','finance_read',c.section==='settlements');
 const batches=useRead<Row[]>(c,'erp',c.section==='settlements'?'merchant-settlement-batches?limit=50&offset=0':'','finance_read',c.section==='settlements');
 const refunds=useRead<Row[]>(c,'erp',c.section==='refunds'?'historical-refunds?limit=25&offset=0':'','finance_read',c.section==='refunds');
 const refundCandidates=useRead<Row[]>(c,'erp',c.section==='refunds'?'historical-refund-candidates?limit=50&offset=0':'','finance_read',false);
 const tMethods=useRead<Row[]>(c,'erp',c.section==='tmethods'?'treasury-methods?limit=50&offset=0':'','finance_read',false);
 const procPolicies=useRead<Row[]>(c,'erp',c.section==='policies'?'procurement-policies':'','procurement_read',false);
 const fiscal=useRead<Row>(c,'erp',c.section==='accounting'?'fiscal-compliance-status':'','finance_read',false);
 const stdAcc=useRead<Row>(c,'erp',c.section==='accounting'?'standard-accounting-profile':'','finance_read',false);
 const monthCloses=useRead<Row[]>(c,'erp',c.section==='accounting'?'monthly-period-closes?limit=24&offset=0':'','journal_read',false);
 const periods=useRead<Row[]>(c,'erp',c.section==='accounting'?'accounting-periods?limit=24&offset=0':'','journal_read',false);
 const adjustments=useRead<Row[]>(c,'erp',c.section==='accounting'?'balance-adjustments?limit=25&offset=0':'','finance_read',false);
 const advances=useRead<Row[]>(c,'erp',c.section==='accounting'?'party-advances?limit=25&offset=0':'','finance_read',false);
 const openDocs=useRead<Row[]>(c,'erp',c.section==='accounting'?'documents?limit=50&offset=0':'','finance_read',false);
 const accounts=useRead<Row[]>(c,'erp',isTreasury||c.section==='accounting'?'accounts?limit=50&offset=0':'','journal_read',false);
 const parties=useRead<Row[]>(c,'erp',c.section==='accounting'?'parties?limit=50&offset=0':'','party_read',false);
 const tables=useRead<Row[]>(c,'erp',c.section==='tables'||c.section==='reservations'?'cafe-tables?limit=50&offset=0':'','menu.read',false,'sales');
 const reservations=useRead<Row[]>(c,'erp',c.section==='reservations'?'cafe-reservations?limit=50&offset=0':'','booking.read',false,'sales');
 const now=new Date(),ym=`${now.getFullYear()}-${String(now.getMonth()+1).padStart(2,'0')}`,lastDay=new Date(now.getFullYear(),now.getMonth()+1,0).getDate(),today=`${ym}-${String(now.getDate()).padStart(2,'0')}`;
 const arObligations=useRead<Row[]>(c,'erp',qualification&&c.section==='accounting'?'party-obligations?kind=AR&asOf='+today+'&limit=50&offset=0':'','finance_read',false);
 const apObligations=useRead<Row[]>(c,'erp',qualification&&c.section==='accounting'?'party-obligations?kind=AP&asOf='+today+'&limit=50&offset=0':'','finance_read',false);
 const [decisionReason,setDecisionReason]=useState(''),[allowFeeVar,setAllowFeeVar]=useState(false);
 const [payFrom,setPayFrom]=useState(`${ym}-01`),[payThrough,setPayThrough]=useState(`${ym}-${String(lastDay).padStart(2,'0')}`);
 const [drawer,setDrawer]=useState<''|'batch'|'refund'|'tmethod'|'adj'|'alloc'|'apply-adv'|'terms'|'month'|'table'|'xfer'|'res'>('');
 const [accTab,setAccTab]=useState<'periods'|'adjustments'|'obligations'>('periods');
 const [advTarget,setAdvTarget]=useState<Row|null>(null),[advDocId,setAdvDocId]=useState(''),[advAmt,setAdvAmt]=useState('');
 const [ch,setCh]=useState('GCASH'),[stmtRef,setStmtRef]=useState(''),[depDate,setDepDate]=useState(today),[depAmt,setDepAmt]=useState(''),[feeAmt,setFeeAmt]=useState('0'),[pickedTenders,setPickedTenders]=useState<string[]>([]);
 const [refSale,setRefSale]=useState(''),[refAmt,setRefAmt]=useState(''),[refFund,setRefFund]=useState('TreasuryCash'),[refFundAcc,setRefFundAcc]=useState(''),[refExtRef,setRefExtRef]=useState(''),[refReason,setRefReason]=useState('');
 const [tmId,setTmId]=useState(''),[tmRev,setTmRev]=useState<string|null>(null),[tmCode,setTmCode]=useState(''),[tmName,setTmName]=useState(''),[tmAcc,setTmAcc]=useState(''),[tmReqRef,setTmReqRef]=useState(true),[tmEnabled,setTmEnabled]=useState(true);
 const [adjDoc,setAdjDoc]=useState(''),[adjKind,setAdjKind]=useState('BadDebtWriteOff'),[adjOff,setAdjOff]=useState(''),[adjAmt,setAdjAmt]=useState(''),[adjReason,setAdjReason]=useState('');
 const [allocParty,setAllocParty]=useState(''),[allocKind,setAllocKind]=useState<'AR'|'AP'>('AR'),[allocAmt,setAllocAmt]=useState(''),[allocRef,setAllocRef]=useState(''),[allocReason,setAllocReason]=useState('Oldest-first assisted allocation');
 const [termParty,setTermParty]=useState(''),[termRole,setTermRole]=useState<'Customer'|'Supplier'>('Customer');
 const termTarget=parties.data?.find(p=>p.partyId===termParty);
 const [mYear,setMYear]=useState(String(now.getFullYear())),[mMonth,setMMonth]=useState(String(now.getMonth()+1)),[closePeriodId,setClosePeriodId]=useState(''),[closeReason,setCloseReason]=useState('');
 const [tblLabel,setTblLabel]=useState(''),[tblSeats,setTblSeats]=useState('4');
 const [xferFrom,setXferFrom]=useState(''),[xferTo,setXferTo]=useState(''),[xferReason,setXferReason]=useState('Guests relocated to larger table');
 const [resName,setResName]=useState(''),[resContact,setResContact]=useState(''),[resWhen,setResWhen]=useState(`${today}T14:00`),[resGuests,setResGuests]=useState('2'),[resTbl,setResTbl]=useState('');
 const allocSuggestCents=(()=>{try{return allocAmt.trim()?cents(allocAmt.trim()):0;}catch{return 0;}})();
 const allocSuggestion=useRead<Row>(c,'erp',qualification&&drawer==='alloc'&&allocParty&&allocSuggestCents>0?'allocation-suggestion?partyId='+encodeURIComponent(allocParty)+'&kind='+allocKind+'&amountCentavos='+allocSuggestCents:'','finance_read',false);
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
  {c.section==='tmethods'&&c.grant('erp','finance_read')&&<Panel title="Treasury payment methods"><p className="muted">Configure cash and bank funding accounts used to settle suppliers and issue approved refunds.</p>
   <div className="action-row">
    {c.grant('erp','approve_finance')&&<Btn disabled={c.busy} onClick={()=>{setTmId('');setTmRev(null);setTmCode('');setTmName('');setTmAcc('');setTmReqRef(true);setTmEnabled(true);setDrawer('tmethod');}}>+ Add payment method</Btn>}
   </div>
   <Freshness q={tMethods}/>{tMethods.data?tMethods.data.length>0?<Table rows={tMethods.data.map(r=>({...r,reqRefLabel:r.requiresReference===true?'Required':'Optional',enabledLabel:r.enabled===true?'Active':'Disabled'}))} cols={[['code','Code'],['name','Method'],['fundingAccountCode','Funding account'],['reqRefLabel','Reference'],['enabledLabel','Status']]} action={c.grant('erp','approve_finance')?r=><button type="button" className="secondary compact-btn" onClick={()=>{setTmId(id(r.methodId));setTmRev(id(r.revisionId));setTmCode(str(r.code));setTmName(str(r.name));setTmAcc(id(r.fundingAccountId));setTmReqRef(r.requiresReference===true);setTmEnabled(r.enabled===true);setDrawer('tmethod');}}>Edit</button>:undefined}/>:<EmptyState title="No treasury methods yet" message="Add a cash or bank funding method to pay suppliers and refunds."/>:<Loading q={tMethods}/>}
  </Panel>}
  {c.section==='settlements'&&c.grant('erp','finance_read')&&<Panel title="Merchant settlement batches & clearing queue"><p className="muted">Match confirmed cashless payouts against bank deposits and approve settled batches.</p>
   <div className="action-row">
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('batch')}>+ Prepare settlement batch</Btn>}
   </div>
   <h3>Settlement batches &amp; review</h3><Freshness q={batches}/>{c.grant('erp','approve_finance')&&batches.data?.some(r=>r.state==='PendingReview'||r.state==='DiscrepancyReview')&&<div className="form-stack"><Input label="Manager decision reason" value={decisionReason} set={setDecisionReason}/><label className={'verify-checkbox-card'+(allowFeeVar?' checked':'')}><input type="checkbox" checked={allowFeeVar} onChange={e=>setAllowFeeVar(e.target.checked)}/> <span>Authorize balanced fee variance</span></label></div>}
   {batches.data?batches.data.length>0?<Table rows={batches.data.map(r=>({...r,stateLabel:humanStatus(r.state)}))} cols={[['channel','Channel'],['statementReference','Statement'],['depositDate','Deposit date'],['grossCentavos','Gross',true],['expectedNetCentavos','Expected net',true],['actualDepositCentavos','Actual deposit',true],['actualFeeCentavos','Actual fee',true],['varianceCentavos','Variance',true],['stateLabel','Status']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingReview'||r.state==='DiscrepancyReview'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('merchant-settlement-decide',{batchId:id(r.batchId),approve:true,allowFeeVariance:allowFeeVar,reason:decisionReason.trim()}),{title:'Approve & post settlement batch',critical:true,confirmTitle:`Approve settlement batch ${str(r.statementReference)}?`,confirmBody:`Net ${money(r.actualDepositCentavos)} (${str(r.channel)}) will post to the bank ledger.`,confirmLabel:'Approve & post',onSuccess:()=>setDecisionReason('')})}>Approve &amp; post</Btn><button type="button" className="secondary compact-btn" disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('merchant-settlement-decide',{batchId:id(r.batchId),approve:false,allowFeeVariance:false,reason:decisionReason.trim()}),{title:'Reject settlement batch',critical:true,confirmTitle:`Reject settlement batch ${str(r.statementReference)}?`,confirmBody:'Included tenders return to the unsettled clearing queue.',confirmLabel:'Reject batch',confirmTone:'danger',onSuccess:()=>setDecisionReason('')})}>Reject</button></div>:null:undefined}/>:<EmptyState title="No settlement batches" message="Prepare a settlement batch once cashless transactions are ready for bank deposit matching."/>:<Loading q={batches}/>}
   <h3>Unsettled clearing queue</h3><Freshness q={clearing}/>{clearing.data?clearing.data.length>0?<Table rows={clearing.data.map(r=>({...r,batchStateLabel:humanStatus(r.activeBatchState)}))} cols={[['channel','Channel'],['evidenceReference','Reference'],['businessDate','Sale date'],['expectedSettlementDate','Expected payout'],['grossCentavos','Gross',true],['expectedFeeCentavos','Expected fee',true],['expectedNetCentavos','Expected net',true],['batchStateLabel','Batch status']]}/>:<EmptyState title="Clearing queue is clear" message="All confirmed digital payments have been matched."/>:<Loading q={clearing}/>}
   <details className="details-disclosure"><summary>Channel settlement policies ({policies.data?.length??0})</summary><Freshness q={policies}/>{policies.data?<Table rows={policies.data} cols={[['channel','Channel'],['settlementDelayDays','Delay (days)'],['feeBasisPoints','Fee (bps)'],['fixedFeeCentavos','Fixed fee',true],['feeRoundingMode','Rounding'],['varianceToleranceCentavos','Tolerance',true],['enabled','Enabled']]}/>:<Loading q={policies}/>}</details>
  </Panel>}
  {c.section==='refunds'&&c.grant('erp','finance_read')&&<Panel title="Historical clearing-first refunds"><p className="muted">Request clearing-first refunds against completed orders and review pending refund approvals.</p>
   <div className="action-row">
    {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('refund')}>+ Request refund</Btn>}
   </div>
   <Freshness q={refunds}/>{c.grant('erp','approve_finance')&&refunds.data?.some(r=>r.state==='PendingApproval')&&<div className="form-stack"><Input label="Manager decision reason" value={decisionReason} set={setDecisionReason}/></div>}
   {refunds.data?refunds.data.length>0?<Table rows={refunds.data.map(r=>({...r,saleCode:shortCode(r.saleId),fundingLabel:humanActionName(r.cashFundingSource),stateLabel:humanStatus(r.state)}))} cols={[['saleCode','Order'],['refundBusinessDate','Refund date'],['requestedAmountCentavos','Total',true],['clearingAmountCentavos','Clearing',true],['cashAmountCentavos','Cash',true],['fundingLabel','Cash funding'],['stateLabel','Status']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingApproval'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('historical-refund-decide',{refundId:id(r.refundId),approve:true,reason:decisionReason.trim()}),{title:'Approve historical refund',critical:true,confirmTitle:`Approve refund of ${money(r.requestedAmountCentavos)}?`,confirmBody:'Posting this refund reduces recorded sales and adjusts clearing or cash.',confirmLabel:'Approve refund',onSuccess:()=>setDecisionReason('')})}>Approve refund</Btn><button type="button" className="secondary compact-btn" disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('historical-refund-decide',{refundId:id(r.refundId),approve:false,reason:decisionReason.trim()}),{title:'Reject historical refund',critical:true,confirmTitle:'Reject this refund request?',confirmBody:'No accounting entry will be posted.',confirmLabel:'Reject refund',confirmTone:'danger',onSuccess:()=>setDecisionReason('')})}>Reject</button></div>:null:undefined}/>:<EmptyState title="No historical refunds" message="Completed order refunds appear here for review."/>:<Loading q={refunds}/>}
  </Panel>}
  {c.section==='policies'&&c.grant('erp','procurement_read')&&<Panel title="Procurement & three-way match policies"><Freshness q={procPolicies}/>{procPolicies.data?<Table rows={procPolicies.data} cols={[['directPurchaseLimitCentavos','Direct purchase limit',true],['receivingQtyToleranceBps','Recv qty tol (bps)'],['receivingPriceToleranceBps','Recv price tol (bps)'],['threeWayMatchMode','Three-way mode'],['invoiceVarianceToleranceCentavos','Invoice tol',true],['enabled','Enabled'],['reason','Reason']]}/>:<Loading q={procPolicies}/>}</Panel>}
  {c.section==='accounting'&&c.grant('erp','finance_read')&&<Panel title="Accounting, monthly periods & payroll" subtitle="Manage chart of accounts, open/closed months, balance adjustments, party credit, and working-hour exports.">
   {fiscal.data&&<p className="muted"><strong>Accounting mode:</strong> {String(fiscal.data.accountingDisclaimer||'Internal management accounting only.')}</p>}
   <div className="action-row" style={{justifyContent:'space-between',alignItems:'center',marginBottom:'12px'}}>
    <div className="segmented-switch" role="group" aria-label="Accounting sections">
     <button type="button" className={accTab==='periods'?'active':''} aria-pressed={accTab==='periods'} onClick={()=>setAccTab('periods')}>Chart &amp; months</button>
     <button type="button" className={accTab==='adjustments'?'active':''} aria-pressed={accTab==='adjustments'} onClick={()=>setAccTab('adjustments')}>Adjustments &amp; advances</button>
     <button type="button" className={accTab==='obligations'?'active':''} aria-pressed={accTab==='obligations'} onClick={()=>setAccTab('obligations')}>Credit limits &amp; payroll</button>
    </div>
    <div className="action-row">
     <a className="secondary-link-btn" href="#/erp/payables">Bills &amp; payables →</a>
     <a className="secondary-link-btn" href="#/erp/disbursements">Disbursements →</a>
     <a className="secondary-link-btn" href="#/erp/receivables">Receivables →</a>
    </div>
   </div>
   {accTab==='periods'&&(
    <div className="thermal-stack">
     {stdAcc.data&&<div className="notice compact-notice" style={{marginBottom:0}}><div className="panel-head" style={{marginBottom:0,borderBottom:0,paddingBottom:0}}><div><strong>Standard café chart of accounts</strong><div className="muted" style={{fontSize:'13px'}}>{Number(stdAcc.data.activeAccountCount)>0?`${String(stdAcc.data.activeAccountCount)} active accounts · ${String(stdAcc.data.approvedPostingMapCount)} posting rules configured`:'Not initialized yet — provision before recording monetary stock receipts.'}</div></div><div className="action-row">{c.grant('erp','approve_finance')&&<Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('standard-accounting-provision',{setupId:uid(),reason:'Provision standard cafe chart and posting rules'}),{title:'Provision standard café accounts',critical:true,confirmTitle:'Initialize standard café chart of accounts?',confirmBody:'Creates the active chart of accounts and automated posting rules for stock, sales, and shifts.',confirmLabel:'Provision accounts'})}>Provision standard accounts</Btn>}{c.grant('erp','approve_finance')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setDrawer('month')}>Open / close month</button>}</div></div></div>}
     {c.grant('erp','journal_read')&&<><h3>Monthly accounting period closures</h3><Freshness q={monthCloses}/>{monthCloses.data?monthCloses.data.length>0?<Table rows={monthCloses.data} cols={[['periodMonth','Month'],['startDate','Start'],['endDate','End'],['journalCount','Journals'],['totalDebitCentavos','Debits',true],['openShiftCountAtClose','Open shifts'],['reason','Close reason']]}/>:<EmptyState title="No closed months yet" message="Close an accounting month once all shifts in that period are closed."/>:<Loading q={monthCloses}/>}</>}
    </div>
   )}
   {accTab==='adjustments'&&(
    <div className="thermal-stack">
     <div className="action-row">
      {c.grant('erp','settle_document')&&<Btn disabled={c.busy} onClick={()=>setDrawer('adj')}>Request balance adjustment</Btn>}
      {c.grant('erp','settle_document')&&<button type="button" className="secondary" disabled={c.busy} onClick={()=>setDrawer('alloc')}>Assisted AP/AR allocation</button>}
     </div>
     <h3>Controlled balance adjustments</h3><Freshness q={adjustments}/>{adjustments.data?adjustments.data.length>0?<>
      {c.grant('erp','approve_finance')&&adjustments.data.some(r=>r.state==='PendingApproval')&&<div className="form-stack"><Input label="Adjustment decision reason" value={decisionReason} set={setDecisionReason}/></div>}
      <Table rows={adjustments.data.map(r=>({...r,kindLabel:humanStatus(r.documentKind),adjLabel:humanStatus(r.adjustmentKind),stateLabel:humanStatus(r.state)}))} cols={[['kindLabel','Ledger'],['adjLabel','Adjustment'],['partyName','Party'],['amountCentavos','Amount',true],['businessDate','Date'],['requestReason','Reason'],['stateLabel','Status']]} action={c.grant('erp','approve_finance')?r=>r.state==='PendingApproval'?<div className="action-row"><Btn disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('balance-adjustment-decide',{adjustmentId:id(r.adjustmentId),expectedDocumentVersion:version(r.documentVersion??0),approve:true,reason:decisionReason.trim()}),{title:'Approve balance adjustment',critical:true,confirmTitle:`Approve ${money(r.amountCentavos)} adjustment for ${str(r.partyName)}?`,confirmBody:'Posting updates the open AP/AR document balance.',confirmLabel:'Approve adjustment',onSuccess:()=>setDecisionReason('')})}>Approve</Btn><button type="button" className="secondary compact-btn" disabled={c.busy||!decisionReason.trim()} onClick={()=>void c.run(()=>erp('balance-adjustment-decide',{adjustmentId:id(r.adjustmentId),expectedDocumentVersion:version(r.documentVersion??0),approve:false,reason:decisionReason.trim()}),{title:'Reject balance adjustment',critical:true,confirmTitle:'Reject this balance adjustment?',confirmBody:'No ledger adjustment will be posted.',confirmLabel:'Reject',confirmTone:'danger',onSuccess:()=>setDecisionReason('')})}>Reject</button></div>:null:undefined}/>
     </>:<EmptyState title="No balance adjustments" message="Customer write-offs and supplier credit adjustments appear here."/>:<Loading q={adjustments}/>}
     <h3>Customer &amp; supplier advances</h3><Freshness q={advances}/>{advances.data?advances.data.length>0?<Table rows={advances.data.map(r=>({...r,kindLabel:humanStatus(r.kind)}))} cols={[['kindLabel','Side'],['partyName','Party'],['reference','Ref'],['originalCentavos','Original',true],['remainingCentavos','Remaining',true],['businessDate','Date']]} action={c.grant('erp','settle_document')?r=>{const rem=typeof r.remainingCentavos==='number'?r.remainingCentavos:0;return rem>0?<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setAdvTarget(r);setAdvDocId('');setAdvAmt((rem/100).toFixed(2));setDrawer('apply-adv');}}>Apply to invoice</button>:null;}:undefined}/>:<EmptyState title="No unapplied advances" message="Overpayments and unapplied deposits appear here."/>:<Loading q={advances}/>}
    </div>
   )}
   {accTab==='obligations'&&(
    <div className="thermal-stack">
     <div className="action-row">
      {c.grant('erp','approve_finance')&&<Btn disabled={c.busy} onClick={()=>setDrawer('terms')}>Configure party credit terms</Btn>}
     </div>
     <h3>Party credit obligations &amp; overdue limits</h3>
     {(()=>{const obligations=[...(arObligations.data??[]),...(apObligations.data??[])];return (arObligations.data||apObligations.data)?obligations.length>0?<Table rows={obligations.map(r=>({...r,kindLabel:humanStatus(r.kind),creditStatus:r.blockedForNewCredit?'Credit blocked (past grace)':r.blockOnOverdue?'Active enforcement':'Advisory only'}))} cols={[['kindLabel','Side'],['partyName','Party'],['creditLimitCentavos','Limit',true],['totalOutstandingCentavos','Outstanding',true],['overdueCentavos','Overdue',true],['creditStatus','Standing']]}/>:<EmptyState title="No active party credit terms or balances" message="Parties with credit terms or open AP/AR balances appear here."/>:<Loading q={arObligations}/>;})()}
     <h3>Payroll working-hour export</h3>
     <p className="muted">Exports verified clock-in/out working hours for external payroll processing (not wage disbursement).</p>
     <div className="action-row export-bar"><Input label="From" type="date" value={payFrom} set={setPayFrom}/><Input label="Through" type="date" value={payThrough} set={setPayThrough}/><a className="secondary" download={`payroll-hours-${payFrom}-to-${payThrough}.csv`} href={`/api/v1${businessPath(c.branch,'erp','payroll-working-hours.csv')}?from=${encodeURIComponent(payFrom)}&through=${encodeURIComponent(payThrough)}`}>Download CSV</a><a className="secondary" download={`payroll-hours-${payFrom}-to-${payThrough}.xlsx`} href={`/api/v1${businessPath(c.branch,'erp','payroll-working-hours.xlsx')}?from=${encodeURIComponent(payFrom)}&through=${encodeURIComponent(payThrough)}`}>Download XLSX</a></div>
    </div>
   )}
  </Panel>}
  {c.section==='tables'&&c.grant('sales','menu.read')&&<Panel title="Floor tables">
   <div className="action-row">
    {c.grant('sales','booking-revise')&&<Btn disabled={c.busy} onClick={()=>setDrawer('table')}>+ Add / update table</Btn>}
    {c.grant('sales','confirm-cart')&&<button type="button" className="secondary" disabled={c.busy||!occupiedTables.length||!availableTables.length} onClick={()=>setDrawer('xfer')}>Transfer table order</button>}
   </div>
   <Freshness q={tables}/>{tables.data?tables.data.length>0?<Table rows={tables.data.map(r=>({...r,statusLabel:humanStatus(r.status),enabledLabel:r.enabled===true?'Active':'Disabled'}))} cols={[['label','Table'],['seats','Seats'],['statusLabel','Status'],['enabledLabel','Availability']]} action={c.grant('sales','confirm-cart')?r=><div className="action-row">{r.status!=='Available'&&<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>void c.run(()=>erp('cafe-table-status',{tableId:id(r.tableId),status:'Available',activeDraftId:null,expectedVersion:version(r.version)}),{title:`Mark ${str(r.label)} available`})}>Mark available</button>}</div>:undefined}/>:<EmptyState title="No dining tables configured" message="Add floor tables to track dine-in seating and table transfers."/>:<Loading q={tables}/>}
  </Panel>}
  {c.section==='reservations'&&c.grant('sales','booking.read')&&<Panel title="Dining room reservations">
   <div className="action-row">
    {c.grant('sales','booking-reserve')&&<Btn disabled={c.busy} onClick={()=>setDrawer('res')}>+ New reservation</Btn>}
   </div>
   <Freshness q={reservations}/>{reservations.data?reservations.data.length>0?<Table rows={reservations.data.map(r=>({...r,statusLabel:humanStatus(r.status)}))} cols={[['customerName','Customer'],['contactInfo','Contact'],['reservedFor','When'],['guestCount','Guests'],['tableLabel','Table'],['statusLabel','Status']]} action={c.grant('sales','booking-revise')?r=>r.status==='Pending'||r.status==='Confirmed'?<div className="action-row"><Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('cafe-reservation-update',{reservationId:id(r.reservationId),nextStatus:r.status==='Pending'?'Confirmed':'Seated',tableId:r.tableId??null,bookingId:r.bookingId??null,expectedVersion:version(r.version),notes:'Operator status update',cancellationReason:null}),{title:r.status==='Pending'?'Confirm reservation':'Seat reservation'})}>{r.status==='Pending'?'Confirm':'Seat'}</Btn><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>void c.run(()=>erp('cafe-reservation-update',{reservationId:id(r.reservationId),nextStatus:'Cancelled',tableId:r.tableId??null,bookingId:r.bookingId??null,expectedVersion:version(r.version),notes:null,cancellationReason:decisionReason.trim()||'Customer requested cancellation'}),{title:'Cancel reservation',critical:true,confirmTitle:`Cancel reservation for ${str(r.customerName)}?`,confirmBody:'Frees the assigned table for walk-in guests.',confirmLabel:'Cancel reservation',confirmTone:'danger'})}>Cancel</button></div>:null:undefined}/>:<EmptyState title="No active reservations" message="Create a reservation when a customer books a table in advance."/>:<Loading q={reservations}/>}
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
    <Btn disabled={c.busy||!activePolicy||!stmtRef.trim()||!depAmt.trim()||!pickedTenders.length} onClick={()=>{if(!activePolicy)return;const batchId=uid();void c.run(()=>erp('merchant-settlement-prepare',{sourceId:batchId,batchId,channel:ch,expectedPolicyRevisionId:id(activePolicy.revisionId),tenderIds:pickedTenders.map(x=>id(x)),actualDepositCentavos:cents(depAmt.trim()),actualFeeCentavos:cents(feeAmt.trim()||'0'),depositDate:depDate.trim(),statementReference:stmtRef.trim(),discrepancyReason:null}),{title:'Submit merchant settlement batch',onSuccess:()=>{setPickedTenders([]);setStmtRef('');setDrawer('');}});}}>Submit batch for review</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='refund'} onClose={()=>setDrawer('')} title="Request historical clearing-first refund" subtitle="Select paid/fulfilled order (original channel enforced)" variant="drawer-right">
   <div className="form-stack">
    <label>Order to refund<select value={refSale} onChange={e=>setRefSale(e.target.value)}><option value="">Select branch order…</option>{(refundCandidates.data??[]).map(o=><option key={str(o.saleId)} value={str(o.saleId)}>Order #{str(o.saleId).slice(0,6).toUpperCase()} · {str(o.businessDate)} · {str(o.state)} · Refundable {money(o.refundableCentavos)}</option>)}</select></label>
    <Input label="Refund date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Refund amount (PHP)" value={refAmt} set={setRefAmt}/>
    {refundNeedsClearingRef&&<Input label="Original-channel refund reference" value={refExtRef} set={setRefExtRef}/>}
    {refundNeedsCashFunding&&<>
     <label>Cash funding source<select value={refFund} onChange={e=>setRefFund(e.target.value)}><option value="TreasuryCash">Treasury cash</option><option value="CurrentDrawer">Current counter drawer</option></select></label>
     <label>Cash funding account<select value={refFundAcc} onChange={e=>setRefFundAcc(e.target.value)}><option value="">Select cash/treasury account…</option>{cashFundingAccounts.map(a=><option key={str(a.accountId)} value={str(a.accountId)}>{str(a.code)}</option>)}</select></label>
    </>}
    <Input label="Refund reason" value={refReason} set={setRefReason}/>
    <Btn disabled={c.busy||!refSale||!refAmt.trim()||!refReason.trim()||!plannedRefund.length||(refundNeedsClearingRef&&!refExtRef.trim())||(refundNeedsCashFunding&&!refFundAcc)} onClick={()=>{const refundId=uid();const channelEvidence=plannedRefund.map(p=>({tenderId:id(p.tenderId),refundChannel:p.channel,externalReference:p.kind==='ManualClearing'?refExtRef.trim():null}));void c.run(()=>erp('historical-refund-request',{sourceId:refundId,refundId,saleId:id(refSale),refundBusinessDate:depDate.trim(),requestedAmountCentavos:cents(refAmt.trim()),cashFundingSource:refundNeedsCashFunding?refFund:null,fundingAccountId:refundNeedsCashFunding?id(refFundAcc):null,fundingShiftId:null,channelEvidence,reason:refReason.trim()}),{title:'Submit historical refund request',onSuccess:()=>{setRefAmt('');setRefExtRef('');setRefReason('');setDrawer('');}});}}>Submit refund request</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='tmethod'} onClose={()=>setDrawer('')} title={tmId?'Edit treasury payment method':'Add treasury payment method'} subtitle="Link a disbursement or refund method to a branch cash/bank account" variant="drawer-right">
   <div className="form-stack">
    <Input label="Method code" value={tmCode} set={setTmCode} placeholder="e.g. PETTY, BPI"/>
    <Input label="Method name" value={tmName} set={setTmName} placeholder="e.g. Petty Cash Drawer"/>
    {accounts.data?<Pick label="Funding account" rows={(accounts.data??[]).filter(a=>a.active===true)} field="accountId" display={r=>str(r.code)+' · '+str(r.classification)} value={tmAcc} set={setTmAcc}/>:<Input label="Funding account ID" value={tmAcc} set={setTmAcc}/>}
    <CheckCard label="Require payment reference" checked={tmReqRef} onChange={setTmReqRef}/>
    <CheckCard label="Method enabled" checked={tmEnabled} onChange={setTmEnabled}/>
    <Btn disabled={c.busy||!tmCode.trim()||!tmName.trim()||!tmAcc} onClick={()=>void c.run(()=>erp('treasury-method',{revisionId:uid(),methodId:tmId?id(tmId):uid(),expectedRevisionId:tmRev,code:tmCode.trim(),name:tmName.trim(),fundingAccountId:id(tmAcc),requiresReference:tmReqRef,enabled:tmEnabled}),{title:tmId?'Update treasury payment method':'Create treasury payment method',onSuccess:()=>setDrawer('')})}>Publish treasury method</Btn>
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
    <Btn disabled={c.busy||!adjDoc||!adjOff||!adjAmt.trim()||!adjReason.trim()} onClick={()=>void c.run(()=>erp('balance-adjustment-request',{adjustmentId:uid(),documentId:id(adjDoc),adjustmentKind:adjKind,offsetAccountId:id(adjOff),amountCentavos:cents(adjAmt.trim()),businessDate:depDate.trim(),reason:adjReason.trim()}),{title:'Request balance adjustment',onSuccess:()=>{setAdjAmt('');setAdjReason('');setDrawer('');}})}>Submit adjustment request</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='alloc'} onClose={()=>setDrawer('')} title="Assisted oldest-first AP/AR allocation" subtitle="Allocates oldest open documents first; excess recorded as unapplied advance" variant="drawer-right">
   <div className="form-stack">
    <label>Ledger side<select value={allocKind} onChange={e=>setAllocKind(e.target.value as 'AR'|'AP')}><option value="AR">Customer collection (AR)</option><option value="AP">Supplier payment (AP)</option></select></label>
    <label>Party<select value={allocParty} onChange={e=>setAllocParty(e.target.value)}><option value="">Select customer/supplier…</option>{(parties.data??[]).filter(p=>allocKind==='AR'?p.customer===true:p.supplier===true).map(p=><option key={str(p.partyId)} value={str(p.partyId)}>{str(p.name)}</option>)}</select></label>
    <Input label="Total settlement amount (PHP)" value={allocAmt} set={setAllocAmt}/>
    {allocSuggestion.data&&(()=>{
     const lines=Array.isArray(allocSuggestion.data.lines)?allocSuggestion.data.lines as Row[]:[];
     return (
      <div className="notice" style={{fontSize:'13px'}}>
       <strong>Suggested oldest-first match</strong>
       <div>Allocated: {money(allocSuggestion.data.suggestedAllocatedCentavos)} · Unapplied excess: {money(allocSuggestion.data.unappliedExcessCentavos)}</div>
       {lines.length>0&&<Table rows={lines.map(l=>({...l,docRef:shortCode(l.documentId)}))} cols={[['docRef','Document'],['effectiveDueDate','Due date'],['outstandingCentavos','Open balance',true],['suggestedAmountCentavos','Suggested apply',true]]}/>}
      </div>
     );
    })()}
    <Input label="Receipt / voucher reference" value={allocRef} set={setAllocRef}/>
    <Input label="Business date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
    <Input label="Reason" value={allocReason} set={setAllocReason}/>
    <Btn disabled={c.busy||!allocParty||!allocAmt.trim()||!allocRef.trim()||!allocReason.trim()} onClick={()=>void c.run(()=>erp('allocate-assisted',{sourceId:uid(),partyId:id(allocParty),kind:allocKind,mode:'OldestFirst',paymentAmountCentavos:cents(allocAmt.trim()),actualPaidDate:depDate.trim(),reference:allocRef.trim(),reason:allocReason.trim(),manualLines:null,advanceId:null,settlementAccountId:null,advanceAccountId:null}),{title:`Allocate ${allocKind} settlement`,onSuccess:()=>{setAllocAmt('');setAllocRef('');setDrawer('');}})}>Execute oldest-first allocation</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='apply-adv'} onClose={()=>setDrawer('')} title="Apply unapplied advance to open document" subtitle="Applies customer/supplier advance balance against an open document" variant="drawer-right">
   {advTarget&&(()=>{
    const matchingDocs=openArAp.filter(d=>d.kind===advTarget.kind&&d.partyId===advTarget.partyId);
    const chosenDoc=matchingDocs.find(d=>str(d.documentId)===advDocId);
    const applyId=uid();
    return (
     <div className="form-stack">
      <p><strong>{str(advTarget.partyName)}</strong> · Remaining advance: <strong>{money(advTarget.remainingCentavos)}</strong> ({str(advTarget.reference)})</p>
      <label>Target open {str(advTarget.kind)} document<select value={advDocId} onChange={e=>setAdvDocId(e.target.value)}><option value="">Select open document…</option>{matchingDocs.map(d=><option key={str(d.documentId)} value={str(d.documentId)}>{str(d.reference)} · Open {money(d.outstandingCentavos)}</option>)}</select></label>
      <Input label="Amount to apply (PHP)" value={advAmt} set={setAdvAmt}/>
      <Input label="Business date (YYYY-MM-DD)" value={depDate} set={setDepDate}/>
      <Btn disabled={c.busy||!chosenDoc||!advAmt.trim()} onClick={()=>{if(!chosenDoc)return;void c.run(()=>erp('apply-advance',{sourceId:applyId,applicationId:applyId,advanceId:id(advTarget.advanceId),expectedAdvanceVersion:version(advTarget.version),documentId:id(chosenDoc.documentId),expectedDocumentVersion:version(chosenDoc.version),amountCentavos:cents(advAmt.trim()),businessDate:depDate.trim()}),{title:'Apply advance to document',onSuccess:()=>{setAdvTarget(null);setAdvDocId('');setAdvAmt('');setDrawer('');}});}}>Apply advance</Btn>
     </div>
    );
   })()}
  </Dialog>

  <Dialog open={drawer==='terms'} onClose={()=>setDrawer('')} title="Publish party credit terms" subtitle="Per-party credit limits, payment days & overdue block" variant="drawer-right">
   <div className="form-stack">
    <label>Role<select aria-label="Credit terms role" value={termRole} onChange={e=>setTermRole(e.target.value as 'Customer'|'Supplier')}><option value="Customer">Customer</option><option value="Supplier">Supplier</option></select></label>
    <label>Party<select aria-label="Credit terms party" value={termParty} onChange={e=>setTermParty(e.target.value)}><option value="">Select party…</option>{(parties.data??[]).map(p=><option key={str(p.partyId)} value={str(p.partyId)}>{str(p.name)}</option>)}</select></label>
    {drawer==='terms'&&termTarget&&parties.current&&!parties.error&&<TermsRead key={JSON.stringify([c.sessionReadIdentity,termParty,termRole])} c={c} party={termTarget} role={termRole} done={()=>setDrawer('')}/>}
   </div>
  </Dialog>

  <Dialog open={drawer==='month'} onClose={()=>setDrawer('')} title="Monthly accounting period open / close" subtitle="Refuses close while any Open or Counted shift exists in the period" variant="drawer-right">
   <div className="form-stack">
    <h4>Open calendar-month period</h4>
    <Input label="Year" value={mYear} set={setMYear}/>
    <Input label="Month (1-12)" value={mMonth} set={setMMonth}/>
    <Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('monthly-period-open',{periodId:uid(),year:Number(mYear),month:Number(mMonth)}),{title:`Open accounting month ${mYear}-${String(Number(mMonth)).padStart(2,'0')}`,onSuccess:()=>setDrawer('')})}>Open monthly period</Btn>
    <h4>Close open period</h4>
    <label>Open accounting period<select value={closePeriodId} onChange={e=>setClosePeriodId(e.target.value)}><option value="">Select open period…</option>{openPeriods.map(p=><option key={str(p.periodId)} value={str(p.periodId)}>{str(p.startDate)} to {str(p.endDate)} (v{str(p.version)})</option>)}</select></label>
    <Input label="Close reason" value={closeReason} set={setCloseReason}/>
    <Btn disabled={c.busy||!selectedPeriod||!closeReason.trim()} onClick={()=>{if(!selectedPeriod)return;void c.run(()=>erp('monthly-period-close',{closeId:uid(),periodId:id(selectedPeriod.periodId),expectedPeriodVersion:version(selectedPeriod.version),reason:closeReason.trim(),requireAllShiftsClosed:true}),{title:'Close accounting month',critical:true,confirmTitle:`Close accounting month ${str(selectedPeriod.startDate)} to ${str(selectedPeriod.endDate)}?`,confirmBody:'Closing locks the period against backdated entries. All shifts in the month must already be closed.',confirmLabel:'Close accounting month',confirmTone:'danger',onSuccess:()=>{setCloseReason('');setDrawer('');}});}}>Close accounting month</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='table'} onClose={()=>setDrawer('')} title="Add / update cafe table" variant="drawer-right">
   <div className="form-stack">
    <Input label="Table label (e.g. T-01)" value={tblLabel} set={setTblLabel}/>
    <Input label="Seats" value={tblSeats} set={setTblSeats}/>
    <Btn disabled={c.busy||!tblLabel.trim()} onClick={()=>void c.run(()=>erp('cafe-table',{tableId:uid(),expectedVersion:null,label:tblLabel.trim(),seats:Number(tblSeats)||4,enabled:true}),{title:`Save table ${tblLabel.trim()}`,onSuccess:()=>{setTblLabel('');setDrawer('');}})}>Save table</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='xfer'} onClose={()=>setDrawer('')} title="Transfer table order" subtitle="Deadlock-safe transfer; refuses overwriting unrelated active reservations" variant="drawer-right">
   <div className="form-stack">
    <label>Origin occupied table<select value={xferFrom} onChange={e=>setXferFrom(e.target.value)}><option value="">Select occupied table…</option>{occupiedTables.map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · v{str(t.version)})</option>)}</select></label>
    <label>Destination available table<select value={xferTo} onChange={e=>setXferTo(e.target.value)}><option value="">Select available table…</option>{availableTables.map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · v{str(t.version)})</option>)}</select></label>
    <Input label="Transfer reason" value={xferReason} set={setXferReason}/>
    <Btn disabled={c.busy||!fromTblObj||!toTblObj||!xferReason.trim()} onClick={()=>{if(!fromTblObj||!toTblObj)return;void c.run(()=>erp('cafe-table-transfer',{transferId:uid(),fromTableId:id(fromTblObj.tableId),expectedFromVersion:version(fromTblObj.version),toTableId:id(toTblObj.tableId),expectedToVersion:version(toTblObj.version),fromNextStatus:'AwaitingCleaning',reason:xferReason.trim()}),{title:`Transfer table ${str(fromTblObj.label)} to ${str(toTblObj.label)}`,onSuccess:()=>setDrawer('')});}}>Transfer table</Btn>
   </div>
  </Dialog>

  <Dialog open={drawer==='res'} onClose={()=>setDrawer('')} title="New cafe reservation" variant="drawer-right">
   <div className="form-stack">
    <Input label="Customer name" value={resName} set={setResName}/>
    <Input label="Contact info" value={resContact} set={setResContact}/>
    <Input label="Reserved date and time" type="datetime-local" value={resWhen} set={setResWhen}/>
    <Input label="Guest count" value={resGuests} set={setResGuests}/>
    <label>Assign table (optional)<select value={resTbl} onChange={e=>setResTbl(e.target.value)}><option value="">No table pre-assigned</option>{(tables.data??[]).filter(t=>t.enabled!==false).map(t=><option key={str(t.tableId)} value={str(t.tableId)}>{str(t.label)} ({str(t.seats)} seats · {str(t.status)})</option>)}</select></label>
    <Btn disabled={c.busy||!resName.trim()||!resContact.trim()||!resWhen.trim()} onClick={()=>{const ts=resWhen.includes('Z')||resWhen.includes('+')?resWhen.trim():`${resWhen.trim()}:00+08:00`;void c.run(()=>erp('cafe-reservation',{reservationId:uid(),customerName:resName.trim(),contactInfo:resContact.trim(),reservedFor:ts,guestCount:Number(resGuests)||2,tableId:resTbl?id(resTbl):null,bookingId:null,initialStatus:'Confirmed',notes:'Created via operator workspace'}),{title:`Create reservation for ${resName.trim()}`,onSuccess:()=>{setResName('');setResContact('');setDrawer('');}});}}>Create reservation</Btn>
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
 const [registerLabel,setRegisterLabel]=useState(''),[editingRegister,setEditingRegister]=useState<Row|null>(null),[registerDrawer,setRegisterDrawer]=useState(false),[closedFrom,setClosedFrom]=useState(''),[closedThrough,setClosedThrough]=useState(''),[overviewPeriod,setOverviewPeriod]=useState<'7d'|'30d'|'all'>('30d');
 const [movementChecking,setMovementChecking]=useState(false),[movementError,setMovementError]=useState('');const movementLock=useRef(false);
 const [why,setWhy]=useState(''),[reviewReason,setReviewReason]=useState(''),[drawerReason,setDrawerReason]=useState(''),[movementAmount,setMovementAmount]=useState(''),[movementKind,setMovementKind]=useState('Drop'),[journal,setJournal]=useState('');
 const [inboxFilter,setInboxFilter]=useState<'all'|'shifts'|'voids'|'evidence'|'drawer-ops'|'expenses'|'reversals'>('all');
 const [inboxItem,setInboxItem]=useState<{kind:'shift'|'void'|'evidence'|'drawer-cancel'|'drawer-new'|'expense';row:Row}|null>(null);
 const financeCandidates=useRead<Row[]>(c,'erp','mixed-reversal-candidates','approve_finance',true);
 const canApproveFinance=c.grant('erp','approve_finance');
 const financeCustody=canApproveFinance||financeCandidates.data!==undefined;
 const evidence=useRead<Row[]>(c,'sales','evidence-queue','evidence-resolve',true),voidCandidates=useRead<Row[]>(c,'sales','void-candidates','approve_void',true),drawerReview=useRead<Row[]>(c,'sales','drawer-review','approve-cash-operation',true),journalDetail=useRead<{header:Row;lines:Row[]}>(c,'erp',journal?'journals/'+journal:'','journal_read');
 const pendingExpensesQ=useRead<Row[]>(c,'erp',qualification?'expense-requests?limit=50&offset=0':'','approve-cash-operation',true,'sales');
 const pendingExpenses=(pendingExpensesQ.data??[]).filter(r=>['Pending','ApprovalStale'].includes(str(r.state)));
 const discrepancyPolicies=useRead<Row[]>(c,'erp',qualification?'discrepancy-policies':'','approve-close',false,'sales');
 const discrepancyInvestigations=useRead<Row[]>(c,'erp',qualification?'discrepancy-investigations?limit=30&offset=0':'','approve-close',false,'sales');
 const closingDailyExpenses=useRead<Row[]>(c,'erp',qualification?'closing-daily-expenses':'','approve-close',false,'sales');
 async function verifyMovement(row:Row,action:'approve'|'cancel'){if(movementLock.current||c.busy)return;movementLock.current=true;setMovementChecking(true);setMovementError('');try{const snapshot=await read<Row[]>(c.branch,'sales','drawer-review');const latest=snapshot.find(x=>x.shiftId===row.shiftId);if(!latest||latest.shiftVersion!==row.shiftVersion||JSON.stringify(latest.pendingOperation)!==JSON.stringify(row.pendingOperation)){setMovementError('Drawer custody changed. Review the refreshed shift version and submit again. No approval or cancellation was sent.');c.refresh();return;}if(action==='approve'){if(movementKind==='Expense'&&!financeCustody)throw Error('Expense accounting unavailable. Refresh finance authority.');void c.run(()=>sales('approve-cash-operation',{shiftId:id(row.shiftId),shiftVersion:version(row.shiftVersion),operationId:uid(),kind:movementKind,amountCentavos:cents(movementAmount),approvalId:uid(),reason:drawerReason.trim()}),{title:'Approve drawer movement',critical:true,confirmTitle:`Approve ${movementLabel(movementKind)} of ${movementAmount} PHP?`,confirmBody:`Applies to ${str(row.cashierName)}'s open drawer.`,confirmLabel:'Approve movement',onSuccess:()=>{setMovementAmount('');setDrawerReason('');}});}else{const pending=row.pendingOperation as Row;void c.run(()=>sales('drawer-operation-cancel',{shiftId:id(row.shiftId),shiftVersion:version(row.shiftVersion),operationId:id(pending.operationId),reason:drawerReason.trim()}),{title:'Cancel pending drawer movement',critical:true,confirmTitle:'Cancel pending drawer movement?',confirmBody:'Cancel only after independently verifying no cash was moved.',confirmLabel:'Cancel movement',confirmTone:'danger',onSuccess:()=>setDrawerReason('')});}}catch(e){setMovementError(reason(e));c.onError(e);}finally{movementLock.current=false;setMovementChecking(false);}}
 const readiness=useRead<Row>(c,'erp',qualification&&c.grant('erp','stock_read')?'setup-readiness':'','stock_read');
 const readinessChecks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
 const completedChecks=readinessChecks.filter(ch=>ch.ready===true).length;
 const incompleteChecks=readinessChecks.filter(ch=>ch.ready!==true);
 const drawerOpsCount=drawerReview.data?.filter(r=>!!r.pendingOperation).length??0;
 const approvalBadge=(review.data?.length??0)+(evidence.data?.length??0)+(voidCandidates.data?.length??0)+drawerOpsCount+pendingExpenses.length+(financeCandidates.data?.length??0);
 const hasAnyApproval=review.allowed||voidCandidates.allowed||evidence.allowed||drawerReview.allowed||qualification||financeCustody;
 const hasOverview=report.allowed||regs.allowed||(qualification&&c.grant('erp','stock_read'));
 const recoveryAccess=['physical-recovery-review','drawer-recovery-review','delivery-custody-review','delivery-custody-approve','delivery-custody-resolve'].some(a=>c.grant('sales',a));
 const navCategories:SubnavCategory[]=[
  ...(recoveryAccess?[{id:'recovery',label:'Recovery',items:[{id:'recovery',label:'Independent recovery reviews'}]}]:[]),
  ...(hasOverview?[{id:'today',label:'Today',items:[
   {id:'overview',label:'Business overview'},
  ]}]:[]),
  ...(hasAnyApproval?[{id:'approvals',label:'Approvals',badge:approvalBadge||undefined,items:[
   {id:'approvals',label:'Approval inbox',badge:approvalBadge||undefined},
   ...(qualification?[{id:'expenses',label:'Expenses & float policies'}]:[]),
   ...(financeCustody?[{id:'reversals',label:'Mixed reversals',badge:financeCandidates.data?.length||undefined}]:[]),
  ]}]:[]),
  ...(qualification&&c.grant('erp','finance_read')?[{id:'finance',label:'Finance',items:[
   {id:'settlements',label:'Settlement batches'},
   {id:'refunds',label:'Historical refunds'},
   {id:'tmethods',label:'Payment methods'},
   {id:'accounting',label:'Accounting & periods'},
  ]}]:[]),
  ...(report.allowed?[{id:'history',label:'History',items:[
   {id:'closed-shifts',label:'Closed shifts'},
   {id:'trace',label:'Stock & journal trace'},
  ]}]:[]),
 ].filter(cat=>cat.items.length>0);
 const approvalLegacyMap:Partial<Record<string,'shifts'|'voids'|'evidence'|'drawer-ops'>>={shifts:'shifts',voids:'voids',evidence:'evidence','drawer-ops':'drawer-ops'};
 const validDests=new Set([...navCategories.flatMap(cat=>cat.items.map(i=>i.id)),'shifts','voids','evidence','drawer-ops','registers','tables','reservations','readiness','policies']);
 const defaultDest=report.allowed?'overview':recoveryAccess&&!review.allowed&&!voidCandidates.allowed&&!evidence.allowed&&!drawerReview.allowed?'recovery':hasAnyApproval?'approvals':(qualification&&c.grant('erp','finance_read'))?'settlements':(navCategories[0]?.items[0]?.id??'overview');
 const activeDest=c.subRoute&&validDests.has(c.subRoute)?c.subRoute:defaultDest;
 useEffect(()=>{
  const base=window.location.pathname+window.location.search;
  if(c.subRoute==='registers')window.location.replace(base+'#/devices/registers');
  else if(c.subRoute==='tables'||c.subRoute==='reservations')window.location.replace(base+'#/fulfillment/floor');
  else if(c.subRoute==='policies')window.location.replace(base+'#/settings/policies');
  else if(c.subRoute==='approvals'||c.subRoute==='shifts'||c.subRoute==='voids'||c.subRoute==='evidence'||c.subRoute==='drawer-ops')c.refresh();
 },[c.subRoute]);
 const effectiveInboxFilter=approvalLegacyMap[activeDest]??inboxFilter;
 const subnavActiveId=approvalLegacyMap[activeDest]?'approvals':activeDest;
 const selectDest=(dest:string)=>{if(dest==='approvals')setInboxFilter('all');window.location.hash='#/owner/'+dest;};

 type InboxRecord={id:string;kind:'shift'|'void'|'evidence'|'drawer-cancel'|'expense';typeLabel:string;refLabel:string;actorLabel:string;detail:string;amountCentavos:unknown;row:Row};
 const unifiedInbox:InboxRecord[]=[
  ...(review.allowed?(review.data??[]).map(r=>({id:'shift-'+str(r.shiftId),kind:'shift' as const,typeLabel:'Shift count',refLabel:'Shift '+shortCode(r.shiftId),actorLabel:typeof r.cashierName==='string'&&r.cashierName.trim()?r.cashierName:'Counted shift',detail:`Expected ${money(r.expectedCentavos)} · Counted ${money(r.actualCentavos)}`,amountCentavos:r.varianceCentavos,row:r})):[]),
  ...(voidCandidates.allowed?(voidCandidates.data??[]).map(r=>({id:'void-'+str(r.saleId),kind:'void' as const,typeLabel:'Order cancellation',refLabel:'Order '+shortCode(r.saleId),actorLabel:str(r.cashierName),detail:`${str(r.description)} × ${str(r.quantity)} · Unpaid`,amountCentavos:r.totalCentavos,row:r})):[]),
  ...(evidence.allowed?(evidence.data??[]).map(r=>({id:'ev-'+str(r.tenderId),kind:'evidence' as const,typeLabel:'Payment proof',refLabel:str(r.channel)+' · '+str(r.evidenceReference),actorLabel:'Clearing verification',detail:'Verify actual receipt in merchant bank / e-wallet app',amountCentavos:r.amountCentavos,row:r})):[]),
  ...(drawerReview.allowed?(drawerReview.data??[]).filter(r=>!!r.pendingOperation).map(r=>{const p=r.pendingOperation as Row;return{id:'dr-'+str(r.shiftId),kind:'drawer-cancel' as const,typeLabel:'Pending drawer op',refLabel:movementLabel(p.kind),actorLabel:str(r.cashierName),detail:str(p.reason),amountCentavos:p.amountCentavos,row:r};}):[]),
  ...(pendingExpensesQ.allowed?pendingExpenses.map(r=>({id:'exp-'+str(r.requestId),kind:'expense' as const,typeLabel:'Petty cash',refLabel:str(r.description),actorLabel:'Shift '+shortCode(r.shiftId),detail:`Category: ${str(r.category)} · Ref: ${str(r.evidenceReference)}`,amountCentavos:r.amountCentavos,row:r})):[]),
 ];
 const filteredInbox=unifiedInbox.filter(item=>
  effectiveInboxFilter==='all'||
  (effectiveInboxFilter==='shifts'&&item.kind==='shift')||
  (effectiveInboxFilter==='voids'&&item.kind==='void')||
  (effectiveInboxFilter==='evidence'&&item.kind==='evidence')||
  (effectiveInboxFilter==='drawer-ops'&&item.kind==='drawer-cancel')||
  (effectiveInboxFilter==='expenses'&&item.kind==='expense')
 );
 const openShiftsForNewDrawerOp=(drawerReview.data??[]).filter(r=>!r.pendingOperation);

 return (
  <div className="owner-workspace">
   <Subnav categories={navCategories} activeId={subnavActiveId} baseRoute="owner" onSelect={selectDest} ariaLabel="Owner management sections"/>
   {activeDest==='recovery'&&<RecoveryReviews {...c}/>}
   {activeDest==='approvals'&&c.grant('sales','approve-cash-operation')&&<CreditPreparationEvidence {...c} branchReview/>}
   {activeDest==='overview'&&(()=>{
    const minDate=overviewPeriod==='7d'?manilaDateOffset(6):overviewPeriod==='30d'?manilaDateOffset(29):'';
    const filteredShifts=(report.data?.closedShifts??[]).filter(r=>!minDate||(typeof r.businessDate==='string'&&r.businessDate>=minDate));
    const totalExpected=filteredShifts.reduce((a,r)=>a+(typeof r.expectedCentavos==='number'?r.expectedCentavos:0),0);
    const totalActual=filteredShifts.reduce((a,r)=>a+(typeof r.actualCentavos==='number'?r.actualCentavos:0),0);
    const totalFloat=filteredShifts.reduce((a,r)=>a+(typeof r.openingCentavos==='number'?r.openingCentavos:0),0);
    const totalVariance=totalActual-totalExpected;
    const trendPoints=filteredShifts.slice(-8).map(r=>({
     label:str(r.businessDate).slice(5)||shortCode(r.shiftId),
     primaryValue:typeof r.actualCentavos==='number'?r.actualCentavos:0,
     secondaryValue:typeof r.expectedCentavos==='number'?r.expectedCentavos:0,
     tooltip:`${str(r.businessDate)} · Counted ${money(r.actualCentavos)} vs Expected ${money(r.expectedCentavos)}`,
    }));
    const approvalQueueItems=[
     {id:'shifts',label:'Shift count reviews',count:review.data?.length??0,hint:'Counted drawers with cash difference waiting approval'},
     {id:'voids',label:'Order cancellations',count:voidCandidates.data?.length??0,hint:'Unpaid customer orders waiting manager void approval'},
     {id:'evidence',label:'Payment evidence',count:evidence.data?.length??0,hint:'Legacy clearing confirmations awaiting verification'},
     {id:'drawer-ops',label:'Drawer movements',count:drawerOpsCount,hint:'Pending cash drops or payouts needing completion'},
     {id:'expenses',label:'Petty cash expenses',count:pendingExpenses.length,hint:'Cashier petty cash requests awaiting manager approval'},
     {id:'reversals',label:'Mixed reversals',count:financeCandidates.data?.length??0,hint:'Pre-prep full tender reversal approvals'},
    ].filter(x=>x.count>0);

    return (
    <div className="thermal-stack">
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

     {approvalQueueItems.length>0?(
      <section className="panel" aria-label="Manager inbox notifications" style={{padding:'12px 16px',borderLeft:'4px solid #b45309',background:'#fffbeb'}}>
       <div className="panel-head" style={{marginBottom:'8px'}}>
        <strong>Action required · {approvalQueueItems.reduce((a,x)=>a+x.count,0)} pending approval{approvalQueueItems.reduce((a,x)=>a+x.count,0)===1?'':'s'}</strong>
        <a className="primary compact-btn primary-link-btn" href="#/owner/approvals">Open approval inbox →</a>
       </div>
       <div className="action-row" style={{flexWrap:'wrap'}}>
        {approvalQueueItems.map(item=>(
         <a key={item.id} className="secondary compact-btn secondary-link-btn" href={`#/owner/${item.id}`}>
          {item.label} ({item.count})
         </a>
        ))}
       </div>
      </section>
     ):(
      <div className="panel-head" role="status" style={{padding:'10px 14px',borderRadius:'10px',border:'1px solid var(--border)',background:'var(--surface)',margin:0}}>
       <span style={{fontSize:'13.5px'}}><strong>Approval inbox clear</strong> · <span className="muted">No pending shift, cancellation, payment proof, or reversal approvals.</span></span>
       <div className="action-row" style={{flexWrap:'wrap'}}>
        {c.grant('erp','procurement_read')&&<a className="secondary compact-btn secondary-link-btn" href="#/erp/orders">Purchase approvals</a>}
        {c.grant('erp','stock_read')&&<a className="secondary compact-btn secondary-link-btn" href="#/erp/adjustments">Stock adjustments</a>}
        {c.grant('people','attendance.approve')&&<a className="secondary compact-btn secondary-link-btn" href="#/people/branch-time">Attendance approvals</a>}
       </div>
      </div>
     )}

     <Panel title="Branch performance overview" subtitle="Authoritative closed-shift cash totals and operational shortcuts.">
      <div className="action-row" style={{justifyContent:'space-between',alignItems:'center',marginBottom:'14px'}}>
       <div className="pill-tabs" role="group" aria-label="Overview timeframe">
        <button type="button" className={overviewPeriod==='7d'?'active':''} onClick={()=>setOverviewPeriod('7d')}>Last 7 days</button>
        <button type="button" className={overviewPeriod==='30d'?'active':''} onClick={()=>setOverviewPeriod('30d')}>Last 30 days</button>
        <button type="button" className={overviewPeriod==='all'?'active':''} onClick={()=>setOverviewPeriod('all')}>All closed shifts</button>
       </div>
       <div className="action-row">
        {c.grant('erp','finance_read')&&<a className="secondary-link-btn" href="#/erp/payables">Bills &amp; payables</a>}
        {c.grant('sales','menu.read')&&<a className="secondary-link-btn" href="#/fulfillment/floor">Floor service</a>}
        {regs.allowed&&<a className="secondary-link-btn" href="#/devices/registers">Registers &amp; devices</a>}
        <a className="secondary-link-btn" href="#/reports">Financial reports →</a>
       </div>
      </div>

      {report.data?(
       <>
        <StatStrip items={[
         {label:'Pending approvals',value:approvalBadge,tone:approvalBadge>0?'warning':'success',hint:approvalBadge>0?'Needs manager action':'All clear',onClick:()=>selectDest('approvals')},
         {label:'Closed shifts',value:filteredShifts.length,hint:overviewPeriod==='all'?'All history':`Last ${overviewPeriod==='7d'?7:30} days`,onClick:()=>selectDest('closed-shifts')},
         {label:'Counted drawer cash',value:filteredShifts.length?money(totalActual):'—',hint:filteredShifts.length?`Expected ${money(totalExpected)}`:'No closed shifts yet'},
         {label:'Net cash variance',value:filteredShifts.length?money(totalVariance):'—',tone:filteredShifts.length?(totalVariance===0?'success':totalVariance<0?'danger':'warning'):'default',hint:filteredShifts.length?(totalVariance===0?'Exact match':totalVariance<0?'Net shortage':'Net overage'):'Awaiting shift close'},
        ]}/>

        <div className="chart-grid-2" style={{marginTop:'16px'}}>
         <TrendBarChart
          title="Closed-shift cash trend"
          subtitle="Counted cash (dark green) vs expected cash (stone) per recent closed shift."
          points={trendPoints}
          reconciliationNote={`Reconciles to Closed drawer shifts (${filteredShifts.length} shifts shown, latest ${trendPoints.length} plotted).`}
          emptyMessage="Close a shift to populate the cash reconciliation trend."
         />
         <CurrencyBarChart
          title="Period cash composition"
          subtitle="Aggregate drawer totals for the selected timeframe."
          items={[
           {label:'Opening float',value:totalFloat,tone:'neutral'},
           {label:'Expected cash',value:totalExpected,tone:'primary'},
           {label:'Counted cash',value:totalActual,tone:'accent'},
           {label:totalVariance<0?'Net shortage':totalVariance>0?'Net overage':'Net variance',value:Math.abs(totalVariance),tone:totalVariance===0?'accent':totalVariance<0?'danger':'warn'},
          ]}
          reconciliationNote={`Counted ${money(totalActual)} − Expected ${money(totalExpected)} = ${money(totalVariance)} net variance.`}
          emptyMessage="No closed shifts found inside the selected timeframe."
         />
        </div>
       </>
      ):<Loading q={report}/>}
     </Panel>
    </div>
    );
   })()}
   {(activeDest==='approvals'||activeDest==='shifts'||activeDest==='voids'||activeDest==='evidence'||activeDest==='drawer-ops')&&(
    <div className="thermal-stack">
     <Panel
      title="Manager approval inbox"
      subtitle="Select a pending record to inspect server-verified facts and record an independent decision."
      action={
       <div className="action-row">
        {qualification&&<button type="button" className="secondary compact-btn" onClick={()=>selectDest('expenses')}>Expense policies →</button>}
        {c.grant('erp','procurement_read')&&<a className="secondary-link-btn compact-btn" href="#/erp/orders">Purchase approvals</a>}
        {c.grant('erp','stock_read')&&<a className="secondary-link-btn compact-btn" href="#/erp/adjustments">Stock approvals</a>}
        {c.grant('people','attendance.approve')&&<a className="secondary-link-btn compact-btn" href="#/people/branch-time">Attendance approvals</a>}
       </div>
      }
     >
      <InlineGuide
       title="How manager approvals work"
       steps={[
        'Every pending shift variance, petty cash expense, order cancellation, digital payment proof, and drawer move appears here.',
        'Click Review on any item to inspect the facts and approve or reject in one drawer.',
        'Dual control applies: you can only approve requests submitted by another staff member.',
       ]}
       nextLinks={[
        {label:'Purchase approvals',href:'#/erp/orders'},
        {label:'Branch cash & variance policies',href:'#/settings/policies'},
       ]}
      />
      <div className="inbox-filters" role="group" aria-label="Filter approvals by category">
       <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='all'?' active':'')} onClick={()=>{setInboxFilter('all');if(activeDest!=='approvals')selectDest('approvals');}}>
        <span>All pending</span>
        {unifiedInbox.length>0&&<span className="ws-tab-badge">{unifiedInbox.length}</span>}
       </button>
       {review.allowed&&(
        <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='shifts'?' active':'')} onClick={()=>{setInboxFilter('shifts');if(activeDest!=='approvals')selectDest('approvals');}}>
         <span>Shift counts</span>
         {(review.data?.length??0)>0&&<span className="ws-tab-badge">{review.data?.length}</span>}
        </button>
       )}
       {voidCandidates.allowed&&(
        <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='voids'?' active':'')} onClick={()=>{setInboxFilter('voids');if(activeDest!=='approvals')selectDest('approvals');}}>
         <span>Order cancellations</span>
         {(voidCandidates.data?.length??0)>0&&<span className="ws-tab-badge">{voidCandidates.data?.length}</span>}
        </button>
       )}
       {evidence.allowed&&(
        <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='evidence'?' active':'')} onClick={()=>{setInboxFilter('evidence');if(activeDest!=='approvals')selectDest('approvals');}}>
         <span>Payment proofs</span>
         {(evidence.data?.length??0)>0&&<span className="ws-tab-badge">{evidence.data?.length}</span>}
        </button>
       )}
       {drawerReview.allowed&&(
        <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='drawer-ops'?' active':'')} onClick={()=>{setInboxFilter('drawer-ops');if(activeDest!=='approvals')selectDest('approvals');}}>
         <span>Drawer movements</span>
         {drawerOpsCount>0&&<span className="ws-tab-badge">{drawerOpsCount}</span>}
        </button>
       )}
       {pendingExpensesQ.allowed&&(
        <button type="button" className={'inbox-filter-btn'+(effectiveInboxFilter==='expenses'?' active':'')} onClick={()=>{setInboxFilter('expenses');if(activeDest!=='approvals')selectDest('approvals');}}>
         <span>Petty cash</span>
         {pendingExpenses.length>0&&<span className="ws-tab-badge">{pendingExpenses.length}</span>}
        </button>
       )}
       {financeCustody&&(
        <button type="button" className="inbox-filter-btn" onClick={()=>selectDest('reversals')}>
         <span>Mixed reversals</span>
         {(financeCandidates.data?.length??0)>0&&<span className="ws-tab-badge">{financeCandidates.data?.length}</span>}
        </button>
       )}
      </div>

      {movementError&&<div className="notice" role="alert">{movementError}</div>}

      {filteredInbox.length>0?(
       <div className="inbox-list" role="list" aria-label="Pending approval items">
        {filteredInbox.map(item=>(
         <div key={item.id} role="listitem" className={'inbox-row'+(inboxItem&&inboxItem.row===item.row?' selected':'')}>
          <div className="inbox-row-main">
           <div className="inbox-row-top">
            <span className="pill status-pending">{item.typeLabel}</span>
            <strong>{item.refLabel}</strong>
            <span className="muted" style={{fontSize:'13px'}}>· {item.actorLabel}</span>
           </div>
           <div className="inbox-row-meta">{item.detail}</div>
          </div>
          <div className="inbox-row-right">
           <span className="inbox-amount">{money(item.amountCentavos)}</span>
           <button
            type="button"
            className="primary compact-btn"
            onClick={()=>{
             setWhy('');setReviewReason('');setDrawerReason('');setMovementError('');
             setInboxItem({kind:item.kind,row:item.row});
            }}
           >
            Review
           </button>
          </div>
         </div>
        ))}
       </div>
      ):(
       <EmptyState
        title="No pending approvals in this view"
        message="Counted shifts with variances, unpaid cancellation requests, payment proofs, and pending drawer operations appear here for independent review."
       />
      )}

      {drawerReview.allowed&&openShiftsForNewDrawerOp.length>0&&(effectiveInboxFilter==='all'||effectiveInboxFilter==='drawer-ops')&&(
       <div style={{marginTop:'18px',paddingTop:'14px',borderTop:'1px solid var(--border-grid)'}}>
        <h3 style={{marginBottom:'6px'}}>Authorize new drawer movement for an open shift</h3>
        <p className="muted" style={{marginBottom:'10px'}}>Select an active cashier shift to authorize a safe drop, cash-in, cash-out, or petty cash expense.</p>
        <div className="inbox-list">
         {openShiftsForNewDrawerOp.map(r=>(
          <div key={str(r.shiftId)} className="inbox-row">
           <div className="inbox-row-main">
            <div className="inbox-row-top">
             <span className="pill">Open shift</span>
             <strong>{str(r.cashierName)}</strong>
             <span className="muted" style={{fontSize:'12.5px'}}>· Shift {shortCode(r.shiftId)}</span>
            </div>
            <div className="inbox-row-meta">No pending cash movement active on this shift.</div>
           </div>
           <button
            type="button"
            className="secondary compact-btn"
            onClick={()=>{
             setMovementKind('Drop');setMovementAmount('');setDrawerReason('');setMovementError('');
             setInboxItem({kind:'drawer-new',row:r});
            }}
           >
            Authorize movement
           </button>
          </div>
         ))}
        </div>
       </div>
      )}
     </Panel>

     <Dialog
      open={!!inboxItem}
      onClose={()=>setInboxItem(null)}
      title={
       inboxItem?.kind==='shift'?`Review shift variance · ${shortCode(inboxItem.row.shiftId)}`:
       inboxItem?.kind==='void'?`Approve cancellation · ${shortCode(inboxItem.row.saleId)}`:
       inboxItem?.kind==='evidence'?`Verify payment proof · ${str(inboxItem.row.channel)}`:
       inboxItem?.kind==='expense'?`Review petty cash expense · ${str(inboxItem.row.description)}`:
       inboxItem?.kind==='drawer-cancel'?'Review pending drawer movement':
       `Authorize drawer movement · ${str(inboxItem?.row.cashierName)}`
      }
      subtitle="Independent manager verification · Decision and physical execution remain separate"
      variant="drawer-right"
     >
      {inboxItem?.kind==='shift'&&(()=>{
       const shiftRow=(review.data??[]).find(r=>r.shiftId===inboxItem.row.shiftId)??inboxItem.row;
       return (
       <div className="form-stack" style={{marginTop:0}}>
        <dl className="report-detail">
         <div><dt>Shift</dt><dd>Shift {shortCode(shiftRow.shiftId)}</dd></div>
         <div><dt>Lifecycle stage</dt><dd>{humanStatus(shiftRow.state??'Counted')}</dd></div>
         <div><dt>Cashier</dt><dd>{typeof shiftRow.cashierName==='string'&&shiftRow.cashierName.trim()?shiftRow.cashierName:'Counted shift'}</dd></div>
         {typeof shiftRow.closeReason==='string'&&shiftRow.closeReason.trim()&&<div><dt>Close reason</dt><dd>{shiftRow.closeReason}</dd></div>}
         <div><dt>Expected cash</dt><dd className="mono-num">{money(shiftRow.expectedCentavos)}</dd></div>
         <div><dt>Counted cash</dt><dd className="mono-num">{money(shiftRow.actualCentavos)}</dd></div>
         <div><dt>Variance</dt><dd className="mono-num"><strong>{money(shiftRow.varianceCentavos)}</strong></dd></div>
         {typeof shiftRow.varianceNote==='string'&&shiftRow.varianceNote.trim()&&<div><dt>Cashier explanation</dt><dd>{shiftRow.varianceNote}</dd></div>}
        </dl>
        <Input label="Approval reason" value={why} set={setWhy} placeholder="e.g. Verified shortage and logged count note"/>
        {(()=>{
         const shiftDailyExpenses=(closingDailyExpenses.data??[]).filter(e=>e.shiftId===shiftRow.shiftId);
         return <>
          {shiftDailyExpenses.length>0&&(
           <div className="banner-info">
            <strong>Scheduled daily expenses carried forward ({shiftDailyExpenses.length}):</strong>{' '}
            {shiftDailyExpenses.map(e=>`${str(e.description)} (${money(e.amountCentavos)})`).join(', ')}
           </div>
          )}
          <div className="action-row">
           {shiftRow.state==='ClosingAuthorization'&&typeof shiftRow.shiftVersion==='number'?(
            <Btn
             className="primary"
             disabled={c.busy||!why.trim()||!c.grant('sales','approve-close')}
             onClick={()=>{
              const target=shiftRow;
              void c.run(()=>sales('authorize-close',{shiftId:id(target.shiftId),shiftVersion:version(target.shiftVersion),countVersion:version(target.countVersion),approvalId:uid(),reason:why.trim(),dailyExpenseHandovers:shiftDailyExpenses.length>0?shiftDailyExpenses.map(e=>id(e.requestId)):undefined}),{
               title:'Authorize variance and close shift',
               critical:true,
               confirmTitle:`Authorize variance (${money(target.varianceCentavos)}) and close shift ${shortCode(target.shiftId)}?`,
               confirmBody:shiftDailyExpenses.length>0
                ?`Finalizes shift closeout, carries forward ${shiftDailyExpenses.length} outstanding daily expense(s), persists the immutable shift summary, and locks the counter register.`
                :'Finalizes shift closeout, persists the immutable shift summary, and locks the counter register.',
               confirmLabel:'Authorize & close shift',
               onSuccess:()=>{setInboxItem(null);setWhy('');},
              });
             }}
            >
             Authorize &amp; close shift ({money(shiftRow.varianceCentavos)})
            </Btn>
           ):(
            <Btn
             className="primary"
             disabled={c.busy||!why.trim()||!c.grant('sales','approve-close')}
             onClick={()=>{
              const target=shiftRow;
              void c.run(()=>sales('approve-close',{shiftId:id(target.shiftId),countVersion:version(target.countVersion),approvalId:uid(),reason:why.trim()}),{
               title:'Approve shift count & close shift',
               critical:true,
               confirmTitle:`Approve variance of ${money(target.varianceCentavos)} for shift ${shortCode(target.shiftId)}?`,
               confirmBody:'Authorizes the cashier to close the shift and posts any cash over/short variance.',
               confirmLabel:'Approve variance',
               onSuccess:()=>{setInboxItem(null);setWhy('');},
              });
             }}
            >
             Approve difference ({money(shiftRow.varianceCentavos)})
            </Btn>
           )}
           <button type="button" className="secondary" onClick={()=>setInboxItem(null)}>Cancel</button>
          </div>
          {shiftRow.state==='ClosingAuthorization'&&(
           <details className="details-disclosure" style={{marginTop:'6px'}}>
            <summary>Alternative: Approve variance only (cashier finalizes separately)</summary>
            <div style={{marginTop:'8px'}}>
             <Btn
              className="secondary compact-btn"
              disabled={c.busy||!why.trim()||!c.grant('sales','approve-close')}
              onClick={()=>{
               const target=shiftRow;
               void c.run(()=>sales('approve-close',{shiftId:id(target.shiftId),countVersion:version(target.countVersion),approvalId:uid(),reason:why.trim()}),{
                title:'Approve shift count variance',
                critical:true,
                confirmTitle:`Approve variance of ${money(target.varianceCentavos)} for shift ${shortCode(target.shiftId)}?`,
                confirmBody:'Grants approval only; the cashier must return to Point of Sale to finalize closeout.',
                confirmLabel:'Approve variance',
                onSuccess:()=>{setInboxItem(null);setWhy('');},
               });
              }}
             >
              Approve difference only ({money(shiftRow.varianceCentavos)})
             </Btn>
            </div>
           </details>
          )}
         </>;
        })()}
       </div>
       );
      })()}

      {inboxItem?.kind==='expense'&&(
       <div className="form-stack" style={{marginTop:0}}>
        <dl className="report-detail">
         <div><dt>Description</dt><dd>{str(inboxItem.row.description)}</dd></div>
         <div><dt>Category</dt><dd>{str(inboxItem.row.category)}</dd></div>
         <div><dt>Amount</dt><dd className="mono-num"><strong>{money(inboxItem.row.amountCentavos)}</strong></dd></div>
         <div><dt>Supporting reference</dt><dd>{str(inboxItem.row.evidenceReference)}</dd></div>
         <div><dt>Shift</dt><dd>{shortCode(inboxItem.row.shiftId)}</dd></div>
        </dl>
        <Input label="Decision reason" value={why} set={setWhy} placeholder="e.g. Verified ice receipt for counter bar"/>
        {inboxItem.row.requestedBy===c.actor&&<p className="field-error" role="alert">Dual control: a different manager must approve your own expense request.</p>}
        <div className="action-row">
         <Btn
          className="primary"
          disabled={c.busy||inboxItem.row.requestedBy===c.actor||!why.trim()}
          onClick={()=>{
           const target=inboxItem.row;
           void c.run(()=>erp('expense-decision',{requestId:id(target.requestId),shiftVersion:version(target.shiftVersion),approvalId:uid(),approve:true,reason:bounded(why,160)}),{
            title:'Approve petty cash expense',
            critical:true,
            confirmTitle:`Approve ${money(target.amountCentavos)} petty cash for "${str(target.description)}"?`,
            confirmBody:'Authorizes the cashier to take this exact amount from the drawer.',
            confirmLabel:'Approve expense',
            onSuccess:()=>{setInboxItem(null);setWhy('');},
           });
          }}
         >
          Approve expense ({money(inboxItem.row.amountCentavos)})
         </Btn>
         <Btn
          className="danger"
          disabled={c.busy||inboxItem.row.requestedBy===c.actor||!why.trim()}
          onClick={()=>{
           const target=inboxItem.row;
           void c.run(()=>erp('expense-decision',{requestId:id(target.requestId),shiftVersion:version(target.shiftVersion),approvalId:null,approve:false,reason:bounded(why,160)}),{
            title:'Reject petty cash expense',
            critical:true,
            confirmTitle:`Reject petty cash request "${str(target.description)}"?`,
            confirmBody:'Declines the request; no cash leaves the drawer.',
            confirmLabel:'Reject expense',
            confirmTone:'danger',
            onSuccess:()=>{setInboxItem(null);setWhy('');},
           });
          }}
         >
          Reject
         </Btn>
         <button type="button" className="secondary" onClick={()=>setInboxItem(null)}>Cancel</button>
        </div>
       </div>
      )}

      {inboxItem?.kind==='void'&&(
       <div className="form-stack" style={{marginTop:0}}>
        <dl className="report-detail">
         <div><dt>Order</dt><dd>{shortCode(inboxItem.row.saleId)}</dd></div>
         <div><dt>Cashier</dt><dd>{str(inboxItem.row.cashierName)}</dd></div>
         <div><dt>Items</dt><dd>{str(inboxItem.row.description)} × {str(inboxItem.row.quantity)}</dd></div>
         <div><dt>Order total</dt><dd className="mono-num">{money(inboxItem.row.totalCentavos)}</dd></div>
        </dl>
        <p className="muted">Once approved, the cashier completes cancellation in Point of Sale to release reserved inventory once.</p>
        <Input label="Cancellation approval reason" value={why} set={setWhy} placeholder="e.g. Customer changed mind before payment"/>
        <div className="action-row">
         <Btn
          className="danger"
          disabled={c.busy||!why.trim()||!c.grant('sales','approve_void')}
          onClick={()=>{
           const target=inboxItem.row;
           void c.run(
            ()=>sales('approve_void',{saleId:id(target.saleId),saleVersion:version(target.saleVersion),exchangeId:'00000000-0000-0000-0000-000000000000',approvalId:uid(),reason:why.trim()}),
            {
             title:'Approve unpaid order cancellation',
             critical:true,
             confirmTitle:`Approve cancellation of order ${shortCode(target.saleId)} (${money(target.totalCentavos)})?`,
             confirmBody:'Authorizes the cashier to cancel this unpaid order and release reserved stock once.',
             confirmLabel:'Approve cancellation',
             confirmTone:'danger',
             onSuccess:()=>{setInboxItem(null);setWhy('');},
            },
           );
          }}
         >
          Approve cancellation
         </Btn>
         <button type="button" className="secondary" onClick={()=>setInboxItem(null)}>Cancel</button>
        </div>
       </div>
      )}

      {inboxItem?.kind==='evidence'&&(
       <div className="form-stack" style={{marginTop:0}}>
        <dl className="report-detail">
         <div><dt>Channel</dt><dd>{str(inboxItem.row.channel)}</dd></div>
         <div><dt>Reference</dt><dd className="mono-num">{str(inboxItem.row.evidenceReference)}</dd></div>
         <div><dt>Amount</dt><dd className="mono-num">{money(inboxItem.row.amountCentavos)}</dd></div>
        </dl>
        <Input label="Verification note / reason" value={reviewReason} set={setReviewReason} placeholder="e.g. Verified in merchant GCash settlement history"/>
        <div className="action-row">
         <Btn
          disabled={c.busy||!reviewReason.trim()}
          onClick={()=>{
           const r=inboxItem.row;
           void c.run(()=>sales('evidence-resolve',{saleId:id(r.saleId),saleVersion:version(r.saleVersion),tenderId:id(r.tenderId),confirm:true,reason:reviewReason.trim()}),{
            title:'Confirm payment evidence',
            critical:true,
            confirmTitle:`Confirm ${money(r.amountCentavos)} (${str(r.channel)}) evidence?`,
            confirmBody:'Confirm only after independent verification of actual payment evidence in your bank/e-wallet app.',
            confirmLabel:'Confirm evidence',
            onSuccess:()=>{setInboxItem(null);setReviewReason('');},
           });
          }}
         >
          Confirm evidence
         </Btn>
         <Btn
          className="danger"
          disabled={c.busy||!reviewReason.trim()}
          onClick={()=>{
           const r=inboxItem.row;
           void c.run(()=>sales('evidence-resolve',{saleId:id(r.saleId),saleVersion:version(r.saleVersion),tenderId:id(r.tenderId),confirm:false,reason:reviewReason.trim()}),{
            title:'Reject payment evidence',
            critical:true,
            confirmTitle:`Reject ${money(r.amountCentavos)} (${str(r.channel)}) evidence?`,
            confirmBody:'Reject only after verifying no payment or duplicate evidence.',
            confirmLabel:'Reject evidence',
            confirmTone:'danger',
            onSuccess:()=>{setInboxItem(null);setReviewReason('');},
           });
          }}
         >
          Reject evidence
         </Btn>
        </div>
       </div>
      )}

      {inboxItem?.kind==='drawer-cancel'&&(()=>{
       const pending=inboxItem.row.pendingOperation as Row|undefined;
       return (
        <div className="form-stack" style={{marginTop:0}}>
         <dl className="report-detail">
          <div><dt>Cashier</dt><dd>{str(inboxItem.row.cashierName)}</dd></div>
          <div><dt>Movement</dt><dd>{pending?movementLabel(pending.kind):'—'}</dd></div>
          <div><dt>Amount</dt><dd className="mono-num">{pending?money(pending.amountCentavos):'—'}</dd></div>
          <div><dt>Original reason</dt><dd>{pending?str(pending.reason):'—'}</dd></div>
         </dl>
         <Input label="Cancellation reason" value={drawerReason} set={setDrawerReason} placeholder="e.g. Verified no physical cash was removed"/>
         <div className="action-row">
          <Btn className="danger" disabled={c.busy||movementChecking||!drawerReason.trim()||!c.grant('sales','drawer-operation-cancel')} onClick={()=>{void verifyMovement(inboxItem.row,'cancel');setInboxItem(null);}}>Cancel pending movement</Btn>
          <button type="button" className="secondary" onClick={()=>setInboxItem(null)}>Close</button>
         </div>
        </div>
       );
      })()}

      {inboxItem?.kind==='drawer-new'&&(
       <div className="form-stack" style={{marginTop:0}}>
        <p className="muted">Authorizing a movement allows <strong>{str(inboxItem.row.cashierName)}</strong> to record physical execution on their open shift. Approval itself does not move cash.</p>
        <label>Movement type
         <select aria-label="Movement kind" value={movementKind} onChange={e=>setMovementKind(e.target.value)}>
          {[...['Drop','CashIn','CashOut'],...(financeCustody?['Expense']:[])].map(x=><option key={x} value={x}>{movementLabel(x)}</option>)}
         </select>
        </label>
        <Input label="Amount (PHP)" value={movementAmount} set={setMovementAmount} inputMode="decimal" placeholder="1000.00"/>
        <Input label="Approval reason" value={drawerReason} set={setDrawerReason} placeholder="e.g. Mid-day safe drop"/>
        <div className="action-row">
         <Btn disabled={c.busy||movementChecking||!drawerReason.trim()||!movementAmount.trim()} onClick={()=>{void verifyMovement(inboxItem.row,'approve');setInboxItem(null);}}>Approve movement</Btn>
         <button type="button" className="secondary" onClick={()=>setInboxItem(null)}>Cancel</button>
        </div>
       </div>
      )}
     </Dialog>
    </div>
   )}
   {activeDest==='expenses'&&qualification&&<><CashierExpenseRequests {...c} mode="manager"/><CustodyGovernance {...c}/></>}
   {activeDest==='reversals'&&financeCustody&&<MixedRefundManager c={c} candidates={financeCandidates}/>}
   {activeDest==='closed-shifts'&&report.allowed&&(
    <Panel title="Closed drawer reconciliation"><Freshness q={report}/><div className="form-stack form-grid-2"><Input label="Closed shifts from" type="date" value={closedFrom} set={setClosedFrom}/><Input label="Closed shifts through" type="date" value={closedThrough} set={setClosedThrough}/><div className="form-actions"><button type="button" className="secondary" onClick={()=>{setClosedFrom('');setClosedThrough('');}}>Clear closed shift dates</button></div></div>{closedFrom&&closedThrough&&closedFrom>closedThrough&&<p role="alert">Start date is after end date.</p>}{report.data?<Table tableIdentity="closed-shifts-table" rowIdentity={r=>'closed-shift-'+id(r.shiftId)} rows={report.data.closedShifts.filter(r=>(!closedFrom||typeof r.businessDate==='string'&&r.businessDate>=closedFrom)&&(!closedThrough||typeof r.businessDate==='string'&&r.businessDate<=closedThrough)).map(r=>{const variance=typeof r.expectedCentavos==='number'&&typeof r.actualCentavos==='number'&&Number.isSafeInteger(r.actualCentavos-r.expectedCentavos)?r.actualCentavos-r.expectedCentavos:null;return{...r,shiftRef:shortCode(r.shiftId),varianceCentavos:variance,closeOutcome:variance===0?'Balanced':r.approvedBy?'Variance approved':'Closed'};})} cols={[['shiftRef','Shift'],['businessDate','Business date'],['openingCentavos','Float',true],['expectedCentavos','Expected',true],['actualCentavos','Actual',true],['varianceCentavos','Variance',true],['closeOutcome','Outcome']]}/>:<Loading q={report}/>}{qualification&&discrepancyInvestigations.allowed&&<><h3>Shift discrepancy investigations</h3><Freshness q={discrepancyInvestigations}/>{discrepancyInvestigations.data?discrepancyInvestigations.data.length>0?<Table rows={discrepancyInvestigations.data.map(r=>({...r,shiftRef:shortCode(r.shiftId)}))} cols={[['shiftRef','Shift'],['countVersion','Count v'],['varianceCentavos','Variance',true],['rootCause','Root cause'],['findings','Findings']]}/>:<EmptyState title="No discrepancy investigations recorded" message="Investigated shift variance notes appear here once submitted."/>:<Loading q={discrepancyInvestigations}/>}</>}</Panel>
   )}
   {activeDest==='trace'&&report.allowed&&(
    <Panel title="Stock & journal trace">{report.data?<><Table displayCell={stockCells(items.data,['quantity','reserved','allocated'])} rows={report.data.stock.map(r=>({...r,itemName:items.data?.find(i=>i.itemId===r.itemId)?.name??'Item '+shortCode(r.itemId),locationName:locations.data?.find(i=>i.locationId===r.locationId)?.name??'Location '+shortCode(r.locationId)}))} cols={[['itemName','Item'],['locationName','Location'],['quantity','Physical on hand'],['reserved','Reserved'],['allocated','Allocated'],['valueCentavos','Value',true]]}/><Table rows={report.data.journals.map(r=>({...r,postingLabel:humanPosting(r.postingType),sourceCode:shortCode(r.sourceId)}))} cols={[['postingLabel','Posting'],['sourceCode','Reference'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]} action={c.grant('erp','journal_read')?r=><button type="button" className="secondary compact-btn" onClick={()=>setJournal(id(r.journalId))}>View journal</button>:undefined}/>{journal&&<section aria-label="Journal detail"><h3>Journal detail · {shortCode(journal)}</h3><button type="button" className="secondary" onClick={()=>setJournal('')}>Close journal detail</button>{journalDetail.data?<><p><strong>{humanPosting(journalDetail.data.header.postingType)}</strong> · Business date {str(journalDetail.data.header.businessDate)}</p><Table rows={journalDetail.data.lines.map(r=>({...r,accountLabel:accounts.data?.find(a=>a.accountId===r.accountId)?.name??accounts.data?.find(a=>a.accountId===r.accountId)?.code??'Account '+shortCode(r.accountId)}))} cols={[['accountLabel','Account'],['debitCentavos','Debit',true],['creditCentavos','Credit',true]]}/><details className="audit-disclosure"><summary>Technical &amp; audit references</summary><dl className="report-detail"><div><dt>Journal ID</dt><dd className="mono-num">{journal}</dd></div><div><dt>Source reference</dt><dd className="mono-num">{str(journalDetail.data.header.sourceId)}</dd></div><div><dt>Subject reference</dt><dd className="mono-num">{str(journalDetail.data.header.subjectId)}</dd></div>{typeof journalDetail.data.header.reversalOf==='string'&&<div><dt>Reversal of</dt><dd className="mono-num">{str(journalDetail.data.header.reversalOf)} <button type="button" className="secondary compact-btn" onClick={()=>setJournal(id(journalDetail.data?.header.reversalOf))}>View original</button></dd></div>}</dl></details></>:<Loading q={journalDetail}/>}</section>}</>:<Loading q={report}/>}</Panel>
   )}
   {activeDest==='registers'&&regs.allowed&&(
    <Panel title="Counter registers"><div className="action-row"><Btn disabled={c.busy||!regs.data} onClick={()=>{setEditingRegister(null);setRegisterLabel('');setRegisterDrawer(true);}}>+ Add register</Btn>{(c.grant('iam','admin')||c.grant('platform','device.pair'))&&<a className="secondary-link-btn" href="#/devices">Terminal pairing &amp; thermal printers</a>}</div><Freshness q={regs}/>{regs.data?regs.data.registers.length>0?<Table rows={regs.data.registers.map(r=>({...r,registerName:registerName(r),availability:r.enabled===true?'Enabled':'Disabled'}))} cols={operational?[['registerName','Register'],['terminalId','Terminal ID'],['availability','Status']]:[['registerName','Register'],['availability','Status']]} action={r=><div className="action-row"><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setEditingRegister(r);setRegisterLabel(typeof r.label==='string'?r.label:'');setRegisterDrawer(true);}}>Rename</button><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>void c.run(()=>register(id(r.drawerId),id(r.terminalId),r.enabled!==true),{title:r.enabled===true?`Disable ${registerName(r)}`:`Enable ${registerName(r)}`,critical:r.enabled===true,confirmTitle:r.enabled===true?`Disable register "${registerName(r)}"?`:undefined,confirmBody:r.enabled===true?'New shifts cannot open on a disabled register.':undefined,confirmLabel:'Disable register',confirmTone:'danger'})}>{r.enabled===true?'Disable':'Enable'}</button></div>}/>:<EmptyState title="No registers configured" message="Add a counter register to open shifts on Point of Sale."/>:<Loading q={regs}/>}<Dialog open={registerDrawer} onClose={()=>setRegisterDrawer(false)} title={editingRegister?`Rename ${registerName(editingRegister)}`:'Add counter register'} subtitle={operational?'New registers receive a unique terminal identity. Pair counter browsers under Terminals & pairing.':'Bound branch terminal'} variant="drawer-right"><div className="form-stack"><Input label="Register label" value={registerLabel} set={setRegisterLabel} placeholder="e.g. Front Counter 1"/><div className="action-row"><Btn disabled={c.busy||!registerLabel.trim()||registerLabel.trim().length>100||!regs.data} onClick={()=>void c.run(()=>{if(editingRegister){const current=regs.data?.registers.find(r=>r.drawerId===editingRegister.drawerId);if(!current||current.label!==editingRegister.label||current.enabled!==editingRegister.enabled)throw Error('Register changed; reselect the current record.');return register(id(current.drawerId),id(current.terminalId),current.enabled===true,bounded(registerLabel,100));}return register(uid(),operational?uid():id(regs.data!.qualificationTerminalId),true,bounded(registerLabel,100));},{title:editingRegister?'Rename register':'Create counter register',onSuccess:()=>{setRegisterLabel('');setEditingRegister(null);setRegisterDrawer(false);}})}>{editingRegister?'Save register label':'Create register'}</Btn><button type="button" className="secondary" onClick={()=>setRegisterDrawer(false)}>Cancel</button></div></div></Dialog></Panel>
   )}
   {(activeDest==='settlements'||activeDest==='refunds'||activeDest==='tmethods'||activeDest==='accounting'||activeDest==='tables'||activeDest==='reservations')&&(
    <MerchantSettlementAndGovernancePanel {...c} section={activeDest}/>
   )}
   {activeDest==='readiness'&&qualification&&<SetupReadinessAndDrafts {...c}/>}
   {activeDest==='policies'&&qualification&&(
    <div className="thermal-stack">
     <Panel title="Branch operational & receipt settings" subtitle="Receipt footer text, 58/80mm paper widths, and daily café rules now live in the dedicated Settings workspace.">
      <div className="action-row">
       <a className="primary-link-btn" href="#/settings/receipts">Customize receipts &amp; footer →</a>
       <a className="secondary-link-btn" href="#/settings/policies">Manage branch operational policies →</a>
      </div>
     </Panel>
     {discrepancyPolicies.allowed&&(
      <Panel title="Shift discrepancy tolerance & investigation policies">
       <Freshness q={discrepancyPolicies}/>
       {discrepancyPolicies.data?discrepancyPolicies.data.length>0?<Table rows={discrepancyPolicies.data.map(r=>({...r,enabledLabel:r.enabled?'Active':'Disabled'}))} cols={[['minorThresholdCentavos','Minor tolerance',true],['investigationThresholdCentavos','Investigation trigger',true],['enabledLabel','Status'],['reason','Policy reason']]}/>:<EmptyState title="No discrepancy policy configured" message="Configured cash variance thresholds appear here."/>:<Loading q={discrepancyPolicies}/>}
      </Panel>
     )}
     <MerchantSettlementAndGovernancePanel {...c} section="policies"/>
    </div>
   )}
  </div>
 );
}

type TermsProps={c:Context;party:Row;role:string;done:()=>void};
function TermsRead(props:TermsProps){
 const {c,party,role}=props;
 const path='party-credit-terms?partyId='+id(party.partyId);
 const q=useRead<Row[]>(c,'erp',path,'finance_read',true);
 if(!q.allowed)return <p role="status">Financial read access is required to verify existing credit terms before publishing.</p>;
 if(q.error)return <p role="alert">Credit terms unavailable. Refresh and review the original terms before publishing.</p>;
 if(!q.current||!Array.isArray(q.data))return <p role="status">Checking current credit terms…</p>;
 return <TermsEditor {...props} path={path} policy={q.data.find(r=>r.partyId===party.partyId&&r.role===role)}/>;
}

function TermsEditor({c,party,role,done,path,policy}:TermsProps&{path:string;policy?:Row}){
 const [prior]=useState(policy);
 const [limit,setLimit]=useState(prior?(Number(prior.creditLimitCentavos)/100).toFixed(2):'');
 const [days,setDays]=useState(prior?str(prior.paymentTermsDays):'');
 const [grace,setGrace]=useState(prior?str(prior.gracePeriodDays):'');
 const [block,setBlock]=useState(prior?.blockOnOverdue!==false),[enabled,setEnabled]=useState(prior?.enabled===true);
 const [reason,setReason]=useState('');
 const valid=/^\d{1,12}(?:\.\d{1,2})?$/.test(limit.trim())&&/^\d+$/.test(days.trim())&&Number(days)<=365&&/^\d+$/.test(grace.trim())&&Number(grace)<=90;
 const values={creditLimitCentavos:valid?cents(limit.trim()):null,paymentTermsDays:Number(days),gracePeriodDays:Number(grace),blockOnOverdue:block,enabled};
 const changed=!prior||Object.entries(values).some(([key,value])=>prior[key]!==value);
 const describe=(r:Row)=>[r.enabled?'enabled':'disabled',money(r.creditLimitCentavos)+' limit',str(r.paymentTermsDays)+' payment days',str(r.gracePeriodDays)+' grace days',r.blockOnOverdue?'block overdue credit':'no overdue block'].join(', ');
 const before=prior?describe(prior)+' — '+str(prior.reason):'No published terms for this role';
 const matches=(row?:Row)=>JSON.stringify(row)===JSON.stringify(prior);
 return <>
 <p>{before}</p>
 <Input label="Credit limit (PHP)" value={limit} set={setLimit}/>
 <Input label="Payment term days" value={days} set={setDays}/>
 <Input label="Grace days" value={grace} set={setGrace}/>
 <p>Enter a nonnegative limit, whole payment days (0–365) and grace days (0–90). Zero is allowed.</p>
 <CheckCard label="Block new credit when past grace" checked={block} onChange={setBlock}/>
 <CheckCard label="Enable credit terms" checked={enabled} onChange={setEnabled}/>
 <Input label="Credit terms reason" value={reason} set={setReason}/>
 {!changed&&<p>Change at least one setting to publish a new policy.</p>}
 <PolicyReview c={c} current={matches(policy)} verify={async()=>matches((await read<Row[]>(c.branch,'erp',path)).find(r=>r.partyId===party.partyId&&r.role===role))}
 valid={valid&&changed&&!!reason.trim()&&reason.trim().length<=160}
 make={()=>{const revisionId=uid();return erp('party-credit-terms',{sourceId:revisionId,revisionId,partyId:id(party.partyId),expectedRevisionId:prior?id(prior.revisionId):null,role,...values,reason:reason.trim()});}}
 title="Publish party credit terms" review="Publish credit terms" confirm="Confirm credit terms" done={done}
 body={str(party.name)+' · '+role+'. From '+before+' to '+describe(values)+' — '+reason.trim()+'. Disabled terms do not enforce these limits.'}/>
 </>;
}
