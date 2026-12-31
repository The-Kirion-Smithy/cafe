import {businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useMemo,useState} from 'react';
import {sales,erp,uid,id,version,type Row} from '../qualification-api';
import {humanStatus,shortCode} from '../ui/Humanize';
import {useRead,Panel,Freshness,str,Btn,Loading} from '../qualification-shared';
import type {Context} from '../qualification-shared';

const STATIONS=['','BAR','HOT_KITCHEN','PASTRY','EXPO','UNASSIGNED'] as const;

const STATION_LABELS:Record<string,string>={
  '':'All stations',
  BAR:'Bar',
  HOT_KITCHEN:'Hot kitchen',
  PASTRY:'Pastry',
  EXPO:'Expo',
  UNASSIGNED:'Unassigned',
};

type StationLine={saleId:string;station:string;description:string;quantity:number;orderState:string};

function normalizeStationLines(rows:Row[]|undefined):StationLine[]{
  if(!Array.isArray(rows))return [];
  return rows.map(r=>({
    saleId:str(r.saleId),
    station:typeof r.station==='string'&&r.station.trim()?r.station.trim().toUpperCase():'UNASSIGNED',
    description:str(r.description),
    quantity:typeof r.quantity==='number'?r.quantity:Number(r.quantity)||1,
    orderState:str(r.orderState),
  }));
}

