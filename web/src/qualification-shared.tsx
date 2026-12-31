import {PolicyReview} from './features/policy-review';
import {QueueDecision} from './features/contextual-decisions';
import {operational,businessEnabled as qualification} from './qualification-mode';
import {useOperationalRecovery} from './operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {has,reason,ApiError,iam,request,change,withSessionLock,type Admin,type Effective} from './iam';
import {read,execute,sales,erp,register,uid,id,version,cents,quantity,money,businessPath,type Operation,type Row,type Receipt} from './qualification-api';
import {WorkspaceTabs} from './ui/Tabs';
import {ExportBar} from './ui/ExportBar';
import {ShiftCloseThermalPanel} from './ui/PrintControls';
import {humanStatus} from './ui/Humanize';
import type {TransactionMeta} from './ui/TransactionOutcome';
export type Props={actor:string;branch:string;branchName?:string;effective:Effective;route:string;subRoute?:string;sessionReadIdentity:string;onError:(e:unknown)=>void;onRefreshAccess?:()=>void};

export type Context=Props&{last:Receipt|null;clearLast:()=>void;scope:string;rev:number;refresh:()=>void;run:(op:()=>Operation,meta?:TransactionMeta)=>Promise<Receipt|null>;busy:boolean;submitting:boolean;grant:(m:string,a:string)=>boolean};

export const str=(x:unknown)=>typeof x==='boolean'?(x?'Yes':'No'):typeof x==='string'?x:typeof x==='number'&&Number.isFinite(x)?String(x):'—';

// Presentation only: use the already-authorized item projection, never infer or convert units.
export const baseUnit=(items:Row[]|undefined,itemId:unknown)=>{const unit=typeof itemId==='string'?items?.find(r=>r.itemId===itemId)?.baseUnit:undefined;return typeof unit==='string'&&unit.trim()?unit:undefined;};

export const stockAmount=(amount:unknown,unit:unknown)=>str(amount)==='—'?'—':str(amount)+' '+(typeof unit==='string'&&unit.trim()?unit:'(base unit unavailable)');

export const stockCells=(items:Row[]|undefined,fields:string[],itemId:(r:Row)=>unknown=r=>r.itemId)=>(r:Row,k:string)=>fields.includes(k)?stockAmount(r[k],baseUnit(items,itemId(r))):undefined;

// W02 additive read projections. Absence is unknown, not a computed financial or stock result.
export const projectionLabels:Record<string,string>={available:'Available for checked quantity',disabled:'Disabled',invalid_configuration:'Invalid configuration',missing_recipe:'Recipe revision missing',invalid_recipe:'Invalid recipe',quantity_one_not_supported:'One-unit sale unsupported',unsupported_checkout_quantity:'No supported checkout quantity',price_total_overflow:'Price total exceeds server bounds',historical_evidence_incomplete:'Historical stock journal evidence incomplete',inactive_or_missing_ingredient:'Ingredient inactive or missing',inactive_or_missing_location:'Location inactive or missing',missing_stock_key:'Stock balance missing',insufficient_stock:'Insufficient stock',ready:'Ingredient demand ready',movement_mismatch:'Stock movement mismatch',missing_mapping:'Account mapping missing',historical_mapping_ambiguous:'Historical mapping ambiguous',matched:'Matched',ledger_mismatch:'Ledger mismatch',mismatch:'Mismatch',shared_control:'Shared control — review separately'};

export const projectionLabel=(value:unknown)=>typeof value==='string'&&Object.prototype.hasOwnProperty.call(projectionLabels,value)?projectionLabels[value]:'Not evaluated';

export const movementLabel=(kind:unknown)=>kind==='Expense'?'Cash expense':kind==='CashIn'?'Cash in':kind==='CashOut'?'Cash out':kind==='Drop'?'Cash drop':str(kind);

export function useRead<T>(c:Context,m:string,p:string,grant:string,watch=false,permissionFeature=m){
 const [data,setData]=useState<T|undefined>(),[error,setError]=useState(''),[errorStatus,setErrorStatus]=useState<number|null>(null),[observed,setObserved]=useState<number|null>(null),[loadedKey,setLoadedKey]=useState(''),[loadedCtx,setLoadedCtx]=useState('');
 const granted=c.grant(permissionFeature,grant),allowed=!!p&&granted,idle=!p&&granted;
 const ctxKey=JSON.stringify([c.scope,c.sessionReadIdentity,m,p,permissionFeature,grant,allowed]);
 const readKey=JSON.stringify([ctxKey,c.rev]);
 // Immediately clear on scope, route, session, or permission revocation; keep current snapshot while same-scope c.rev reloads.
 if(loadedCtx&&loadedCtx!==ctxKey){setData(undefined);setLoadedKey('');setLoadedCtx('');setError('');setErrorStatus(null);setObserved(null);}
 useEffect(()=>{let live=true;const a=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;if(!allowed){setData(undefined);setLoadedKey('');setLoadedCtx('');setError('');setErrorStatus(null);setObserved(null);}async function load(){try{const v=await read<T>(c.branch,m,p,a.signal);if(live){setData(v);setLoadedKey(readKey);setLoadedCtx(ctxKey);setError('');setErrorStatus(null);setObserved(Date.now());}}catch(e){if(live){if(e instanceof ApiError&&(e.status===401||e.status===403))setData(undefined);setLoadedKey(readKey);setLoadedCtx(ctxKey);setError(reason(e));setErrorStatus(e instanceof ApiError?e.status:null);if(e instanceof ApiError&&e.status===401)c.onError(e);}}finally{if(live&&watch)timer=setTimeout(()=>void load(),2500);}}if(allowed)void load();return()=>{live=false;a.abort();if(timer)clearTimeout(timer);};},[c.branch,readKey,ctxKey,allowed,c.onError,watch]);
 const sameCtx=allowed&&loadedCtx===ctxKey;
 return{data:sameCtx?data:undefined,error:sameCtx?error:'',errorStatus:sameCtx?errorStatus:null,allowed,idle,observed:sameCtx?observed:null,current:sameCtx&&loadedKey===readKey};
}

