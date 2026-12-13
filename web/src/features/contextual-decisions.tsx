import {shortCode} from '../ui/Humanize';
import {useState,useRef,useLayoutEffect} from 'react';
import {erp,money,uid,id,version,type Row} from '../qualification-api';
import {Input,Btn,bounded,str,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';

// Original immutable queue commands supply all identities. Never accept typed audit IDs.
export function QueueDecision({c,row,kind,current}:{c:Context;row:Row;kind:'stock'|'overdue';current:(original:Row)=>boolean}){
 const [open,setOpen]=useState(false),[why,setWhy]=useState(''),[findings,setFindings]=useState('');
 const [original,setOriginal]=useState(row);
 const selected=open?original:row;
 const command=selected.command as Row;
 const facts=[
  kind==='stock'?'Request '+shortCode(command.requestId)+' · '+str(selected.kindLabel)+' · '+str(selected.item)+' · '+str(selected.quantityLabel)+' at '+str(selected.location):
   'Document '+str(command.reference)+' '+shortCode(command.documentId)+' · '+str(selected.customer)+' · maximum '+money(command.amountCentavos),
  'Source '+shortCode(command.sourceId),'Requester '+shortCode(selected.requesterId??selected.requestedBy),str(command.businessDate),str(command.reason)
 ].join(' · ');
 const independent=(selected.requesterId??selected.requestedBy)!==c.actor;
 const valid=independent&&current(selected)&&!!why.trim()&&(kind!=='stock'||!!findings.trim());
 const eligible=useRef(false);
 useLayoutEffect(()=>{eligible.current=open&&valid;return()=>{eligible.current=false;};},[open,valid]);
 function build(){if(!eligible.current)throw Error('Original request is stale or not independently eligible. Refresh and review again.');
  return kind==='stock'?erp('stock-discrepancy-investigation',{investigationId:uid(),requestId:id(command.requestId),rootCause:bounded(why,160),findings:bounded(findings,500)}):erp('overdue-exception-approve',{exceptionId:uid(),partyId:id(command.customerId),documentId:id(command.documentId),requestedBy:id(selected.requestedBy),maxAmountCentavos:version(command.amountCentavos),reason:bounded(why,160)});
 }
 const title=kind==='stock'?'Investigate stock discrepancy':'Authorize overdue exception';
 return <><button type="button" className="secondary" disabled={c.busy||!independent||!current(selected)} onClick={()=>{setOriginal(row);setWhy('');setFindings('');setOpen(true);}}>{title}</button><Dialog open={open} onClose={()=>setOpen(false)} title={title} variant="drawer-right"><div className="form-stack"><p>{kind==='stock'?'Record independent findings against the original pending stock request and current stock version. This does not approve or post an adjustment.':'Authorize only the original customer, document, requester and proposed amount. This does not approve or originate the receivable. The server validates eligibility and rejects duplicate document exceptions.'}</p><p>{facts}</p><Input label={kind==='stock'?'Stock discrepancy root cause':'Overdue exception reason'} value={why} set={setWhy}/>{kind==='stock'&&<Input label="Stock discrepancy findings" value={findings} set={setFindings}/>}<Btn disabled={c.busy||!valid} onClick={()=>void c.run(build,{title,critical:true,confirmTitle:title+'?',confirmBody:facts+' · '+why.trim()+(findings?' · '+findings.trim():'')+'. Records this independent decision against the original request. No cash, stock or credit origination is performed.',confirmLabel:'Record independent decision',onSuccess:()=>setOpen(false)})}>Review independent decision</Btn></div></Dialog></>;
}
