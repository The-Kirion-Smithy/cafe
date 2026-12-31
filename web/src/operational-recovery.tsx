import {adoptResume,isResume,resumeNotice,retireResume,reviewedResume,verifyResumeReceipt,type Resume} from './parked-resume';
import {useCallback,useEffect,useRef,useState} from 'react';
import {ApiError,iam,request,reason,withSessionLock} from './iam';
import {execute,id,type Operation,type Receipt,type Row} from './qualification-api';
import {describeOperation,translateFailure} from './ui/TransactionOutcome';
import {AuditDisclosure} from './ui/FormControls';

// One durable unresolved command per named actor + branch on this HTTPS origin.
// Web Locks serialize the entire read/persist/send/receipt sequence across tabs.
type Saved={schema:1;actor:string;branch:string;terminal:string|null;deviceId:string|null;op:Operation;resume?:Resume};
const paired=new Set(['open','pause','resume','initiate-close','request-variance-authorization','confirm','confirm-cart','cash-intent','cash-complete','electronic-confirm','evidence-submit','fulfill','blind-view','count','close','void-intent','void-complete','void-unpaid','exchange-cancel','drawer-operation-intent','drawer-operation-complete','mixed-reversal-intent','mixed-reversal-complete','confirm-delivery']);
const physicalIntent=new Set(['cash-intent','void-intent','drawer-operation-intent','mixed-reversal-intent']);
const physical=new Set(['cash-complete','electronic-confirm','void-complete','drawer-operation-complete','mixed-reversal-complete','evidence-submit','fulfill','delivery-deliver']);
function checked(value:unknown,actor:string,branch:string):Saved|null{
 if(value===undefined)return null;
 const r=value as Saved;
 if(!r||r.schema!==1||r.actor!==actor||r.branch!==branch||!r.op||!['sales','erp','people','documents'].includes(r.op.module)||!['POST','PUT'].includes(r.op.method)||!/^[-a-z0-9._]+(?:\/[a-f0-9-]{36})?$/.test(r.op.path)||!r.op.body||typeof r.op.body!=='object')throw Error('Unresolved command storage is invalid. Supervisor reconciliation required.');
 if(r.terminal!==null)id(r.terminal);
 if(r.deviceId!==null)id(r.deviceId);
 const b=r.op.body as Row, cmd=b.command as Row|undefined, req=b.request as Row|undefined;
 if(r.op.module==='sales'&&r.op.method==='POST'){id(req?.sourceId);id(req?.key);if(!cmd||typeof cmd!=='object')throw Error('Missing retained command');}
 else if(r.op.module==='erp'){id(b.key);id(cmd?.sourceId);}
 else {id(b.sourceId);id(b.key);if(r.op.method==='POST'&&(!cmd||typeof cmd!=='object'))throw Error('Missing retained command');}
 return r;
}
async function database():Promise<IDBDatabase>{
 if(!navigator.locks||!window.indexedDB)throw Error('Durable recovery unavailable. Transactions disabled.');
 return new Promise((resolve,reject)=>{const r=indexedDB.open('cafe-operational-recovery',1);r.onupgradeneeded=()=>r.result.createObjectStore('pending');r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);r.onblocked=()=>reject(Error('Recovery storage blocked'));});
}
async function readSaved(key:string,actor:string,branch:string):Promise<Saved|null>{
 const db=await database();
 try{return await new Promise((resolve,reject)=>{const tx=db.transaction('pending','readonly');const r=tx.objectStore('pending').get(key);tx.oncomplete=()=>{try{resolve(checked(r.result,actor,branch));}catch(e){reject(e);}};tx.onabort=()=>reject(tx.error);tx.onerror=()=>reject(tx.error);});}finally{db.close();}
}
async function writeSaved(key:string,value:Saved|null){
 const db=await database();
 try{await new Promise<void>((resolve,reject)=>{const tx=db.transaction('pending','readwrite',{durability:'strict'});if(value===null)tx.objectStore('pending').delete(key);else tx.objectStore('pending').put(value,key);tx.oncomplete=()=>resolve();tx.onabort=()=>reject(tx.error);tx.onerror=()=>reject(tx.error);});}finally{db.close();}
}
function pairedCommand(op:Operation){return op.module==='sales'&&paired.has(op.path);}
function physicalCommand(op:Operation){return op.module==='sales'&&physical.has(op.path);}
function commandTerminal(op:Operation):string|null{
 if(!pairedCommand(op)||op.path==='fulfill')return null;
 const body=op.body as Row, command=body.command as Row|undefined,custody=command?.custody as Row|undefined;
 return id(op.path==='open'?command?.terminalId:custody?.terminalId);
}
async function custodyFor(branch:string,op:Operation):Promise<{terminal:string|null;deviceId:string|null}>{
 if(!pairedCommand(op))return {terminal:null,deviceId:null};
 const response=await request<{terminalId:string;deviceId?:string}>('/platform/branches/'+encodeURIComponent(branch)+'/devices/current');
 const terminal=id(response.terminalId), expected=commandTerminal(op);
 if(expected!==null&&expected!==terminal)throw Error('Current device does not match command custody.');
 return {terminal,deviceId:response.deviceId===undefined?null:id(response.deviceId)};
}
export function useOperationalRecovery(actor:string,branch:string,enabled:boolean,onError:(e:unknown)=>void,onReceipt:(op:Operation,receipt:Receipt)=>void,canResume=false){
 const scope='cafe-operational/'+actor+'/'+branch;
 const key='v1/'+actor+'/'+branch;
 const [pending,setPending]=useState<Saved|null>(null),[ready,setReady]=useState(false),[busy,setBusy]=useState(false),[problem,setProblem]=useState(''),[conflict,setConflict]=useState(false);
 const active=useRef(false),live=useRef(true),readGeneration=useRef(0);
 const [custodyHold,setCustodyHold]=useState(false);
 const load=useCallback(async()=>{if(!enabled||active.current)return;const generation=++readGeneration.current;try{const saved=await readSaved(key,actor,branch);if(live.current&&!active.current&&generation===readGeneration.current){setPending(saved);setReady(true);}}catch{if(live.current&&!active.current&&generation===readGeneration.current){setReady(false);setProblem('Recovery storage unavailable or invalid. No command may be sent. Do not perform any physical effect.');}}},[key,actor,branch,enabled]);
 useEffect(()=>{live.current=true;if(enabled){void load();const timer=window.setInterval(()=>void load(),2500);window.addEventListener('focus',load);return()=>{live.current=false;clearInterval(timer);window.removeEventListener('focus',load);};}return()=>{live.current=false;};},[enabled,load]);
 async function submit(op:Operation,retry=false):Promise<Receipt|null>{
  if(!enabled||!ready||active.current||conflict||(!retry&&(pending||custodyHold)))return null;
  active.current=true;++readGeneration.current;setBusy(true);setProblem('');
  let result:Receipt|null=null;let physicalRetained=false;
  try{await withSessionLock(async()=>{
   const existing=await readSaved(key,actor,branch);
   if((retry&&!existing)||(!retry&&existing)||existing&&JSON.stringify(existing.op)!==JSON.stringify(op)){if(live.current)setPending(existing);throw Error('Retained command changed. Review the current recovery record.');}
   const retained:Saved=existing??{schema:1,actor,branch,terminal:commandTerminal(op),deviceId:null,op:JSON.parse(JSON.stringify(op)) as Operation};
   checked(retained,actor,branch);
   if(isResume(op)){
    if(!canResume)throw Error('Open Counter in the original tab to recover this order.');
    const local=reviewedResume(scope,op,existing?.resume);
    if(!existing)retained.resume=local;
   }
   // A physical effect may already have happened before the completion button.
   // Preserve its exact identity even if the session/device preflight fails.
   if(existing&&physicalCommand(op))physicalRetained=true;
   if(!existing&&physicalCommand(op)){await writeSaved(key,retained);physicalRetained=true;if(live.current)setPending(retained);}
   const session=await iam.session();if(session.actorId!==actor)throw Error('Named operator changed. Sign in as the original operator.');
   const custody=await custodyFor(branch,retained.op);
   if(existing&&(existing.terminal!==custody.terminal||pairedCommand(op)&&(!existing.deviceId||existing.deviceId!==custody.deviceId)))throw Error('Original verified device custody cannot be re-established. Supervisor reconciliation required.');
   // Never authorize a fresh physical intent or a paired physical completion without
   // the authoritative device identifier. A completion envelope already retained
   // without that identity stays held for supervisor reconciliation.
   if(!existing&&op.module==='sales'&&(physicalIntent.has(op.path)||physicalCommand(op)&&pairedCommand(op))&&!custody.deviceId)throw Error('Verified device identity unavailable. Do not perform or repeat physical effects; supervisor reconciliation required.');
   const saved:Saved=existing??{...retained,...custody};
   if(!existing)await writeSaved(key,saved);
   if(live.current)setPending(saved);
   try{
    const receipt=await execute(branch,saved.op);
    if(saved.resume&&isResume(saved.op)){
     verifyResumeReceipt(saved.op,receipt);
     // Keep the acknowledged result and exact operation under the same lock.
     await writeSaved(key,{...saved,resume:{...saved.resume,receipt}});
     try{adoptResume(scope,saved.op,receipt,saved.resume);}
     catch{throw Error('The server resumed the order. Keep the original tab open until the cart is saved.');}
    }else if(isResume(saved.op))throw Error('Original parked order details unavailable. Ask a supervisor to reconcile this order.');
    await writeSaved(key,null);
    if(isResume(saved.op))retireResume(scope,saved.op);
    if(live.current){setPending(null);setCustodyHold(false);}
    result=receipt;
    onReceipt(saved.op,receipt);
   }catch(e){
    // A first definitive server refusal without a physical effect clears cleanly
    // without trapping IndexedDB; only HTTP 409 triggers version-conflict review.
    const refused=!existing&&e instanceof ApiError&&[400,401,403,404,409,429].includes(e.status)&&!physicalCommand(saved.op);
    if(refused){await writeSaved(key,null);if(live.current){setPending(null);if(e.status===409)setConflict(true);}}
    throw e;
   }
  });}catch(e){if(live.current){if(physicalCommand(op)&&!physicalRetained){setCustodyHold(true);setProblem('Unresolved physical custody: recovery could not be persisted. No new command may be sent. Do not perform or repeat any physical effect. Obtain supervisor reconciliation.');}else setProblem(e instanceof ApiError?reason(e):e instanceof Error?e.message:'Unknown outcome. Review retained command.');if(e instanceof ApiError&&(e.status===401||e.status===403))onError(e);}}
  finally{active.current=false;if(live.current){setBusy(false);void load();}}
  return result;
 }
 const resume=pending&&isResume(pending.op)?resumeNotice(scope,pending.op,canResume,pending.resume):null;
 const parsedProblem=problem?translateFailure(problem):null;
 const notice=<>{parsedProblem&&<div className="notice" role="alert"><strong>{parsedProblem.headline}</strong><span>{parsedProblem.guidance}</span>{parsedProblem.technical&&<AuditDisclosure summary="Technical detail" items={[{label:'Server detail',value:parsedProblem.technical}]}/>}</div>}{!ready&&<div className="notice">Checking transaction recovery storage. New changes are paused briefly.</div>}{custodyHold&&<div className="notice" role="alert"><strong>Unresolved cash custody — new changes paused.</strong><p>Recovery storage failed before completion could be saved. Ask a supervisor to verify server records before repeating any cash or physical action.</p></div>}{conflict&&<div className="notice"><strong>Refresh and review the updated record before trying again.</strong><button type="button" className="secondary" onClick={()=>window.location.reload()}>Reload current records</button></div>}{pending&&<div className="notice" role="alert"><strong>{resume?'Parked order needs recovery — new changes paused.':'Submission status uncertain — new changes paused.'}</strong>{resume?<p>{resume.message}</p>:<p>Pending action: {describeOperation(pending.op)}. Recheck only the identical server request; never repeat cash collection, payout, or delivery.</p>}<button type="button" className="primary compact-btn" disabled={busy||!ready||resume?.blocked} onClick={()=>void submit(pending.op,true)}>Recheck exact request</button></div>}</>;
 return{submit,submitting:busy,blocked:!ready||busy||!!pending||conflict||custodyHold,resumePaused:!!resume&&!busy,notice};
}