// Explicitly extend an operator's loaded record window through the existing bounded list API.
export function useErpPages(c:Context,path:string,grant:string,identity:(r:Row)=>string,watch=false,permissionFeature="erp"){
 const [window,setWindow]=useState({scope:c.scope,pages:1});
 const pages=window.scope===c.scope?window.pages:1,allowed=!!path&&c.grant(permissionFeature,grant);
 const ctxKey=JSON.stringify([c.scope,c.sessionReadIdentity,path,pages,permissionFeature,allowed,path==='catalog'?c.grant('erp','stock_read'):null]);
 const readKey=JSON.stringify([ctxKey,c.rev]);
 const [snapshot,setSnapshot]=useState<{key:string;ctx:string;rows:Row[];more:boolean;observed:number}|null>(null);
 const [failure,setFailure]=useState<{key:string;ctx:string;message:string}|null>(null);
 // Discard protected snapshots on scope/permission changes, including revoke then regrant.
 if(snapshot&&snapshot.ctx!==ctxKey)setSnapshot(null);
 if(failure&&failure.ctx!==ctxKey)setFailure(null);
 useEffect(()=>{let live=true;const a=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;
  async function load(){try{
   const rows:Row[]=[],seen=new Set<string>();let more=false;
   for(let page=0;page<pages;page++){
    const result=await read<Row[]>(c.branch,'erp',path+'?limit=100&offset='+page*100,a.signal);
    if(!Array.isArray(result)||result.length>100)throw Error('Unexpected record page.');
    for(const row of result){const k=identity(row);if(!k||seen.has(k))throw Error('Record pages changed during loading. Refresh server data and try again.');seen.add(k);rows.push(row);}
    more=result.length===100;if(!more)break;
   }
   if(live){setSnapshot({key:readKey,ctx:ctxKey,rows,more,observed:Date.now()});setFailure(null);}
  }catch(e){if(live){if(e instanceof ApiError&&(e.status===401||e.status===403))setSnapshot(null);setFailure({key:readKey,ctx:ctxKey,message:reason(e)});if(e instanceof ApiError&&e.status===401)c.onError(e);}}finally{if(live&&watch&&pages===1)timer=setTimeout(()=>void load(),2500);}}
  if(allowed)void load();return()=>{live=false;a.abort();if(timer)clearTimeout(timer);};
 },[c.branch,readKey,ctxKey,allowed,c.onError,watch]);
 const sameCtx=allowed&&snapshot?.ctx===ctxKey;
 const current=sameCtx&&snapshot?.key===readKey;
 return {allowed,current,data:sameCtx?snapshot?.rows:undefined,error:allowed&&failure?.ctx===ctxKey?failure.message:'',observed:sameCtx?snapshot?.observed??null:null,more:sameCtx&&snapshot?.more===true,loadMore:()=>{if(sameCtx&&snapshot?.more)setWindow({scope:c.scope,pages:pages+1});}};
}

export const rowId=(field:string)=>(r:Row)=>id(r[field]);

export function MoreRecords({label,q,busy=false}:{label:string;q:ReturnType<typeof useErpPages>;busy?:boolean}){
 if(!q.allowed||(!q.more&&!q.error))return null;
 return <div className="panel-head">{q.error?<span role="alert" className="muted">{label}: {q.error}</span>:<span className="muted">{label}: {q.data?.length??0} loaded</span>}{q.more&&<button type="button" className="secondary compact-btn" disabled={busy} onClick={q.loadMore}>Load more {label.toLowerCase()}</button>}</div>;
}

export function Loading({q}:{q:{allowed:boolean;idle?:boolean;data:unknown;error:string}}){
 if(q.idle)return null;
 if(!q.allowed)return <p className="muted">Not enabled for your current role.</p>;
 if(q.error){
  const pairedHint=/terminal|device|custody|access denied/i.test(q.error)?' If this is a counter screen, pair this browser in Terminals & pairing first.':'';
  return <p className="muted" role="alert">{q.error}{pairedHint}</p>;
 }
 return <p className="muted">Loading…</p>;
}

export function Freshness({q}:{q:{allowed:boolean;idle?:boolean;data:unknown;error:string;observed:number|null}}){
 if(!q.allowed)return null;
 if(q.error)return <p className="data-state" role="alert">{q.error}</p>;
 if(q.idle)return <p className="muted" style={{fontSize:'13px'}}>Choose a date range above to view this report.</p>;
 return null;
}

export const registerName=(r:Row)=>typeof r.label==='string'&&r.label.trim()?r.label.trim():typeof r.name==='string'&&r.name.trim()?r.name.trim():'Unnamed register · '+str(r.drawerId).slice(0,8);

export type RowVisualState='active'|'inactive'|'low'|'out'|undefined;

export function Table({rows,cols,action,rowIdentity,tableIdentity,displayCell,rowState,emptyText='Nothing here yet.'}:{rows:Row[];cols:[string,string,boolean?][];action?:(r:Row)=>ReactNode;rowIdentity?:(r:Row)=>string;tableIdentity?:string;displayCell?:(r:Row,k:string)=>string|undefined;rowState?:(r:Row)=>RowVisualState;emptyText?:string}){
 const inferState=(r:Row):RowVisualState=>{
  if(rowState)return rowState(r);
  if(r.active===false||r.enabled===false||r.isActive===false)return 'inactive';
  return undefined;
 };
 return rows.length?<div className="table-scroll" tabIndex={0} role="region" aria-label="Scrollable records"><table data-testid={tableIdentity}><thead><tr>{cols.map(([k,l,m])=><th scope="col" key={k} className={m?'col-num':undefined}>{l}</th>)}{action&&<th scope="col">Actions</th>}</tr></thead><tbody>{rows.map((r,i)=><tr key={rowIdentity?rowIdentity(r):i} data-testid={rowIdentity?.(r)} data-row-state={inferState(r)}>{cols.map(([k,,m])=><td key={k} className={m?'cell-num':undefined}>{m?money(r[k]):(displayCell?.(r,k)??str(r[k]))}</td>)}{action&&<td>{action(r)}</td>}</tr>)}</tbody></table></div>:<p className="muted">{emptyText}</p>;
}

export function Input({label,value,set,type='text',inputMode,placeholder,min,max,autoComplete='off'}:{label:string;value:string;set:(s:string)=>void;type?:string;inputMode?:'text'|'decimal'|'numeric';placeholder?:string;min?:string;max?:string;autoComplete?:string}){return <label>{label}<input type={type} inputMode={inputMode} placeholder={placeholder} min={min} max={max} autoComplete={autoComplete} value={value} onChange={e=>set(e.target.value)}/></label>;}

export function Btn({children,onClick,disabled=false,className}:{children:ReactNode;onClick:()=>void;disabled?:boolean;className?:string}){return <button type="button" className={className??'primary'} disabled={disabled} onClick={onClick}>{children}</button>;}

export function EmptyState({title,description,message,action}:{title:string;description?:string;message?:string;action?:ReactNode}){
 const text=description??message;
 return <div role="status" className="donor-empty"><strong>{title}</strong>{text&&<p>{text}</p>}{action}</div>;
}

