import {adoptResume,isResume,retireResume,reviewedResume,resumeNotice} from './parked-resume';
import { Cashier } from './features/pos';
import { Kitchen } from './features/kitchen';
import { Owner } from './features/owner';
import { Fulfillment } from './features/fulfillment';
import { Devices } from './features/devices';
import { ErpReports } from './features/reports';
import { Erp } from './features/inventory';
import { MenuWorkspace } from './features/menu';
import { OnboardingWorkspace } from './features/onboarding';
import { SettingsWorkspace } from './features/settings';
import { restore, store } from './features/pos';
import { validOperation, activeScopes } from './qualification-shared';
import type { Props, Context } from './qualification-shared';
import {useEffect,useRef,useState} from 'react';
import {has,iam,reason,ApiError} from './iam';
import {useOperationalRecovery} from './operational-recovery';
import {execute,type Operation,type Receipt} from './qualification-api';
import {operational} from './qualification-mode';
import {ConfirmMutationDialog,OutcomeBanner,OutcomeModal,describeOperation,formatTransactionOutcome,translateFailure,type FormattedOutcome,type TransactionMeta} from './ui/TransactionOutcome';
import {NotificationCenter} from './ui/NotificationCenter';


export default function Qualification(p:Props){
 const scope=(operational?'cafe-operational':'cafe-qualification')+'/'+p.actor+'/'+p.branch;
 const [rev,setRev]=useState(0),[busy,setBusy]=useState(false),[conflict,setConflict]=useState(false),[error,setError]=useState(''),[last,setLast]=useState<Receipt|null>(null),[pending,setPending]=useState<Operation|null>(()=>{const x=restore(scope+'/pending');return validOperation(x)?x:null;});
 const [bannerOutcome,setBannerOutcome]=useState<FormattedOutcome|null>(null);
 const [modalOutcome,setModalOutcome]=useState<FormattedOutcome|null>(null);
 const [pendingConfirm,setPendingConfirm]=useState<{make:()=>Operation;meta:TransactionMeta;resolve:(r:Receipt|null)=>void}|null>(null);
 const locked=useRef(false),live=useRef(true);
 const pendingMetaRef=useRef<{op:Operation;meta?:TransactionMeta}|null>(null);
 const canResume=p.route==='pos'&&has(p.effective,'sales','confirm-cart')&&has(p.effective,'sales','menu.read');
 const durable=useOperationalRecovery(p.actor,p.branch,operational,p.onError,(op,receipt)=>{
  if(['confirm-cart','confirm-priced-cart','confirm-delivery'].includes(op.path)&&receipt.result.saleId===restore(scope+'/cart-sale')){store(scope+'/cart',null);store(scope+'/cart-sale',null);}
  if(live.current){
   setLast(receipt);
   const activeMeta=pendingMetaRef.current&&JSON.stringify(pendingMetaRef.current.op)===JSON.stringify(op)?pendingMetaRef.current.meta:undefined;
   pendingMetaRef.current=null;
   const formatted=formatTransactionOutcome(op,receipt,activeMeta);
   if(activeMeta?.critical)setModalOutcome(formatted);
   else setBannerOutcome(formatted);
   activeMeta?.onSuccess?.(receipt);
   refresh();
  }
 },canResume);
 useEffect(()=>{live.current=true;return()=>{live.current=false;};},[]);
 const refresh=()=>setRev(x=>x+1);

 async function send(op:Operation,meta?:TransactionMeta):Promise<Receipt|null>{
  setBannerOutcome(null);
  if(operational){
   setLast(null);setError('');
   pendingMetaRef.current={op,meta};
   const res=await durable.submit(op);
   if(!res&&live.current)pendingMetaRef.current=null;
   return res;
  }
  if(locked.current||activeScopes.has(scope)){setError('A request is already running. Wait for it to finish before submitting again.');return null;}
  const recovery=!!pending;
  let resumeSource;
  if(isResume(op)){
   try{
    if(!canResume)throw Error();
    resumeSource=reviewedResume(scope,op);
   }catch{setError('Use the original Counter tab and branch to recover this order.');return null;}
  }
  const existing=restore(scope+'/pending');
  if(existing&&JSON.stringify(existing)!==JSON.stringify(op)){setError('Another pending request requires recheck first. Reload before continuing.');return null;}
  if(!store(scope+'/pending',op)){setError('Cannot preserve request safety record. No request was sent.');return null;}
  activeScopes.add(scope);locked.current=true;setBusy(true);setLast(null);setError('');
  try{
   if(resumeSource){
    if(JSON.stringify(restore(scope+'/pending'))!==JSON.stringify(op))throw Error('Unable to verify the saved request.');
    if((await iam.session()).actorId!==p.actor)throw Error('Sign in as the original cashier before recovering this order.');
   }
   const receipt=await execute(p.branch,op);
   if(resumeSource)adoptResume(scope,op,receipt,resumeSource);
   if(['confirm-cart','confirm-priced-cart','confirm-delivery'].includes(op.path)&&receipt.result.saleId===restore(scope+'/cart-sale')){store(scope+'/cart',null);store(scope+'/cart-sale',null);}
   const cleared=store(scope+'/pending',null);
   if(isResume(op)){
    if(!cleared||sessionStorage.getItem(scope+'/pending')!==null)throw Error('Cart saved. Recheck the request to finish recovery.');
    retireResume(scope,op);
   }
   if(live.current){
    setLast(receipt);setPending(null);
    const formatted=formatTransactionOutcome(op,receipt,meta);
    if(meta?.critical)setModalOutcome(formatted);
    else setBannerOutcome(formatted);
    meta?.onSuccess?.(receipt);
    refresh();
   }
   return receipt;
  }catch(e){
   const refusal=!recovery&&e instanceof ApiError&&[400,401,403,409,404,429].includes(e.status);
   if(refusal)store(scope+'/pending',null);
   if(live.current){
    setError(reason(e));
    if(refusal){
     setPending(null);
     if(e instanceof ApiError&&e.status===409){setConflict(true);if(!e.message||e.message.startsWith('Conflict.'))setError('Conflict: server refused this version. Review refreshed records and try again.');}
     refresh();p.onError(e);
    }else{
     setPending(op);
     if(e instanceof ApiError&&e.status===401)p.onError(e);
    }
   }
   return null;
  }finally{activeScopes.delete(scope);locked.current=false;if(live.current)setBusy(false);}
 }

 async function executeRun(make:()=>Operation,meta?:TransactionMeta):Promise<Receipt|null>{
  if(operational){
   if(durable.blocked)return null;
   try{return await send(make(),meta);}catch(e){setError(e instanceof Error?e.message:reason(e));return null;}
  }
  if(conflict||pending||locked.current||activeScopes.has(scope))return null;
  setLast(null);
  const saved=restore(scope+'/pending');
  if(validOperation(saved)){setPending(saved);setError('An earlier request has an uncertain status. Recheck it before submitting anything new.');return null;}
  try{return await send(make(),meta);}catch(e){setError(e instanceof Error?e.message:reason(e));return null;}
 }

 function run(make:()=>Operation,meta?:TransactionMeta):Promise<Receipt|null>{
  if(meta?.confirmTitle){
   return new Promise(resolve=>{setPendingConfirm({make,meta,resolve});});
  }
  return executeRun(make,meta);
 }

 const resume=pending&&isResume(pending)?resumeNotice(scope,pending,canResume):null;
 const parsedErr=error?translateFailure(error):null;
 const isBlocked=operational?durable.blocked:busy||!!pending||conflict;
 const c:Context={...p,scope,last,clearLast:()=>{setLast(null);setBannerOutcome(null);setModalOutcome(null);},rev,refresh,run,busy:isBlocked,submitting:operational?durable.submitting:busy,grant:(m,a)=>has(p.effective,m,a)};
 return (
  <div className="qualification">
   <div className="workspace-utility-bar">
    <span className="muted">{operational?'Server-verified · Online':'Preview environment'}</span>
    <div className="action-row">
     {c.submitting&&<span className="pill status-pending" role="status" aria-live="polite">Submitting…</span>}
     <NotificationCenter {...c}/>
     <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>{refresh();p.onRefreshAccess?.();}}>Refresh data</button>
    </div>
   </div>
   {operational&&durable.notice}
   {parsedErr&&(
    <div className="notice" role="alert">
     <strong>{parsedErr.headline}</strong>
     <span>{parsedErr.guidance}</span>
     {parsedErr.technical&&(
      <details className="details-disclosure" style={{marginTop:'4px'}}>
       <summary style={{fontSize:'12px'}}>Technical detail</summary>
       <span className="muted" style={{fontSize:'12px'}}>{parsedErr.technical}</span>
      </details>
     )}
    </div>
   )}
   {conflict&&!pending&&<div className="notice"><strong>Reconfirmation required</strong><span>Review the refreshed figures before trying again. No request was retried automatically.</span><button type="button" className="secondary" disabled={busy} onClick={()=>{setConflict(false);setError('');}}>Acknowledge &amp; continue</button></div>}
   {pending&&<div className="notice recovery-banner"><strong>{resume?'Parked order needs recovery':'Action needed: Previous submission status uncertain'}</strong>
    {resume?<span>{resume.message}</span>:<span>New actions are paused while checking: {describeOperation(pending)}. Recheck the exact request once; never repeat cash collection or refund.</span>}<button type="button" className="primary" disabled={busy||resume?.blocked} onClick={()=>void send(pending)}>Recheck exact request</button></div>}
   <OutcomeBanner outcome={bannerOutcome} onDismiss={()=>setBannerOutcome(null)}/>
   <ConfirmMutationDialog
    pendingConfirm={pendingConfirm}
    busy={isBlocked}
    onCancel={()=>{pendingConfirm?.resolve(null);setPendingConfirm(null);}}
    onConfirm={()=>{
     const item=pendingConfirm;
     if(!item)return;
     setPendingConfirm(null);
     void executeRun(item.make,item.meta).then(item.resolve);
    }}
   />
   <OutcomeModal outcome={modalOutcome} onClose={()=>setModalOutcome(null)}/>
   {p.route==='setup'?<OnboardingWorkspace {...c}/>:p.route==='menu'?<MenuWorkspace {...c}/>:p.route==='reports'?<ErpReports {...c}/>:p.route==='fulfillment'?<Fulfillment {...c}/>:p.route==='devices'?<Devices {...c}/>:p.route==='pos'?<Cashier {...c}/>:p.route==='kitchen'?<Kitchen {...c}/>:p.route==='erp'?<Erp {...c}/>:p.route==='settings'?<SettingsWorkspace {...c}/>:<Owner {...c}/>}
  </div>
 );
}