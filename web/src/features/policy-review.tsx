import {useLayoutEffect,useRef,useState} from 'react';
import {type Operation} from '../qualification-api';
import {Btn,type Context} from '../qualification-shared';
import {ConfirmDialog} from '../ui/Dialog';

// Each editor is keyed by its business selection. A refresh can invalidate a
// review, but only explicit reselection may replace its original revision.
export function PolicyReview({c,valid,current,verify,make,done,title,review,confirm,body,critical=false}:{
 c:Context;valid:boolean;current:boolean;verify:()=>Promise<boolean>;make:()=>Operation;
 done:()=>void;title:string;review:string;confirm:string;body:string;critical?:boolean
}){
 const [open,setOpen]=useState(false),[checking,setChecking]=useState(false),[expired,setExpired]=useState(false);
 const active=useRef(false);
 useLayoutEffect(()=>{
  active.current=current;
  if(!current)setExpired(true);
  return()=>{active.current=false;};
 },[current]);
 async function submit(){
  if(checking||!active.current||!valid||c.busy||expired)return;
  setChecking(true);
  const unchanged=await verify().catch(()=>false);
  if(!active.current)return;
  setChecking(false);setOpen(false);
  if(!unchanged){setExpired(true);c.refresh();return;}
  await c.run(make,{title,critical,onSuccess:done});
 }
 if(!current||expired)return <p role="alert">This review has expired. Select the record again and check its latest policy.</p>;
 return <><Btn disabled={c.busy||checking||!valid} onClick={()=>setOpen(true)}>{review}</Btn>
 <ConfirmDialog open={open} title={title+'?'} body={body} confirmLabel={confirm} busy={checking||c.busy}
  onClose={()=>{if(!checking)setOpen(false);}} onConfirm={()=>void submit()}/></>;
}