export function StatStrip({items}:{items:{label:string;value:string|number;hint?:string;tone?:'default'|'success'|'warning'|'danger';onClick?:()=>void}[]}){
 return <div className="stat-strip">{items.map(it=>it.onClick?(
  <button key={it.label} type="button" className="stat-card stat-card-btn" onClick={it.onClick}>
   <span className="stat-card-label">{it.label}</span>
   <strong className={'stat-card-val'+(it.tone&&it.tone!=='default'?' tone-'+it.tone:'')}>{it.value}</strong>
   {it.hint&&<span className="stat-card-hint">{it.hint}</span>}
  </button>
 ):(
  <div key={it.label} className="stat-card">
   <span className="stat-card-label">{it.label}</span>
   <strong className={'stat-card-val'+(it.tone&&it.tone!=='default'?' tone-'+it.tone:'')}>{it.value}</strong>
   {it.hint&&<span className="stat-card-hint">{it.hint}</span>}
  </div>
 ))}</div>;
}

export function Panel({title,subtitle,action,children}:{title:string;subtitle?:string;action?:ReactNode;children:ReactNode}){
 return <section className="panel" aria-label={title}><div className="panel-head"><div><h2>{title}</h2>{subtitle&&<p className="muted" style={{margin:'2px 0 0',fontSize:'13px'}}>{subtitle}</p>}</div>{action&&<div className="action-row">{action}</div>}</div>{children}</section>;
}

export function Pick({label,rows,field,display,value,set}:{label:string;rows:Row[];field:string;display:(r:Row)=>string;value:string;set:(s:string)=>void}){return <label>{label}<select aria-label={label} value={value} onChange={e=>set(e.target.value)}><option value="">Select</option>{rows.map(r=><option key={str(r[field])} value={str(r[field])}>{display(r)}</option>)}</select></label>;}

export const activeScopes=new Set<string>();

export function validOperation(v:unknown):v is Operation{if(!v||typeof v!=='object')return false;const x=v as Operation;return ['sales','erp'].includes(x.module)&&['POST','PUT'].includes(x.method)&&typeof x.path==='string'&&/^[a-z0-9.-]+(?:\/[a-f0-9-]{36})?$/.test(x.path)&&!!x.body&&typeof x.body==='object';}

export type ModifierPick={groupId:string;optionIds:string[]};


export function useModifierSelection(c:Context,variant:string){

 const modifierChoices=useRead<Row>(c,'erp',qualification&&variant?'modifier-choices/'+variant:'','menu.read',false,'sales');

 const [modifierPicks,setModifierPicks]=useState<Record<string,string[]>>({});

 useEffect(()=>{setModifierPicks({});},[variant,modifierChoices.data?.revisionId]);

 const modifierGroups=Array.isArray(modifierChoices.data?.groups)?modifierChoices.data.groups as Row[]:[];

 function selectedModifiers():{modifierRevisionId?:string;modifiers?:ModifierPick[];extra:number;suffix:string}{

  if(!qualification)return {extra:0,suffix:''};

  if(!modifierChoices.current||!modifierChoices.data)throw Error('Refresh modifier choices before adding this item.');

  if(!modifierChoices.data.revisionId)return {extra:0,suffix:''};

  let extra=0;const labels:string[]=[];

  const modifiers=modifierGroups.map(g=>{const groupId=id(g.groupId),optionIds=modifierPicks[groupId]??[],options=Array.isArray(g.options)?g.options as Row[]:[];

   if(optionIds.length<version(g.minimum)||optionIds.length>version(g.maximum))throw Error('Review selections for '+str(g.name));

   for(const optionId of optionIds){const option=options.find(x=>x.optionId===optionId);if(!option)throw Error('Refresh modifier options.');extra+=version(option.priceCentavos);labels.push(str(g.name)+': '+str(option.name));if(!Number.isSafeInteger(extra))throw Error('Modifier total outside browser range.');}

   return {groupId,optionIds};});

  return {modifierRevisionId:id(modifierChoices.data.revisionId),modifiers,extra,suffix:labels.length?' — '+labels.join(', '):''};

 }

 return {choices:modifierChoices,groups:modifierGroups,picks:modifierPicks,setPicks:setModifierPicks,selected:selectedModifiers};

}


export function ModifierFields({selection}:{selection:ReturnType<typeof useModifierSelection>}){

 const {choices:modifierChoices,groups:modifierGroups,picks:modifierPicks,setPicks:setModifierPicks}=selection;

 return <section aria-label="Product modifiers"><Freshness q={modifierChoices}/>{modifierGroups.map(g=><fieldset key={id(g.groupId)}><legend>{str(g.name)} · choose {str(g.minimum)}–{str(g.maximum)}</legend>{(Array.isArray(g.options)?g.options as Row[]:[]).map(o=><label key={id(o.optionId)}><input type="checkbox" checked={(modifierPicks[id(g.groupId)]??[]).includes(id(o.optionId))} onChange={e=>setModifierPicks(previous=>{const group=id(g.groupId),option=id(o.optionId),prior=previous[group]??[];return {...previous,[group]:e.target.checked?[...prior,option]:prior.filter(x=>x!==option)};})}/>{str(o.name)} · +{money(o.priceCentavos)}</label>)}</fieldset>)}{!!modifierChoices.data?.revisionId&&<p>The server validates the selected modifier revision, price and ingredient stock with the entire order or booking promise.</p>}</section>;

}

