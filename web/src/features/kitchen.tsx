import {operational,qualification} from '../qualification-mode';
import {useOperationalRecovery} from '../operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {has,reason,ApiError,iam,request,change,withSessionLock,type Admin,type Effective} from '../iam';
import {read,execute,sales,erp,register,uid,id,version,cents,quantity,money,businessPath,type Operation,type Row,type Receipt} from '../qualification-api';
import {WorkspaceTabs} from '../ui/Tabs';
import {ExportBar} from '../ui/ExportBar';
import {ShiftCloseThermalPanel} from '../ui/PrintControls';
import { useRead, Panel, Freshness, str, Btn, Loading, Table } from '../qualification-shared';
import type { Context } from '../qualification-shared';

export function Kitchen(c:Context){
 const q=useRead<Row[]>(c,'sales','kitchen-queue','kitchen.read',true);
 const [station,setStation]=useState('');
 const stationLines=useRead<Row[]>(c,'erp',qualification?'kitchen-stations'+(station?'?station='+encodeURIComponent(station):''):'','kitchen.read',true,'sales');
 const ticketAge=(r:Row)=>{const ts=typeof r.confirmedAt==='string'?r.confirmedAt:typeof r.deliveredAt==='string'?r.deliveredAt:typeof r.createdAt==='string'?r.createdAt:'';if(!ts||!Number.isFinite(Date.parse(ts)))return 'Active';const mins=Math.max(0,Math.floor((Date.now()-Date.parse(ts))/60000));return mins<1?'Just now':`${mins}m ago`;};
 const stations=['','BAR','HOT_KITCHEN','PASTRY','EXPO','UNASSIGNED'];
 return <div className="thermal-stack"><Panel title="Paid preparation queue"><Freshness q={q}/>{q.data?<div className="station-grid">{q.data.length===0&&<p className="muted">No active kitchen tickets in queue.</p>}{q.data.map(r=>{const lineStations=Array.isArray(r.lines)?[...new Set((r.lines as Row[]).map(l=>typeof l.kitchenStation==='string'?l.kitchenStation:'').filter(Boolean))]:[];return <article className="station" key={str(r.saleId)}><div className="kitchen-card-head"><span className="kitchen-age">{ticketAge(r)}</span><span className="pill">{str(r.state)}</span>{lineStations.map(st=><span className="pill" key={st}>{st}</span>)}</div><span className="kitchen-ref">Ticket #{str(r.saleId).slice(0,8).toUpperCase()}</span><h3>{str(r.description)} × {str(r.quantity)}</h3>{Array.isArray(r.lines)&&<ul>{(r.lines as Row[]).map((line,i)=><li key={i}>{str(line.description)} × {str(line.quantity)}{typeof line.kitchenStation==='string'?' ['+line.kitchenStation+']':''}</li>)}</ul>}<div className="form-stack">{!r.deliveredAt?<Btn disabled={c.busy||!c.grant('sales','kitchen-ack')} onClick={()=>c.run(()=>sales('kitchen-ack',{saleId:id(r.saleId),version:version(r.version),outboxId:id(r.outboxId)}))}>Accept ticket</Btn>:r.state==='Confirmed'?<Btn disabled={c.busy||!c.grant('sales','prepare')} onClick={()=>c.run(()=>sales('prepare',{saleId:id(r.saleId),version:version(r.version)}))}>Start preparation</Btn>:r.state==='Preparing'?<Btn disabled={c.busy||!c.grant('sales','ready')} onClick={()=>c.run(()=>sales('ready',{saleId:id(r.saleId),version:version(r.version)}))}>Mark ready</Btn>:<p className="muted">Awaiting cashier handoff</p>}</div></article>;})}</div>:<Loading q={q}/>}</Panel>
 {qualification&&<Panel title="Kitchen station routing queue"><div className="action-row" role="group" aria-label="Station filter">{stations.map(st=><button key={st||'ALL'} type="button" className={station===st?'primary compact-btn':'secondary compact-btn'} onClick={()=>setStation(st)}>{st||'All stations'}</button>)}</div><Freshness q={stationLines}/>{stationLines.data?<Table rows={stationLines.data} cols={[['station','Station'],['orderState','State'],['description','Item'],['quantity','Qty'],['saleId','Ticket']]}/>:<Loading q={stationLines}/>}</Panel>}</div>;
}
