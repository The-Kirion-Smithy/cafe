import {id,version,type Operation,type Receipt,type Row} from './qualification-api';
import type {ModifierPick} from './qualification-shared';

export type CartSelection={variantId:string;revision:string;description:string;quantity:number;unitCentavos:number|null;modifierRevisionId?:string;modifiers?:ModifierPick[]};
export function validCart(v:unknown):v is CartSelection{
 try{
  const x=v as CartSelection;
  id(x.variantId);id(x.revision);
  return typeof x.description==='string'&&Number.isSafeInteger(x.quantity)&&x.quantity>0&&x.quantity<=10000&&(x.unitCentavos===null||Number.isSafeInteger(x.unitCentavos));
 }catch{return false;}
}

export function isResume(op:Operation){
 return op.module==='erp'&&op.path==='order-draft-close'&&(op.body as {command?:Row}).command?.nextState==='Resumed';
}

// Only the originating cart may finish this command. The operational envelope
// also retains the lines, even if the originating tab becomes unavailable.
export type Resume={scope:string;op:Operation;lines:CartSelection[];receipt?:Receipt;adopted?:boolean};
const marker=(scope:string)=>scope+'/awaiting-resume';
const same=(a:unknown,b:unknown)=>JSON.stringify(a)===JSON.stringify(b);
const hold='Return to Counter in the original tab and branch. Check browser storage and recheck the exact request. If the tab is lost, ask a supervisor to reconcile the order.';
function put(key:string,value:unknown){
 const bytes=JSON.stringify(value);
 sessionStorage.setItem(key,bytes);
 if(sessionStorage.getItem(key)!==bytes)throw Error(hold);
}
function cart(scope:string):unknown[]{
 const value=JSON.parse(sessionStorage.getItem(scope+'/cart')??'[]');
 if(!Array.isArray(value))throw Error(hold);
 return value;
}
export function prepareResume(scope:string,op:Operation,lines:CartSelection[]){
 try{
  if(!lines.length||lines.length>100||!lines.every(validCart)||cart(scope).length||sessionStorage.getItem(scope+'/cart-sale'))throw Error();
  put(marker(scope),{scope,op,lines});
 }catch{throw Error('Cannot preserve the parked order. Check the existing cart and browser storage. No request was sent.');}
 return op;
}
export function reviewedResume(scope:string,op:Operation,original?:Resume):Resume{
 const saved=JSON.parse(sessionStorage.getItem(marker(scope))??'null') as Resume|null;
 if(!saved||saved.scope!==scope||!same(saved.op,op)||!Array.isArray(saved.lines)||!saved.lines.length||saved.lines.length>100||!saved.lines.every(validCart)||
    (original&&(original.scope!==scope||!same(original.op,op)||!same(original.lines,saved.lines))))throw Error(hold);
 if(saved.adopted&&!saved.receipt)throw Error(hold);
 if(saved.receipt)verifyResumeReceipt(op,saved.receipt);
 return saved;
}
export function resumeNotice(scope:string,op:Operation,allowed:boolean,original?:Resume){
 if(!allowed)return {blocked:true,message:hold};
 try{
  const saved=reviewedResume(scope,op,original);
  if(saved.adopted)return {blocked:false,message:'Cart saved. Recheck the exact request to finish recovery before continuing.'};
  const current=cart(scope);
  if(current.length&&(!saved.receipt||!same(current,saved.lines)))
   return {blocked:true,message:'Another cart is present. Neither order was replaced. Ask a supervisor to reconcile both orders.'};
  return {blocked:false,message:'Check browser storage and recheck the exact request before using this cart.'};
 }catch{return {blocked:true,message:hold};}
}
export function verifyResumeReceipt(op:Operation,receipt:Receipt){
 const command=(op.body as {command:Row}).command;
 if(receipt.result.state!=='Resumed'||receipt.result.draftId!==id(command.draftId)||receipt.result.version!==version(command.expectedVersion)+1)throw Error(hold);
}

// Synchronous write/read barriers precede pending retirement in both profiles.
// A crash before the adopted stamp can only reconcile the same saved lines.
// After that stamp, even an empty cart is never an invitation to restore again.
export function adoptResume(scope:string,op:Operation,receipt:Receipt,original?:Resume){
 verifyResumeReceipt(op,receipt);
 const saved=reviewedResume(scope,op,original);
 if(saved.adopted)return;
 const current=cart(scope);
 if(sessionStorage.getItem(scope+'/cart-sale')||current.length&&(!saved.receipt||!same(current,saved.lines)))throw Error(hold);
 put(marker(scope),{...saved,receipt});
 if(!current.length)put(scope+'/cart',saved.lines);
 if(!same(cart(scope),saved.lines))throw Error(hold);
 put(marker(scope),{...saved,receipt,adopted:true});
}
export function retireResume(scope:string,op:Operation){
 try{
  if(reviewedResume(scope,op).adopted)sessionStorage.removeItem(marker(scope));
 }catch{/* The adopted stamp is inert. Only a matching pending operation can invoke adoption. */}
}