export function Receivables(c:Context){
 const policy=useRead<Row|null>(c,'erp','credit-policy','finance_read',true),parties=useRead<Row[]>(c,'erp','parties','party_read'),requests=useRead<Row[]>(c,'erp','credit-requests','ar_originate',true),queue=useRead<Row[]>(c,'erp','credit-approval-queue','approve_finance',true),invoices=useRead<Row[]>(c,'erp','credit-invoices','finance_read',true),documents=useRead<Row[]>(c,'erp','documents','finance_read',true);
 const [customer,setCustomer]=useState(''),[reference,setReference]=useState(''),[amount,setAmount]=useState(''),[reasonText,setReasonText]=useState(''),[date,setDate]=useState(''),[doc,setDoc]=useState(''),[collection,setCollection]=useState(''),[paidDate,setPaidDate]=useState('');
 const [policyRef,setPolicyRef]=useState(''),[policyLimit,setPolicyLimit]=useState(''),[policyEnabled,setPolicyEnabled]=useState(true);
 const customers=(parties.data??[]).filter(r=>r.customer===true&&r.active===true);
 const customerName=(v:unknown)=>str(customers.find(r=>r.partyId===v)?.name??(typeof v==='string'?v.slice(0,8):v));
 const selected=documents.data?.find(r=>r.documentId===doc&&r.kind==='AR');
 const businessDate=(x:string)=>{if(!/^\d{4}-\d{2}-\d{2}$/.test(x))throw Error('Select the actual business date.');return x;};
 const creditRows=(rows:Row[])=>rows.map(r=>{const command=r.command as Row;return {...r,customer:customerName(command.customerId),reference:command.reference,amountCentavos:command.amountCentavos,reason:command.reason,businessDate:command.businessDate,policyVersion:command.expectedPolicyVersion};});
 return <>{(requests.allowed||queue.allowed||invoices.allowed||c.grant('erp','approve_finance'))&&<Panel title="Documented receivables"><p>Non-fiscal AR only. This does not mark a Sales order paid or authorize physical cash collection.</p>{policy.allowed&&(policy.data===undefined?<Loading q={policy}/>:policy.data?.enabled===true?<p>Approved policy: {str(policy.data.policyReference)} · limit {money(policy.data.maxCustomerOutstandingCentavos)} · version {str(policy.data.version)}</p>:<p role="status">No enabled credit policy. Origination unavailable.</p>)}
 {c.grant('erp','approve_finance')&&<div className="form-stack"><h3>Configure customer credit policy</h3><Input label="Credit policy reference" value={policyRef} set={setPolicyRef} placeholder={policy.data?str(policy.data.policyReference):'e.g. M01 Customer Credit Policy'}/><Input label="Max customer outstanding (PHP)" value={policyLimit} set={setPolicyLimit} inputMode="decimal" placeholder="5000.00"/><label><input type="checkbox" checked={policyEnabled} onChange={e=>setPolicyEnabled(e.target.checked)}/> Enable customer credit origination</label><Btn disabled={c.busy||!policyRef.trim()||!policyLimit.trim()} onClick={()=>c.run(()=>erp('credit-policy',{expectedVersion:policy.data?version(policy.data.version):null,enabled:policyEnabled,maxCustomerOutstandingCentavos:cents(policyLimit),policyReference:bounded(policyRef,200)}))}>Publish credit policy</Btn></div>}
 {requests.allowed&&<><div className="form-stack"><Pick label="AR customer" rows={customers} field="partyId" display={r=>str(r.name)} value={customer} set={setCustomer}/><Input label="AR document reference" value={reference} set={setReference}/><Input label="AR amount (PHP)" value={amount} set={setAmount}/><Input label="AR business date" type="date" value={date} set={setDate}/><Input label="AR reason" value={reasonText} set={setReasonText}/><Btn disabled={c.busy||policy.data?.enabled!==true||!customer||!reference.trim()||!reasonText.trim()||!date} onClick={()=>void c.run(()=>erp('request-receivable',{command:{sourceId:uid(),documentId:uid(),customerId:id(customer),reference:reference.trim(),amountCentavos:cents(amount),expectedPolicyVersion:version(policy.data?.version),approvalId:uid(),reason:reasonText.trim(),businessDate:businessDate(date)}}),{title:'Request customer receivable',onSuccess:()=>{setReference('');setAmount('');setReasonText('');}})}>Request receivable approval</Btn></div><section aria-label="My credit requests"><h3>My credit requests</h3>{requests.data?<Table rows={creditRows(requests.data)} cols={[['customer','Customer'],['reference','Reference'],['amountCentavos','Amount',true],['state','State'],['expiresAt','Expires']]} action={r=>r.state==='approved'?<Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('originate-receivable',r.command as Row),{title:'Originate approved receivable',critical:true,confirmTitle:`Originate receivable for ${str(r.customer)} (${money(r.amountCentavos)})?`,confirmBody:'Creates the independently approved non-fiscal receivable document on the customer ledger.',confirmLabel:'Originate receivable'})}>Originate approved receivable</Btn>:null}/>:<Loading q={requests}/>}</section></>}
 {queue.allowed&&<><section aria-label="Independent credit approval queue"><h3>Independent credit approval queue</h3>{queue.data?<Table rows={creditRows(queue.data)} cols={[['customer','Customer'],['reference','Reference'],['amountCentavos','Amount',true],['businessDate','Business date'],['policyVersion','Policy version'],['reason','Reason'],['state','State']]} action={r=>r.state==='pending'?<div className="action-row"><QueueDecision c={c} row={r} kind="overdue" current={original=>parties.current&&!parties.error&&customers.some(p=>p.partyId===(original.command as Row).customerId&&p.name===original.customer)&&queue.current&&!queue.error&&!!queue.data?.some(q=>q.requestedBy===original.requestedBy&&JSON.stringify(q.command)===JSON.stringify(original.command)&&q.state==='pending')}/><Btn disabled={c.busy} onClick={()=>void c.run(()=>erp('approve-receivable',{requesterId:id(r.requestedBy),command:r.command}),{title:'Approve customer receivable',critical:true,confirmTitle:`Approve receivable for ${str(r.customer)} (${money(r.amountCentavos)})?`,confirmBody:'Authorizes origination under the active customer credit policy.',confirmLabel:'Approve receivable'})}>Approve receivable</Btn></div>:null}/>:<Loading q={queue}/>}</section></>}
 {invoices.allowed&&<><section aria-label="Receivable invoices"><h3>Receivable invoices</h3>{invoices.data?<Table rows={invoices.data.map(r=>({...r,customer:customerName(r.customerId)}))} cols={[['customer','Customer'],['reference','Reference'],['principalCentavos','Principal',true],['outstandingCentavos','Outstanding',true],['businessDate','Date']]}/>:<Loading q={invoices}/>}</section></>}
 {documents.allowed&&c.grant('erp','settle_document')&&<div className="form-stack"><h3>Record documented AR collection</h3><p>Ledger allocation of independently documented receipt only; not a POS cash movement, drawer custody or bank settlement.</p><Pick label="AR open document" rows={(documents.data??[]).filter(r=>r.kind==='AR'&&typeof r.outstandingCentavos==='number'&&r.outstandingCentavos>0)} field="documentId" display={r=>customerName(r.partyId)+' · '+money(r.outstandingCentavos)} value={doc} set={setDoc}/><Input label="AR collection amount (PHP)" value={collection} set={setCollection}/><Input label="Actual AR paid date" type="date" value={paidDate} set={setPaidDate}/><Btn disabled={c.busy||!selected||!paidDate} onClick={()=>void c.run(()=>erp('allocate',{allocationId:uid(),documentId:id(selected?.documentId),partyId:id(selected?.partyId),kind:2,amountCentavos:cents(collection),expectedVersion:version(selected?.version),actualPaidDate:businessDate(paidDate)}),{title:'Record customer collection',critical:true,confirmTitle:`Record ${collection} PHP collection?`,confirmBody:'Allocates the documented receipt to the selected receivable. Does not attest physical drawer cash.',confirmLabel:'Record collection',onSuccess:()=>{setCollection('');}})}>Record AR allocation</Btn></div>}</Panel>}</>;
}

export function manilaDate(v:unknown){if(typeof v!=='string'||!Number.isFinite(Date.parse(v)))return 'Unavailable';return new Intl.DateTimeFormat('en-PH',{timeZone:'Asia/Manila',dateStyle:'medium',timeStyle:'short'}).format(new Date(v));}

