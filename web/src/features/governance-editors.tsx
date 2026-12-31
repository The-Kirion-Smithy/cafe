import {useState} from 'react';
import {erp,uid,id,cents,type Row} from '../qualification-api';
import {useRead,useErpPages,rowId,MoreRecords,Panel,Freshness,Loading,EmptyState,Pick,Input,Btn,bounded,str,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';

type Field={key:string;label:string;type:'money'|'percent'|'integer'|'quantity'|'boolean'|'select'|'text';min?:number;max?:number;optional?:boolean;options?:[string,string][]};
type Spec={name:string;category:'cash'|'pos'|'inventory'|'finance';description:string;path:string;read:string;grant:string;readGrant:string;feature?:string;fields:Field[];selector?:'company'|'supplier'|'channel'};
const money=(key:string,label:string,optional=false):Field=>({key,label,type:'money',optional});
const percent=(key:string,label:string,max=100):Field=>({key,label,type:'percent',min:0,max});
const integer=(key:string,label:string,max=10000):Field=>({key,label,type:'integer',min:0,max});
const enabled:Field={key:'enabled',label:'Enabled',type:'boolean'};
export const GOVERNANCE_SPECS:Spec[]=[
 {name:'Cash discrepancy policy',category:'cash',description:'Sets minor cash variance tolerance and the threshold requiring a written investigation.',path:'discrepancy-policy',read:'discrepancy-policies',grant:'approve-cash-operation',readGrant:'approve-cash-operation',feature:'sales',fields:[money('minorThresholdCentavos','Minor difference threshold (PHP)'),money('investigationThresholdCentavos','Investigation threshold (PHP)'),enabled]},
 {name:'Discount rules & caps',category:'pos',description:'Controls maximum combined percentage/peso discounts and manager approval thresholds.',path:'discount-governance',read:'discount-governances',grant:'approve-cash-operation',readGrant:'approve-cash-operation',feature:'sales',fields:[percent('maxCombinedBps','Maximum combined discount (%)'),money('maxCombinedCentavos','Maximum combined discount cap (PHP, optional)',true),money('minSellingPriceCentavos','Minimum selling price (PHP)'),{key:'allowStackingDefault',label:'Allow discount stacking',type:'boolean'},money('discretionaryApprovalThresholdCentavos','Manager approval threshold (PHP)'),enabled]},
 {name:'Customer credit orders',category:'pos',description:'Maximum unpaid credit order amount allowed to enter kitchen preparation.',path:'credit-prep-policy',read:'credit-prep-policies',grant:'approve-cash-operation',readGrant:'approve-cash-operation',feature:'sales',fields:[money('maxOrderCreditCentavos','Maximum credit per order (PHP)'),enabled]},
 {name:'Purchasing & receiving tolerances',category:'inventory',description:'Sets direct petty-cash buying limit and supplier delivery/invoice variance tolerances.',path:'procurement-policy',read:'procurement-policies',grant:'approve_finance',readGrant:'procurement_read',selector:'supplier',fields:[money('directPurchaseLimitCentavos','Direct purchase limit (PHP)'),percent('receivingQtyToleranceBps','Receiving quantity tolerance (%)'),percent('receivingPriceToleranceBps','Receiving price tolerance (%)'),{key:'threeWayMatchMode',label:'Invoice matching mode',type:'select',options:[['Strict','Strict matching'],['Tolerance','Tolerance-controlled matching'],['SimplifiedDirect','Simplified direct matching']]},money('invoiceVarianceToleranceCentavos','Invoice variance tolerance (PHP)'),enabled]},
 {name:'Stock adjustment limits',category:'inventory',description:'Maximum waste or stock adjustment a staff member can post before manager review.',path:'stock-adjustment-policy',read:'stock-adjustment-policies',grant:'approve_finance',readGrant:'stock_read',fields:[{key:'maxSelfAdjustQty',label:'Self-adjustment quantity limit (base units)',type:'quantity'},money('maxSelfAdjustCentavos','Self-adjustment value limit (PHP)'),{key:'investigationQty',label:'Investigation quantity threshold (base units)',type:'quantity'},money('investigationCentavos','Investigation value threshold (PHP)'),enabled]},
 {name:'Digital payout & settlement fees',category:'finance',description:'Links GCash/Maya/Card/Bank settlement accounts, payout delay days, and merchant fees.',path:'merchant-settlement-policy',read:'merchant-settlement-policies',grant:'approve_finance',readGrant:'finance_read',selector:'channel',fields:[{key:'clearingAccountId',label:'Clearing account',type:'select'},{key:'settlementAccountId',label:'Settlement account',type:'select'},{key:'feeExpenseAccountId',label:'Fee expense account',type:'select'},integer('settlementDelayDays','Settlement delay (days)',30),percent('feeBasisPoints','Merchant fee (%)'),money('fixedFeeCentavos','Fixed fee (PHP)'),{key:'feeRoundingMode',label:'Fee rounding',type:'select',options:[['HALF_UP','Half up'],['FLOOR','Round down'],['CEILING','Round up']]},money('varianceToleranceCentavos','Variance tolerance (PHP)'),enabled]},
 {name:'Company policy defaults',category:'finance',description:'Set or lock default operational settings across branches.',path:'company-policy-default',read:'branch-policies',grant:'approve_finance',readGrant:'stock_read',selector:'company',fields:[{key:'value',label:'Company default value',type:'text'},{key:'locked',label:'Lock branch overrides',type:'boolean'}]},
];
export function policyValue(field:Field,value:string|boolean):unknown{
 if(field.type==='boolean')return value===true;
 const text=String(value).trim();if(!text){if(field.optional)return null;throw Error('Enter '+field.label.toLowerCase().replace(/\(php/g,'(PHP')+'.');}
 if(field.type==='money')return cents(text);
 if(field.type==='percent'){if(!/^\d{1,3}(?:\.\d{1,2})?$/.test(text))throw Error('Enter a percentage between 0 and '+(field.max??100)+' for '+field.label.toLowerCase()+'.');const pct=Number(text);if(!Number.isFinite(pct)||pct<(field.min??0)||pct>(field.max??100))throw Error('Percentage must be between '+(field.min??0)+'% and '+(field.max??100)+'%.');return Math.round(pct*100);}
 if(field.type==='integer'){if(!/^\d+$/.test(text))throw Error('Enter a whole nonnegative number for '+field.label.toLowerCase()+'.');const n=Number(text);if(!Number.isSafeInteger(n)||n<(field.min??0)||n>(field.max??Number.MAX_SAFE_INTEGER))throw Error('Review the allowed range for '+field.label.toLowerCase()+'.');return n;}
 if(field.type==='quantity'){if(!/^\d{1,8}(?:\.\d{1,6})?$/.test(text))throw Error('Enter a nonnegative base-unit quantity.');return Number(text);}
 if(field.options&&!field.options.some(([v])=>v===text))throw Error('Choose a supported '+field.label.toLowerCase()+'.');
 return text;
}
function formatFieldValue(field:Field,row:Row):string{
 const v=row[field.key];
 if(v===undefined||v===null)return '—';
 if(field.type==='boolean')return v===true?'Yes':'No';
 if(field.type==='money'&&typeof v==='number')return `₱${(v/100).toLocaleString('en-PH',{minimumFractionDigits:2,maximumFractionDigits:2})}`;
 if(field.type==='percent'&&typeof v==='number')return `${(v/100).toFixed(v%100===0?0:2)}%`;
 if(field.options){const found=field.options.find(([val])=>val===v);if(found)return found[1];}
 return str(v);
}
function PolicyEditor({c,spec}:{c:Context;spec:Spec}){
 const q=useRead<Row[]>(c,'erp',spec.read,spec.readGrant,false,spec.feature??'erp');
 const parties=useErpPages(c,spec.selector==='supplier'?'parties':'','party_read',rowId('partyId'));
 const accounts=useErpPages(c,spec.path==='merchant-settlement-policy'?'accounts':'','journal_read',rowId('accountId'));
 const [selector,setSelector]=useState(spec.selector==='channel'?'GCASH':''),[open,setOpen]=useState(false),[draft,setDraft]=useState<Record<string,string|boolean>>({}),[expected,setExpected]=useState<string|null>(null),[why,setWhy]=useState('');
 const current=spec.selector==='company'?q.data?.find(r=>r.policyKey===selector):spec.selector==='supplier'?q.data?.find(r=>(r.supplierId??'')===selector):spec.selector==='channel'?q.data?.find(r=>r.channel===selector):q.data?.[0];
 const scopeReady=!spec.selector||spec.selector==='supplier'||!!selector;
 const readReady=q.current&&!q.error&&!!q.data&&(spec.selector!=='supplier'||parties.current&&!parties.error)&&(spec.path!=='merchant-settlement-policy'||accounts.current&&!accounts.error);
 function edit(){
  const d:Record<string,string|boolean>={};
  for(const f of spec.fields){
   const v=current?.[f.key];
   d[f.key]=f.type==='boolean'?v===true
    :f.type==='money'&&typeof v==='number'?(v/100).toFixed(2)
    :f.type==='percent'&&typeof v==='number'?String(v/100)
    :v==null?'':String(v);
  }
  if(spec.selector==='company'){
   let v:unknown=str(current?.defaultValueJson);
   try{v=JSON.parse(str(current?.defaultValueJson));}catch{}
   d.value=typeof v==='boolean'?v:String(v??'');
   d.locked=current?.centrallyLocked===true;
  }
  setDraft(d);setExpected((spec.selector==='company'?current?.companyRevisionId:current?.revisionId) as string??null);setWhy(`Update ${spec.name.toLowerCase()}`);setOpen(true);
 }
 function command():Row{
  if(!readReady||!scopeReady)throw Error('Refresh authoritative policy and prerequisite records first.');
  const now=(spec.selector==='company'?current?.companyRevisionId:current?.revisionId)??null;if(now!==expected)throw Error('Policy revision changed. Close and review the current policy again.');
  const body:Row={revisionId:uid(),expectedRevisionId:expected,reason:bounded(why,160)};
  for(const f of spec.fields){
   if(spec.selector==='company'&&f.key==='value'&&selector==='require_table_for_dine_in_draft'){body[f.key]=draft[f.key]===true;continue;}
   body[f.key]=policyValue(f,draft[f.key]??'');
  }
  if(spec.selector==='company'){
   body.policyKey=selector;let v:unknown=body.value;delete body.value;
   if(selector==='require_table_for_dine_in_draft'){v=v===true||v==='true';}
   else if(selector!=='receipt_footer_note'){if(!/^\d+$/.test(String(v)))throw Error('Enter a whole number for this company default.');v=Number(v);}
   body.valueJson=JSON.stringify(v);
  }
  if(spec.selector==='supplier')body.supplierId=selector?id(selector):null;
  if(spec.selector==='channel')body.channel=selector;
  if(spec.path==='stock-adjustment-policy'&&(Number(body.investigationQty)<Number(body.maxSelfAdjustQty)||Number(body.investigationCentavos)<Number(body.maxSelfAdjustCentavos)))throw Error('Investigation thresholds must not be below self-adjustment thresholds.');
  if(spec.path==='discrepancy-policy'&&Number(body.investigationThresholdCentavos)<Number(body.minorThresholdCentavos))throw Error('Investigation threshold must not be below the minor threshold.');
  return body;
 }
 let valid=false,validation='';try{if(open&&why.trim()){command();valid=true;}}catch(e){validation=e instanceof Error?e.message:'Review policy values.';}
 if(!c.grant(spec.feature??'erp',spec.grant))return null;
 return <Panel title={spec.name} subtitle={spec.description}><Freshness q={q}/>
  {spec.selector==='company'&&<Pick label="Company default policy" rows={q.data??[]} field="policyKey" display={r=>str(r.label)} value={selector} set={setSelector}/>}
  {spec.selector==='supplier'&&<label>Procurement supplier<select aria-label="Procurement supplier" value={selector} onChange={e=>setSelector(e.target.value)}><option value="">Branch default for suppliers</option>{(parties.data??[]).filter(r=>r.supplier===true&&r.active===true).map(r=><option key={str(r.partyId)} value={str(r.partyId)}>{str(r.name)}</option>)}</select></label>}
  {spec.selector==='channel'&&<label>Settlement channel<select aria-label="Settlement channel" value={selector} onChange={e=>setSelector(e.target.value)}>{['GCASH','MAYA','CARD','BANK'].map(v=><option key={v}>{v}</option>)}</select></label>}
  {spec.selector==='supplier'&&<MoreRecords label="Suppliers" q={parties} busy={c.busy}/>}{spec.path==='merchant-settlement-policy'&&<MoreRecords label="Accounts" q={accounts} busy={c.busy}/>}
  {q.data&&readReady?(
   current?(
    spec.selector==='company'?(
     <dl className="report-detail" style={{margin:'8px 0'}}>
      <div><dt>Current default</dt><dd>{str(current.defaultValueJson)}</dd></div>
      <div><dt>Branch override locked</dt><dd>{current.centrallyLocked===true?'Yes (locked)':'No (branch can customize)'}</dd></div>
     </dl>
    ):(
     <dl className="report-detail" style={{margin:'8px 0'}}>
      {spec.fields.filter(f=>f.type!=='select'||!!f.options).map(f=>(
       <div key={f.key}><dt>{f.label}</dt><dd>{formatFieldValue(f,current)}</dd></div>
      ))}
     </dl>
    )
   ):<p className="muted">No custom policy saved for this selection yet — branch defaults apply.</p>
  ):<Loading q={q}/>}
  <button type="button" className="secondary" disabled={c.busy||!readReady||!scopeReady} onClick={edit}>Edit {spec.name.toLowerCase()}</button>
  {!readReady&&<p role="status">Current policy and prerequisite reads are loading…</p>}
  <Dialog open={open} onClose={()=>setOpen(false)} title={'Edit '+spec.name.toLowerCase()} variant="drawer-right"><div className="form-stack"><p className="muted">{spec.selector==='company'?'Company defaults apply across branches unless overridden where allowed.':'Publishing updates future decisions only and does not record a cash or stock movement.'}</p>
   {spec.fields.map(f=>{
    if(spec.selector==='company'&&f.key==='value'&&selector==='require_table_for_dine_in_draft'){
     return <label key={f.key}><input type="checkbox" checked={draft[f.key]===true} onChange={e=>setDraft(d=>({...d,[f.key]:e.target.checked}))}/> Require table number on dine-in drafts</label>;
    }
    return f.type==='boolean'
     ?<label key={f.key}><input type="checkbox" checked={draft[f.key]===true} onChange={e=>setDraft(d=>({...d,[f.key]:e.target.checked}))}/> {f.label}</label>
     :f.type==='select'
      ?<label key={f.key}>{f.label}<select aria-label={f.label} value={String(draft[f.key]??'')} onChange={e=>setDraft(d=>({...d,[f.key]:e.target.value}))}><option value="">Select…</option>{(f.options??(accounts.data??[]).filter(a=>a.active===true).map(a=>[str(a.accountId),str(a.code)] as [string,string])).map(([v,label])=><option key={v} value={v}>{label}</option>)}</select></label>
      :<Input key={f.key} label={f.label} value={String(draft[f.key]??'')} set={v=>setDraft(d=>({...d,[f.key]:v}))} inputMode={f.type==='money'||f.type==='percent'||f.type==='quantity'?'decimal':f.type==='integer'?'numeric':undefined}/>;
   })}
   <Input label="Change reason (audit note)" value={why} set={setWhy}/>
   {validation&&<p role="alert">{validation}</p>}<Btn disabled={c.busy||!valid} onClick={()=>void c.run(()=>erp(spec.path,command()),{title:`Saved ${spec.name.toLowerCase()}`,onSuccess:()=>setOpen(false)})}>Save policy</Btn>
  </div></Dialog>
 </Panel>;
}
export function GovernanceEditors(c:Context){return <div className="thermal-stack">{GOVERNANCE_SPECS.map(spec=><PolicyEditor key={spec.path} c={c} spec={spec}/>)}</div>;}
