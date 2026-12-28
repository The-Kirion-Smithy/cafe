import {shortCode} from '../ui/Humanize';
import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import {erp,read,uid,id,version,type Row} from '../qualification-api';
import {Btn,Pick,str,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';

export function DraftSplit({c,row,available,lineName,tables,tablesReady}:{c:Context;row:Row;available:(original:Row)=>boolean;lineName:(r:Row)=>string;tables:Row[];tablesReady:boolean}){
 const [seatOpen,setSeatOpen]=useState(false),[seat,setSeat]=useState(''),[seatVersion,setSeatVersion]=useState<number|null>(null);
 const [open,setOpen]=useState(false),[parts,setParts]=useState(2),[alloc,setAlloc]=useState<string[][]>([]);
 const [original,setOriginal]=useState(row);
 const selected=open||seatOpen?original:row;
 const lines=Array.isArray(selected.lines)?selected.lines as Row[]:[];
 function reset(count:number){setParts(count);setAlloc(lines.map(r=>Array.from({length:count},(_,i)=>i===0?String(r.quantity):'0')));}
 const linked=tables.filter(t=>t.activeDraftId===selected.draftId).length===1;
 const table=tables.find(t=>t.activeDraftId===selected.draftId);
 const [association,setAssociation]=useState<Row>();
 const [suffixes,setSuffixes]=useState<string[]|null>(null);
 useEffect(()=>{
  if(!open)return;
  const abort=new AbortController();
  const cache=new Map<unknown,Promise<Row>>();
  async function suffix(line:Row){
   if(!line.modifierRevisionId&&!line.modifiers)return 'No modifiers';
   if(!cache.has(line.variantId))cache.set(line.variantId,read<Row>(c.branch,'erp','modifier-choices/'+id(line.variantId),abort.signal));
   const menu=await cache.get(line.variantId)!;
   if(!menu.revisionId||menu.revisionId!==line.modifierRevisionId||menu.variantId!==line.variantId)throw Error();
   return ((line.modifiers??[]) as Row[]).flatMap(pick=>{
    const group=(menu.groups as Row[]).find(g=>g.groupId===pick.groupId);
    if(!group)throw Error();
    return (pick.optionIds as string[]).map(optionId=>{
     const option=(group.options as Row[]).find(o=>o.optionId===optionId);
     if(!option)throw Error();
     return str(group.name)+' — '+str(option.name);
    });
   }).join(', ')||'No modifiers';
  }
  Promise.all((original.lines as Row[]).map(suffix)).then(labels=>{if(!abort.signal.aborted)setSuffixes(labels);})
   .catch(()=>{if(!abort.signal.aborted)setSuffixes([]);});
  return()=>abort.abort();
 },[open,original,c.branch]);
 const label=(line:Row,i:number)=>lineName(line)+' · '+(suffixes?.[i]??'Checking original choices');
 const valid=!!suffixes?.length&&table?.tableId===association?.tableId&&table?.version===association?.version&&available(selected)&&tablesReady&&linked&&lines.length>0&&alloc.length===lines.length&&alloc.every((values,i)=>values.length===parts&&values.every(v=>/^\d+$/.test(v)&&Number.isSafeInteger(Number(v))&&Number(v)<=10000)&&values.reduce((s,v)=>s+Number(v),0)===lines[i].quantity)&&Array.from({length:parts},(_,j)=>alloc.some(values=>Number(values[j])>0)).every(Boolean);
 const eligible=useRef(false);
 useLayoutEffect(()=>{eligible.current=open&&valid;return()=>{eligible.current=false;};},[open,valid]);
 function command(){if(!eligible.current)throw Error('Refresh the original parked draft and allocate every item exactly once.');return erp('order-draft-split',{splitId:uid(),parentDraftId:id(selected.draftId),expectedParentVersion:version(selected.version),parts:Array.from({length:parts},(_,j)=>({childDraftId:uid(),labelSuffix:String(j+1),lines:lines.flatMap((r,i)=>Number(alloc[i][j])>0?[{...r,quantity:Number(alloc[i][j])}]:[])}))});}
 const eligibleTables=tables.filter(t=>t.enabled===true&&t.status==='Available'&&!t.activeDraftId&&!t.activeReservationId);
 const seatReady=tablesReady&&available(selected)&&selected.channel==='DineIn'&&!!eligibleTables.some(t=>t.tableId===seat&&t.version===seatVersion);
 return <>{row.channel==='DineIn'&&!linked&&<><button type="button" className="secondary compact-btn" disabled={c.busy||!tablesReady||!available(row)} onClick={()=>{setOriginal(row);setSeat('');setSeatVersion(null);setSeatOpen(true);}}>Seat parked dine-in order</button><Dialog open={seatOpen} onClose={()=>setSeatOpen(false)} title="Seat parked dine-in order" variant="drawer-right"><div className="form-stack"><p>Associate this original parked dine-in order with an available dining table. This records seating only and creates no sale or payment. Only a table-linked draft can currently be split.</p><Pick label="Available dining table" rows={eligibleTables} field="tableId" display={t=>str(t.label)} value={seat} set={v=>{setSeat(v);const t=eligibleTables.find(t=>t.tableId===v);setSeatVersion(typeof t?.version==='number'?t.version:null);}}/><Btn disabled={c.busy||!seatReady} onClick={()=>void c.run(()=>{if(!seatReady)throw Error('Refresh the original draft and available table.');return erp('cafe-table-status',{tableId:id(seat),expectedVersion:seatVersion,status:'Occupied',activeDraftId:id(selected.draftId)});},{title:'Seat parked dine-in order',critical:true,confirmTitle:'Seat this parked order?',confirmBody:'Binds the original parked draft to the reviewed available table. No stock or payment effect occurs.',confirmLabel:'Record seating',onSuccess:()=>setSeatOpen(false)})}>Review seating</Btn></div></Dialog></>}<button type="button" className="secondary compact-btn" disabled={c.busy||!tablesReady||!linked||!available(selected)} onClick={()=>{setOriginal(row);setAssociation(table);setSuffixes(null);setParts(2);setAlloc((row.lines as Row[]).map(r=>[String(r.quantity),'0']));setOpen(true);}}>Split parked order</button><Dialog open={open} onClose={()=>setOpen(false)} title="Split parked order" variant="drawer-right"><div className="form-stack"><p>Allocate the original quantities across two to ten parked orders. Every original item and modifier is preserved. No payment, stock reservation or sale is created.</p><p>Order {shortCode(selected.draftId)} · {str(association?.label)}</p>
 {suffixes?.length===0&&<p role="alert">Original modifier names unavailable. This order cannot be split safely.</p>}
 <label>Number of parked orders<select aria-label="Number of parked orders" value={parts} onChange={e=>reset(Number(e.target.value))}>{Array.from({length:9},(_,i)=><option key={i+2}>{i+2}</option>)}</select></label>{lines.map((line,i)=><fieldset key={i}><legend>{label(line,i)} · original quantity {str(line.quantity)}</legend>{Array.from({length:parts},(_,j)=><label key={j}>Order {j+1} quantity<input aria-label={`Item ${i+1}, order ${j+1} quantity`} inputMode="numeric" value={alloc[i]?.[j]??''} onChange={e=>setAlloc(old=>old.map((values,k)=>k===i?values.map((v,n)=>n===j?e.target.value:v):values))}/></label>)}</fieldset>)}<p>Every child needs at least one item. Each original line must reconcile exactly. Changed or unavailable drafts must be reviewed again.</p><Btn disabled={c.busy||!valid} onClick={()=>void c.run(command,{title:'Split parked order',critical:true,confirmTitle:'Split this parked order?',confirmBody:'Order '+shortCode(selected.draftId)+' · '+str(association?.label)+'. '+lines.map((r,i)=>label(r,i)+' × '+str(r.quantity)+' → '+(alloc[i]??[]).map((n,j)=>'Order '+(j+1)+' × '+n).join(', ')).join('. ')+'. Closes the original parked draft and creates the reviewed child drafts atomically. This does not confirm a sale.',confirmLabel:'Split order',onSuccess:()=>setOpen(false)})}>Review order split</Btn></div></Dialog></>;
}