export function bounded(v:string,max:number){const x=v.trim();if(!x||x.length>max)throw Error('Required text must be at most '+max+' characters.');return x;}

export const businessDate=(value:string)=>{if(!/^\d{4}-\d{2}-\d{2}$/.test(value))throw new Error('Select the actual business date.');return value;};

export function CashierExpenseRequests(c:Context&{mode?:'cashier'|'manager'}){
 const isCashierMode=c.mode==='cashier';
 const showManagerPolicies=!isCashierMode;
 const manager=c.grant('sales','approve-cash-operation')&&showManagerPolicies,permission=c.grant('sales','approve-cash-operation')?'approve-cash-operation':'shift.read';
 const [offset,setOffset]=useState(0),[categoryOffset,setCategoryOffset]=useState(0);
 const requests=useRead<Row[]>(c,'erp','expense-requests?limit=50&offset='+offset,permission,true,'sales');
 const categories=useRead<Row[]>(c,'erp','expense-categories?limit=50&offset='+categoryOffset,permission,manager,'sales');
 const shift=useRead<Row|null>(c,'sales',isCashierMode&&c.grant('sales','drawer-operation-complete')?'current-shift':'','shift.read',true);
 const risks=useRead<Row[]>(c,'erp','expense-category-risks',permission,true,'sales');
 const allowances=useRead<Row[]>(c,'erp','expense-allowances',permission,false,'sales');
 const schedules=useRead<Row[]>(c,'erp','daily-expense-schedules',permission,false,'sales');
 const carries=useRead<Row[]>(c,'erp','daily-expense-carry',permission,true,'sales');
 const openingPolicies=useRead<Row[]>(c,'erp','opening-float-policies',permission,false,'sales');
 const closingPolicies=useRead<Row[]>(c,'erp','closing-disposition-policies',permission,false,'sales');
 const closingDrops=useRead<Row[]>(c,'erp',manager?'closing-drop-queue':'','approve-cash-operation',true,'sales');
 const registers=useRead<Row[]>(c,'erp',manager?'opening-registers':'','approve-cash-operation',false,'sales');
 const [allowanceScope,setAllowanceScope]=useState('Daily'),[allowanceAmount,setAllowanceAmount]=useState(''),[allowanceReason,setAllowanceReason]=useState('');
 const [scheduleAmount,setScheduleAmount]=useState(''),[scheduleDescription,setScheduleDescription]=useState(''),[scheduleReason,setScheduleReason]=useState(''),[scheduleEnabled,setScheduleEnabled]=useState(true),[scheduled,setScheduled]=useState(false);
 const [openingExpected,setOpeningExpected]=useState<string|null>(null),[closingExpected,setClosingExpected]=useState<string|null>(null);
 const [openingMode,setOpeningMode]=useState('FixedFloat'),[allowAdditional,setAllowAdditional]=useState(false),[openingDrawer,setOpeningDrawer]=useState(''),[openingAmount,setOpeningAmount]=useState(''),[openingReason,setOpeningReason]=useState(''),[openingEnabled,setOpeningEnabled]=useState(true);
 const [closingDrawer,setClosingDrawer]=useState(''),[closingMode,setClosingMode]=useState('FullTurnover'),[closingRetained,setClosingRetained]=useState('0.00'),[closingReason,setClosingReason]=useState(''),[closingEnabled,setClosingEnabled]=useState(true),[dropReference,setDropReference]=useState('');
 const [riskCategory,selectRisk]=useState('');
 const activeCategories=(categories.data??[]).filter(r=>r.retired===false);
 const riskTarget=activeCategories.find(r=>r.categoryId===riskCategory);
 const [categoryName,setCategoryName]=useState(''),[category,setCategory]=useState(''),[description,setDescription]=useState(''),[evidence,setEvidence]=useState(''),[amount,setAmount]=useState(''),[selected,setSelected]=useState(''),[why,setWhy]=useState('');
 const [carryId,setCarryId]=useState('');
 const row=requests.data?.find(r=>r.requestId===selected);
 const mine=!!row&&row.requestedBy===c.actor&&row.shiftId===shift.data?.shiftId;
 const currentSchedule=schedules.data?.find(x=>x.categoryId===category);
 const carry=carries.data?.find(x=>x.requestId===carryId&&x.categoryId===category);
 const carryMatches=!carry||!!currentSchedule&&(carry.amountCentavos===currentSchedule.amountCentavos&&carry.description===currentSchedule.description);
 const currentDay=str(shift.data?.businessDate);
 const scheduleAlreadyRequested=!!currentSchedule&&currentSchedule.lastRequestedBusinessDate===currentDay;
 const custody=()=>{const sh=shift.current?shift.data:null;if(!sh||sh.state!=='Open')throw Error('Refresh the current open custody first.');return {shiftId:id(sh.shiftId),terminalId:id(sh.terminalId),epoch:version(sh.epoch),version:version(sh.version)};};
 const drawerLabel=(did:unknown)=>{const reg=registers.data?.find(r=>r.drawerId===did);return reg?registerName(reg):'Register '+str(did).slice(0,6).toUpperCase();};
 const catLabel=(cid:unknown)=>str(categories.data?.find(r=>r.categoryId===cid)?.name??('Category '+str(cid).slice(0,6).toUpperCase()));
 return <Panel title={showManagerPolicies?'Cashier expenses & branch review':'Own-shift expenses'} subtitle={showManagerPolicies?'Review branch expense requests, drop receipts, and expense categories':'Submit petty cash expense requests for your active shift'}><Freshness q={requests}/>{shift.allowed&&<Freshness q={shift}/>}
 <section aria-label="Expense category risk guidance"><h3>Expense category risk</h3><Freshness q={risks}/>{risks.current&&!risks.error&&risks.data?<>{risks.data.length?<Table rows={risks.data.map(r=>({...r,categoryName:catLabel(r.categoryId),riskLabel:r.highRisk===true?'High risk — independent review required':'Standard category review'}))} cols={[["categoryName","Category"],["riskLabel","Review level"],["reason","Policy reason"]]}/>:<p>No explicit risk policy is recorded. Normal server approval and allowance checks still apply.</p>}<p>Risk guidance never approves an expense or permits a second physical movement.</p></>:<Loading q={risks}/>}</section>
 {manager&&<details style={{marginBottom:'10px'}}><summary style={{cursor:'pointer',fontWeight:600,padding:'6px 0'}}>Configure expense categories, allowances &amp; register float/closing policies</summary><div className="form-stack" style={{marginTop:'8px'}}>
 <div className="form-stack"><Input label="New expense category" value={categoryName} set={setCategoryName}/><Btn disabled={c.busy||!categoryName.trim()} onClick={()=>c.run(()=>erp('expense-category',{categoryId:uid(),name:bounded(categoryName,160)}))}>Publish expense category</Btn></div>
 <div className="form-stack"><h3>Category risk policy</h3>
 <Pick label="Policy expense category" rows={activeCategories} field="categoryId" display={r=>str(r.name)} value={riskCategory} set={v=>{selectRisk(v);setCategory(v);}}/>
 {riskTarget&&risks.data&&categories.current&&risks.current&&!categories.error&&!risks.error?
 <RiskEditor key={JSON.stringify([c.sessionReadIdentity,riskCategory,categoryOffset])} c={c} target={riskTarget} offset={categoryOffset}
 policy={risks.data.find(r=>r.categoryId===riskCategory)} done={()=>selectRisk('')}/>:
 riskCategory&&<p role="status">Select an active category with current risk information.</p>}</div>
 <div className="form-stack"><h3>Register opening float policy</h3><p>Choose the register to review its current policy. If it changes while editing, select another register and return before publishing.</p><p className="muted">Choose fixed cash, an independently verified prior-shift transfer, or either source. Additional funding requires a separate independent authorization.</p><Pick label="Opening register" rows={(registers.data??[]).filter(r=>r.enabled===true)} field="drawerId" display={registerName} value={openingDrawer} set={v=>{setOpeningDrawer(v);const p=openingPolicies.data?.find(x=>x.drawerId===v);setOpeningExpected(typeof p?.revisionId==='string'?p.revisionId:null);setOpeningMode(str(p?.fundingMode??'FixedFloat'));setAllowAdditional(p?.allowAdditionalFunding===true);setOpeningAmount(typeof p?.amountCentavos==='number'?(p.amountCentavos/100).toFixed(2):'');setOpeningEnabled(p?.enabled===true);}}/><label>Opening funding mode<select aria-label="Opening funding mode" value={openingMode} onChange={e=>setOpeningMode(e.target.value)}><option value="FixedFloat">Fixed float</option><option value="PriorShiftTransfer">Prior shift transfer</option><option value="Hybrid">Fixed float or prior transfer</option></select></label><label><input type="checkbox" checked={allowAdditional} onChange={e=>setAllowAdditional(e.target.checked)}/> Allow independently approved additional funding</label><Input label="Fixed opening float (PHP)" value={openingAmount} set={setOpeningAmount}/><Input label="Opening policy reason" value={openingReason} set={setOpeningReason}/><label><input type="checkbox" checked={openingEnabled} onChange={e=>setOpeningEnabled(e.target.checked)}/> Enabled</label><Btn disabled={c.busy||!openingPolicies.current||!!openingPolicies.error||((openingPolicies.data??[]).find(x=>x.drawerId===openingDrawer)?.revisionId??null)!==openingExpected||!openingDrawer||!openingAmount.trim()||!openingReason.trim()} onClick={()=>c.run(()=>{const prior=openingPolicies.data?.find(x=>x.drawerId===openingDrawer);return erp('opening-float-policy',{revisionId:uid(),drawerId:id(openingDrawer),expectedRevisionId:prior?id(prior.revisionId):null,amountCentavos:cents(openingAmount),fundingMode:openingMode,allowAdditionalFunding:allowAdditional,enabled:openingEnabled,reason:bounded(openingReason,160)});},{title:'Publish opening funding policy',critical:true,confirmTitle:'Publish opening funding policy?',confirmBody:'Changes future shift opening prerequisites. No cash movement is recorded.',confirmLabel:'Publish opening policy',onSuccess:()=>setOpeningDrawer('')})}>Save opening float policy</Btn></div>
 {(openingPolicies.data??[]).length>0&&<Table rows={(openingPolicies.data??[]).map(r=>({...r,drawerLabel:drawerLabel(r.drawerId)}))} cols={[["drawerLabel","Register"],["amountCentavos","Fixed float",true],["enabled","Enabled"],["reason","Reason"]]}/>}
 <div className="form-stack"><h3>Closing disposition policy</h3><p className="muted">Choose zero-cash turnover, retained float, independently verified next-shift transfer or a documented treasury deposit. Server custody prerequisites remain mandatory.</p><Pick label="Closing register" rows={(registers.data??[]).filter(r=>r.enabled===true)} field="drawerId" display={registerName} value={closingDrawer} set={v=>{setClosingDrawer(v);const p=closingPolicies.data?.find(x=>x.drawerId===v);setClosingExpected(typeof p?.revisionId==='string'?p.revisionId:null);setClosingMode(str(p?.mode??'FullTurnover'));setClosingRetained(typeof p?.retainedFloatCentavos==='number'?(p.retainedFloatCentavos/100).toFixed(2):'');setClosingEnabled(p?.enabled===true);}}/><label>Closing disposition mode<select aria-label="Closing disposition mode" value={closingMode} onChange={e=>setClosingMode(e.target.value)}><option value="FullTurnover">Full turnover (zero retained)</option><option value="RetainedFloat">Retained float (keep float)</option><option value="NextShiftTransfer">Verified next-shift transfer</option><option value="TreasuryDeposit">Treasury deposit</option></select></label>{closingMode==='RetainedFloat'&&<Input label="Retained float (PHP)" value={closingRetained} set={setClosingRetained}/>}<Input label="Closing policy reason" value={closingReason} set={setClosingReason}/><label><input type="checkbox" checked={closingEnabled} onChange={e=>setClosingEnabled(e.target.checked)}/> Enabled</label><Btn disabled={c.busy||!closingPolicies.current||!!closingPolicies.error||((closingPolicies.data??[]).find(x=>x.drawerId===closingDrawer)?.revisionId??null)!==closingExpected||!closingDrawer||!closingReason.trim()||(closingMode==='RetainedFloat'&&!closingRetained.trim())} onClick={()=>c.run(()=>{const prior=closingPolicies.data?.find(x=>x.drawerId===closingDrawer);return erp('closing-disposition-policy',{revisionId:uid(),drawerId:id(closingDrawer),expectedRevisionId:prior?id(prior.revisionId):null,mode:closingMode,retainedFloatCentavos:closingMode==='RetainedFloat'?cents(closingRetained):0,enabled:closingEnabled,reason:bounded(closingReason,160)});},{title:'Publish closing disposition policy',critical:true,confirmTitle:'Publish closing disposition policy?',confirmBody:'Changes independent custody prerequisites for closing. No cash movement or close occurs.',confirmLabel:'Publish closing policy',onSuccess:()=>setClosingDrawer('')})}>Save closing policy</Btn></div>
 {(closingPolicies.data??[]).length>0&&<Table rows={(closingPolicies.data??[]).map(r=>({...r,drawerLabel:drawerLabel(r.drawerId)}))} cols={[["drawerLabel","Register"],["mode","Disposition"],["retainedFloatCentavos","Retained float",true],["enabled","Enabled"],["reason","Reason"]]}/>}
 <div className="form-stack"><p className="muted" style={{margin:0}}><strong>Required for petty cash:</strong> enable both a <strong>Daily</strong> and a <strong>Shift</strong> allowance for a category before cashiers can submit petty cash requests under it.</p><label>Allowance scope<select value={allowanceScope} onChange={e=>setAllowanceScope(e.target.value)}><option>Daily</option><option>Shift</option><option>Transaction</option></select></label><Input label="Allowance amount (PHP)" value={allowanceAmount} set={setAllowanceAmount}/><Input label="Allowance policy reason" value={allowanceReason} set={setAllowanceReason}/><Btn disabled={c.busy||!category||!allowanceAmount.trim()||!allowanceReason.trim()} onClick={()=>c.run(()=>{const prior=allowances.data?.find(x=>x.categoryId===category&&x.scope===allowanceScope);return erp('expense-allowance',{revisionId:uid(),categoryId:id(category),scope:allowanceScope,expectedRevisionId:prior?id(prior.revisionId):null,limitCentavos:cents(allowanceAmount),enabled:true,reason:bounded(allowanceReason,160)});})}>Publish allowance</Btn></div>
 <div className="form-stack"><h3>Daily expense schedule</h3><p className="muted">Select a category below to configure recurring daily expenses.</p><Input label="Scheduled amount (PHP)" value={scheduleAmount} set={setScheduleAmount}/><Input label="Scheduled description" value={scheduleDescription} set={setScheduleDescription}/><Input label="Schedule decision reason" value={scheduleReason} set={setScheduleReason}/><label><input type="checkbox" checked={scheduleEnabled} onChange={e=>setScheduleEnabled(e.target.checked)}/> Enabled</label><Btn disabled={c.busy||!category||!scheduleAmount.trim()||!scheduleDescription.trim()||!scheduleReason.trim()} onClick={()=>c.run(()=>erp('daily-expense-schedule',{revisionId:uid(),categoryId:id(category),expectedRevisionId:currentSchedule?id(currentSchedule.revisionId):null,amountCentavos:cents(scheduleAmount),description:bounded(scheduleDescription,160),enabled:scheduleEnabled,reason:bounded(scheduleReason,160)}))}>Save daily schedule</Btn></div>
 <Table rows={(schedules.data??[]).map(r=>({...r,categoryName:catLabel(r.categoryId)}))} cols={[["categoryName","Category"],["description","Daily expense"],["amountCentavos","Amount",true],["enabled","Enabled"],["lastRequestedBusinessDate","Last requested"]]}/>
 <Table rows={(allowances.data??[]).map(r=>({...r,categoryName:catLabel(r.categoryId)}))} cols={[["scope","Scope"],["categoryName","Category"],["limitCentavos","Limit",true],["enabled","Enabled"],["reason","Reason"]]}/>
 <Table rows={categories.data??[]} cols={[["name","Category"],["retired","Retired"]]} action={r=>r.retired!==true?<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>c.run(()=>erp('retire-expense-category',{categoryId:id(r.categoryId)}))}>Retire</button>:null}/>
 </div></details>}
 {manager&&(closingDrops.data?.length??0)>0&&<section aria-label="Drop recipient acknowledgments" style={{marginBottom:'10px'}}><h3>Counted shift drop receipts</h3><Input label="Recipient evidence reference" value={dropReference} set={setDropReference}/><Table rows={(closingDrops.data??[]).map(r=>({...r,shiftCode:'#'+str(r.shiftId).slice(0,6).toUpperCase(),dropCode:'#'+str(r.operationId).slice(0,6).toUpperCase(),cashierCode:'#'+str(r.cashierId).slice(0,6).toUpperCase()}))} cols={[["shiftCode","Shift"],["dropCode","Drop"],["amountCentavos","Amount",true],["cashierCode","Cashier"],["acknowledged","Acknowledged"]]} action={r=>r.acknowledged===false?<Btn disabled={c.busy||!dropReference.trim()||r.cashierId===c.actor} onClick={()=>void c.run(()=>erp('drop-recipient-ack',{ackId:uid(),shiftId:id(r.shiftId),countVersion:version(r.countVersion),operationId:id(r.operationId),evidenceReference:bounded(dropReference,160)}),{title:'Acknowledge shift drop receipt',critical:true,confirmTitle:`Acknowledge receipt of ${money(r.amountCentavos)}?`,confirmBody:'Attests that you personally received the exact applied shift drop once.',confirmLabel:'Acknowledge cash'})}>Acknowledge received cash</Btn>:null}/></section>}
 {isCashierMode&&c.grant('sales','drawer-operation-complete')&&<div className="form-stack"><Pick label="Cashier expense category" rows={(categories.data??[]).filter(r=>r.retired===false)} field="categoryId" display={r=>str(r.name)} value={category} set={v=>{setCategory(v);selectRisk('');}}/>{currentSchedule?.enabled===true&&<label><input type="checkbox" checked={scheduled} onChange={e=>setScheduled(e.target.checked)}/> Use scheduled daily expense</label>}{scheduled&&currentSchedule?.enabled===true?<><p>Scheduled: {str(currentSchedule.description)} · {money(currentSchedule.amountCentavos)}. {scheduleAlreadyRequested?'Today already has an active request.':'Submit explicitly with supporting evidence.'}</p><Pick label="Inherited obligation (optional)" rows={(carries.data??[]).filter(r=>r.categoryId===category)} field="requestId" display={r=>str(r.obligationBusinessDate)+' · '+str(r.description)+' · '+money(r.amountCentavos)} value={carryId} set={setCarryId}/>{carry&&!carryMatches&&<p role="alert">The inherited amount or description differs from the current schedule. Manager review is required before this obligation can be requested.</p>}</>:<><Input label="Cashier expense description" value={description} set={setDescription}/><Input label="Cashier expense amount (PHP)" value={amount} set={setAmount}/></>}<Input label="Cashier expense supporting reference" value={evidence} set={setEvidence}/><Btn disabled={c.busy||shift.data?.state!=='Open'||!category||!evidence.trim()||(scheduled&&currentSchedule?.enabled===true?(carry?!carryMatches:scheduleAlreadyRequested):!description.trim()||!amount.trim())} onClick={()=>c.run(()=>erp('expense-request',{requestId:uid(),custody:custody(),categoryId:id(category),description:scheduled&&currentSchedule?.enabled===true?str(currentSchedule.description):bounded(description,160),evidenceReference:bounded(evidence,160),amountCentavos:scheduled&&currentSchedule?.enabled===true?version(currentSchedule.amountCentavos):cents(amount),scheduleRevisionId:scheduled&&currentSchedule?.enabled===true?id(currentSchedule.revisionId):null,obligationBusinessDate:scheduled&&carry?businessDate(str(carry.obligationBusinessDate)):null}))}>Submit petty cash request</Btn></div>}
 <div className="panel-head" style={{marginTop:'10px'}}><h3>{manager?'Branch expense review':'Own expense history'}</h3>{manager&&<a className="secondary-link-btn" href="#/settings/policies">Manage cash &amp; float policies →</a>}</div>
 {row&&<div className="review-confirm-box" style={{marginBottom:'10px'}}><div className="panel-head" style={{marginBottom:'6px'}}><strong>{str(row.description)} · {money(row.amountCentavos)}</strong><button type="button" className="secondary compact-btn" onClick={()=>{setSelected('');setWhy('');}}>Close</button></div><p style={{margin:'0 0 6px'}}>Category {str(row.category)} · Shift #{str(row.shiftId).slice(0,6).toUpperCase()} · Status {humanStatus(row.state)}. Supporting reference: {str(row.evidenceReference)}. {row.carriedFromRequestId?'Carried from request #'+str(row.carriedFromRequestId).slice(0,6).toUpperCase():''}</p><Input label="Decision or withdrawal reason" value={why} set={setWhy}/>
 <div className="action-row" style={{marginTop:'8px'}}>
 {manager&&['Pending','ApprovalStale'].includes(str(row.state))&&<><Btn disabled={c.busy||row.requestedBy===c.actor||!why.trim()} onClick={()=>c.run(()=>erp('expense-decision',{requestId:id(row.requestId),shiftVersion:version(row.shiftVersion),approvalId:uid(),approve:true,reason:bounded(why,160)}))}>Approve petty cash</Btn><button type="button" className="secondary" disabled={c.busy||row.requestedBy===c.actor||!why.trim()} onClick={()=>c.run(()=>erp('expense-decision',{requestId:id(row.requestId),shiftVersion:version(row.shiftVersion),approvalId:null,approve:false,reason:bounded(why,160)}))}>Reject</button></>}
 {mine&&row.state==='Pending'&&<button type="button" className="secondary" disabled={c.busy||!why.trim()} onClick={()=>c.run(()=>erp('withdraw-expense-request',{requestId:id(row.requestId),custody:custody(),reason:bounded(why,160)}))}>Withdraw request</button>}
 {mine&&row.state==='Approved'&&c.grant('sales','drawer-operation-intent')&&<Btn disabled={c.busy} onClick={()=>void c.run(()=>sales('drawer-operation-intent',{custody:custody(),operationId:id(row.requestId),approvalId:id(row.approvalId),kind:'Expense',amountCentavos:version(row.amountCentavos),reason:str(row.movementReason)}),{title:'Cash taken from drawer',critical:true,confirmTitle:`Take ${money(row.amountCentavos)} from drawer for "${str(row.description)}"?`,confirmBody:'Records cash-out intent before physical payout. Do not take cash twice.',confirmLabel:'Take cash from drawer'})}>Take cash from drawer</Btn>}
 {mine&&row.state==='PhysicalPending'&&c.grant('sales','drawer-operation-complete')&&<Btn disabled={c.busy} onClick={()=>void c.run(()=>sales('drawer-operation-complete',{custody:custody(),operationId:id(row.requestId)}),{title:'Petty cash paid out',critical:true,confirmTitle:`Confirm ${money(row.amountCentavos)} paid out once?`,confirmBody:'Attests the physical cash payout is complete. Do not repeat cash handling.',confirmLabel:'Confirm cash paid out'})}>Confirm cash paid out</Btn>}
 </div>
 {row.state==='Executed'&&<p>Posted journal #{str(row.journalId).slice(0,6).toUpperCase()}. No second movement is authorized.</p>}{row.state==='PhysicalPending'&&<p role="alert">Step 2 of 2: Cash taken — click Confirm cash paid out once physical payout is done.</p>}</div>}
 <Table rows={(requests.data??[]).map(r=>({...r,reqCode:'#'+str(r.requestId).slice(0,6).toUpperCase(),stateLabel:humanStatus(r.state),journalCode:r.journalId?'#'+str(r.journalId).slice(0,6).toUpperCase():'—'}))} cols={[["reqCode","Request"],["description","Description"],["amountCentavos","Amount",true],["scheduledBusinessDate","Daily date"],["stateLabel","Status"],["journalCode","Journal"]]} action={r=>(<button type="button" className={selected===r.requestId?'primary compact-btn':'secondary compact-btn'} onClick={()=>{setSelected(id(r.requestId));setWhy('');}}>{selected===r.requestId?'Selected':'Review'}</button>)}/>
 <div className="action-row" style={{marginTop:'8px'}}><button type="button" className="secondary compact-btn" disabled={offset===0} onClick={()=>{setSelected('');setOffset(x=>Math.max(0,x-50));}}>Previous page</button><button type="button" className="secondary compact-btn" disabled={(requests.data?.length??0)<50} onClick={()=>{setSelected('');setOffset(x=>x+50);}}>Next page</button></div>
 <p className="muted" style={{marginTop:'8px'}}>Approved expenses execute only through the original drawer workflow; historical accounting evidence is never silently rewritten.</p></Panel>;
}

function RiskEditor({c,target,offset,policy,done}:{c:Context;target:Row;offset:number;policy?:Row;done:()=>void}){
 const [original]=useState({target,policy});
 const [high,setHigh]=useState(policy?.highRisk===true),[reason,setReason]=useState('');
 const categoryId=id(original.target.categoryId),prior=original.policy;
 const matches=(category?:Row,risk?:Row)=>JSON.stringify({target:category,policy:risk})===JSON.stringify(original);
 const before=prior?(prior.highRisk?'High risk':'Standard')+' — '+str(prior.reason):'No explicit risk policy';
 async function verify(){
  const [categories,risks]=await Promise.all(['expense-categories?limit=50&offset='+offset,'expense-category-risks'].map(path=>read<Row[]>(c.branch,'erp',path)));
  return matches(categories.find(r=>r.categoryId===categoryId),risks.find(r=>r.categoryId===categoryId));
 }
 return <><p>Reviewed policy for {str(original.target.name)} · {before}</p>
 <label><input type="checkbox" checked={high} onChange={e=>setHigh(e.target.checked)}/> High-risk category</label>
 <Input label="Category risk policy reason" value={reason} set={setReason}/>
 <PolicyReview c={c} current={matches(target,policy)} verify={verify} valid={!!reason.trim()&&reason.trim().length<=160}
 make={()=>erp('expense-category-risk',{revisionId:uid(),categoryId,expectedRevisionId:prior?id(prior.revisionId):null,highRisk:high,reason:bounded(reason,160)})}
 title="Publish category risk policy" critical review="Review category risk policy" confirm="Publish risk policy" done={done}
 body={str(original.target.name)+' · From '+before+' to '+(high?'High risk (independent review required)':'Standard')+' — '+reason.trim()+'. Applies to future decisions only. No expense is approved.'}/></>;
}