export function Kitchen(c:Context){
  const q=useRead<Row[]>(c,'sales','kitchen-queue','kitchen.read',true);
  const allStationLines=useRead<Row[]>(c,'erp',qualification?'kitchen-stations?limit=100&offset=0':'','kitchen.read',true,'sales');
  const branchPolicies=useRead<Row[]>(c,'erp',qualification?'branch-policies':'','kitchen.read',false,'sales');
  const [station,setStation]=useState<string>('');
  const [mobileLane,setMobileLane]=useState<'waiting'|'preparing'|'ready'>('waiting');
  const filteredStationLines=useRead<Row[]>(c,'erp',qualification&&station?'kitchen-stations?station='+encodeURIComponent(station)+'&limit=100&offset=0':'','kitchen.read',true,'sales');
  const [,setTick]=useState(0);

  useEffect(()=>{
    const tickTimer=window.setInterval(()=>setTick(t=>t+1),15000);
    const syncTimer=window.setInterval(()=>{
      if(!document.hidden&&!c.busy)c.refresh();
    },5000);
    return()=>{window.clearInterval(tickTimer);window.clearInterval(syncTimer);};
  },[c.busy,c.refresh]);

  const prepWarnMinutes=useMemo(()=>{
    const row=(branchPolicies.data??[]).find(r=>r.policyKey==='kitchen_prep_warning_minutes');
    if(!row||typeof row.effectiveValueJson!=='string')return 10;
    try{const n=Number(JSON.parse(row.effectiveValueJson));return Number.isFinite(n)&&n>0?n:10;}catch{return 10;}
  },[branchPolicies.data]);

  const stationBySale=useMemo(()=>{
    const map=new Map<string,StationLine[]>();
    for(const line of normalizeStationLines(allStationLines.data)){
      const list=map.get(line.saleId)??[];
      list.push(line);
      map.set(line.saleId,list);
    }
    return map;
  },[allStationLines.data]);

  const filteredSaleIds=useMemo(()=>{
    if(!qualification||!station)return null;
    const source=filteredStationLines.data?normalizeStationLines(filteredStationLines.data):normalizeStationLines(allStationLines.data).filter(x=>x.station===station);
    return new Set(source.map(x=>x.saleId));
  },[station,filteredStationLines.data,allStationLines.data]);

  const tickets=useMemo(()=>{
    const raw=q.data??[];
    return raw.map(r=>{
      const saleId=str(r.saleId);
      const routedLines=stationBySale.get(saleId)??[];
      const stations=[...new Set(routedLines.map(x=>x.station))];
      const effectiveStations=stations.length?stations:['UNASSIGNED'];
      const displayLines=routedLines.length
        ?routedLines.map(x=>({description:x.description,quantity:x.quantity,station:x.station}))
        :Array.isArray(r.lines)
          ?(r.lines as Row[]).map(l=>({description:str(l.description),quantity:typeof l.quantity==='number'?l.quantity:Number(l.quantity)||1,station:'UNASSIGNED'}))
          :[{description:str(r.description),quantity:typeof r.quantity==='number'?r.quantity:Number(r.quantity)||1,station:'UNASSIGNED'}];
      const stage: 'waiting'|'preparing'|'ready' =
        r.state==='Ready'?'ready':r.state==='Preparing'?'preparing':'waiting';
      return {row:r,saleId,stations:effectiveStations,lines:displayLines,stage};
    });
  },[q.data,stationBySale]);

  const visibleTickets=useMemo(()=>{
    if(!station)return tickets;
    return tickets.filter(t=>filteredSaleIds?filteredSaleIds.has(t.saleId):t.stations.includes(station));
  },[tickets,station,filteredSaleIds]);

  const stationCounts=useMemo(()=>{
    const counts:Record<string,number>={'':tickets.length,BAR:0,HOT_KITCHEN:0,PASTRY:0,EXPO:0,UNASSIGNED:0};
    for(const t of tickets){
      for(const st of t.stations){
        counts[st]=(counts[st]??0)+1;
      }
    }
    return counts;
  },[tickets]);

  const ticketAge=(r:Row)=>{
    const ts=typeof r.confirmedAt==='string'?r.confirmedAt:typeof r.deliveredAt==='string'?r.deliveredAt:typeof r.createdAt==='string'?r.createdAt:'';
    if(!ts||!Number.isFinite(Date.parse(ts)))return {label:'Active',delayed:false};
    const mins=Math.max(0,Math.floor((Date.now()-Date.parse(ts))/60000));
    return {label:mins<1?'Just now':`${mins}m ago`,delayed:mins>=prepWarnMinutes};
  };

  const columns:[ 'waiting'|'preparing'|'ready', string ][]=[
    ['waiting','Waiting queue'],
    ['preparing','Preparing'],
    ['ready','Ready for handoff'],
  ];

  return (
    <div className="thermal-stack kds-workspace">
      <div className="kds-toolbar">
        <div className="kds-station-pills" role="group" aria-label="Station filter">
          {STATIONS.map(st=>{
            const active=station===st;
            const count=stationCounts[st]??0;
            return (
              <button
                key={st||'ALL'}
                type="button"
                className={'kds-station-pill'+(active?' active':'')}
                aria-pressed={active}
                onClick={()=>setStation(st)}
              >
                <span>{STATION_LABELS[st]??st}</span>
                <span className="kds-pill-count">{count}</span>
              </button>
            );
          })}
        </div>
        <div className="kds-toolbar-meta">
          <Freshness q={q}/>
        </div>
      </div>

      {q.data?(
        <>
          <div className="kds-mobile-tabs" role="tablist" aria-label="Kitchen status lane">
            {columns.map(([stage,title])=>{
              const count=visibleTickets.filter(t=>t.stage===stage).length;
              return (
                <button
                  key={stage}
                  type="button"
                  role="tab"
                  aria-selected={mobileLane===stage}
                  className={mobileLane===stage?'active':''}
                  onClick={()=>setMobileLane(stage)}
                >
                  <span>{title.replace(' queue','').replace(' for handoff','')}</span>
                  <span>({count})</span>
                </button>
              );
            })}
          </div>
          <div className="kds-board">
            {columns.map(([stage,title])=>{
              const colTickets=visibleTickets.filter(t=>t.stage===stage);
              return (
                <section key={stage} className={'kds-column'+(mobileLane!==stage?' mobile-hidden':'')} aria-label={title}>
                <header className="kds-column-head">
                  <h2>{title}</h2>
                  <span className="kds-col-count">{colTickets.length}</span>
                </header>
                {colTickets.length===0?(
                  <div className="kds-empty">
                    {station?`No ${title.toLowerCase()} tickets for ${STATION_LABELS[station]??station}.`:`No tickets in ${title.toLowerCase()}.`}
                  </div>
                ):(
                  <div className="kds-ticket-list">
                    {colTickets.map(({row:r,saleId,stations:stList,lines})=>{
                      const age=ticketAge(r);
                      const visibleLines=station?lines.filter(l=>l.station===station):lines;
                      const shownLines=visibleLines.length?visibleLines:lines;
                      return (
                        <article className={'kds-ticket'+(age.delayed?' delayed':'')} key={saleId}>
                          <div className="kds-ticket-head">
                            <div>
                              <span className="kitchen-ref">Ticket {shortCode(saleId,'#')}</span>
                              <div className="kds-badges">
                                {stList.map(st=>(
                                  <span className={'kds-station-badge st-'+st.toLowerCase()} key={st}>{STATION_LABELS[st]??st}</span>
                                ))}
                                <span className="pill">{humanStatus(r.state)}</span>
                              </div>
                            </div>
                            <span className={'kitchen-age'+(age.delayed?' delayed':'')}>{age.label}</span>
                          </div>

                          <h3 className="kds-ticket-title">{str(r.description)} × {str(r.quantity)}</h3>

                          <ul className="kds-line-list">
                            {shownLines.map((line,i)=>(
                              <li key={i} className="kds-line-item">
                                <span className="kds-line-qty">{line.quantity}×</span>
                                <span className="kds-line-desc">{line.description}</span>
                                {!station&&line.station!=='UNASSIGNED'&&<span className="kds-line-st">{STATION_LABELS[line.station]??line.station}</span>}
                              </li>
                            ))}
                          </ul>

                          <div className="kds-ticket-action">
                            {!r.deliveredAt?(
                              <Btn
                                disabled={c.busy||!c.grant('sales','kitchen-ack')}
                                onClick={()=>c.run(()=>sales('kitchen-ack',{saleId:id(r.saleId),version:version(r.version),outboxId:id(r.outboxId)}))}
                              >
                                Accept ticket
                              </Btn>
                            ):r.state==='Confirmed'?(
                              <Btn
                                disabled={c.busy||!c.grant('sales','prepare')}
                                onClick={()=>c.run(()=>sales('prepare',{saleId:id(r.saleId),version:version(r.version)}))}
                              >
                                Start preparation
                              </Btn>
                            ):r.state==='Preparing'?(
                              <Btn
                                disabled={c.busy||!c.grant('sales','ready')}
                                onClick={()=>c.run(()=>sales('ready',{saleId:id(r.saleId),version:version(r.version)}))}
                              >
                                Mark ready
                              </Btn>
                            ):(
                              <p className="kds-handoff-note">Awaiting cashier handoff</p>
                            )}
                            {qualification&&(c.grant('sales','kitchen-ack')||c.grant('sales','confirm-cart'))&&(
                              <button
                                type="button"
                                className="secondary compact-btn"
                                style={{marginTop:'6px',width:'100%'}}
                                disabled={c.busy}
                                onClick={()=>void c.run(()=>erp('kitchen-ticket-print',{jobId:uid(),saleId:id(r.saleId),reason:'Kitchen station ticket copy'}),{title:'Kitchen ticket queued'})}
                              >
                                Queue kitchen ticket
                              </button>
                            )}
                          </div>
                        </article>
                      );
                    })}
                  </div>
                )}
              </section>
            );
          })}
          </div>
        </>
      ):(
        <Panel title="Paid preparation queue"><Loading q={q}/></Panel>
      )}
    </div>
  );
}
