import {request,change} from './iam';
import {qualification} from './qualification-mode';
export type Row=Record<string,unknown>;
export type Receipt={result:Row;replayed:boolean};
export const uid=()=>crypto.randomUUID();
export function money(value:unknown){return typeof value==='number'&&Number.isSafeInteger(value)?new Intl.NumberFormat('en-PH',{style:'currency',currency:'PHP'}).format(value/100):'Unavailable';}
export function cents(s:string){if(!/^\d{1,12}(?:\.\d{1,2})?$/.test(s))throw new Error('Enter a nonnegative amount with up to two decimal places.');const [a,b='']=s.split('.');const n=Number(BigInt(a)*100n+BigInt(b.padEnd(2,'0')));if(!Number.isSafeInteger(n))throw new Error('Amount out of range.');return n;}
export function quantity(s:string){if(!/^\d{1,8}(?:\.\d{1,6})?$/.test(s)||Number(s)<=0)throw new Error('Enter a positive quantity with up to six decimal places.');return Number(s);}
export function id(value:unknown){if(typeof value!=='string'||!(/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i.test(value)))throw new Error('Missing authoritative resource identity.');return value;}
export function version(value:unknown){if(typeof value!=='number'||!Number.isSafeInteger(value)||value<0)throw new Error('Version unavailable. Refresh first.');return value;}
const path=(b:string,mod:string,p:string)=>{if(!qualification)throw new Error('Qualification business bundle requires HTTPS loopback.');return '/qualification/branches/'+encodeURIComponent(b)+'/'+mod+'/'+p;};
export const read=<T>(b:string,m:string,p:string,signal?:AbortSignal)=>request<T>(path(b,m,p),'GET',undefined,undefined,signal);
export type Operation={module:'sales'|'erp';path:string;method:'POST'|'PUT';body:unknown};
export const sales=(action:string,command:unknown):Operation=>({module:'sales',path:action,method:'POST',body:{request:{sourceId:uid(),key:uid()},command}});
export const erp=(action:string,command:Row):Operation=>({module:'erp',path:action,method:'POST',body:{key:uid(),command:{...command,sourceId:action==='catalog-variant'?id(command.revisionId):action==='recipe-version'?id(command.versionId):['originate-receivable','post-stock-operation'].includes(action)?id(command.sourceId):uid()}}});
export const register=(drawer:string,terminal:string,enabled:boolean,label?:string):Operation=>({module:'sales',path:'registers/'+id(drawer),method:'PUT',body:{sourceId:uid(),key:uid(),terminalId:id(terminal),enabled,...(label!==undefined?{label}: {})}});
export async function execute(branch:string,op:Operation){const r=await change<Receipt>(path(branch,op.module,op.path),op.method,op.body);if(!r||typeof r.replayed!=='boolean'||!r.result||typeof r.result!=='object')throw new Error('Unexpected receipt. Do not assume the operation failed.');return r;}
