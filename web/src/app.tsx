import {useEffect,useState,type ReactNode} from 'react';
import {health,label,type ProbeResult} from './api.mjs';
type Route = 'login'|'owner'|'pos'|'kitchen'|'admin'|'erp'|'setup'|'status';
const routes: {id:Route;name:string;group:string;description:string}[]=[
 {id:'login',name:'Sign in',group:'Access',description:'Named operator access'},
 {id:'owner',name:'Overview',group:'Workspace',description:'Branch and cashier visibility'},
 {id:'pos',name:'Point of sale',group:'Workspace',description:'Cash custody and checkout'},
 {id:'kitchen',name:'Kitchen display',group:'Workspace',description:'Paid preparation queue'},
 {id:'erp',name:'Inventory & finance',group:'Management',description:'Source-linked operations'},
 {id:'admin',name:'Administration',group:'Management',description:'Roles, policies and devices'},
 {id:'setup',name:'First-run setup',group:'Management',description:'Readiness and onboarding'},
 {id:'status',name:'System status',group:'Access',description:'Live server diagnostics'}
];
function readRoute():Route|'unknown' {
 const value=location.hash.replace(/^#\/?/,'');
 return value===''?'login':routes.some(x=>x.id===value)?value as Route:'unknown';
}
const checking:ProbeResult={state:'checking'};
function useHealth(){
 const [value,setValue]=useState<[ProbeResult,ProbeResult]>([checking,checking]);
 const [revision,setRevision]=useState(0);
 useEffect(()=>{
  let active=true;
  const controller=new AbortController();
  const timer=window.setTimeout(()=>controller.abort(),8000);
  health(fetch,controller.signal).then(result=>{if(active)setValue(result);}).finally(()=>clearTimeout(timer));
  return()=>{active=false;clearTimeout(timer);controller.abort();};
 },[revision]);
 return {value,refresh:()=>{setValue([checking,checking]);setRevision(n=>n+1);}};
}
function Unavailable({title,description}:{title:string;description:string}){
 return <div className="unavailable"><span className="lock" aria-hidden="true">▣</span><h2>{title}</h2><p>{description}</p><a className="secondary" href="#/status">Check system status</a></div>;
}
function AccessNote(){return <div className="notice" role="note"><strong>Access restricted</strong><span>Browser session and branch discovery are not yet published by the platform. No user or branch is authenticated. Operational data and mutations remain unavailable.</span></div>;}
function Login(){
 return <div className="login-grid"><section className="login-panel"><span className="eyebrow">OPERATOR ACCESS</span><h1>Welcome to your workspace.</h1><p>Sign in with a named account and an authorized branch to begin.</p><AccessNote/><p className="muted">Credential entry is disabled until the server provides its secure browser login contract. No passwords or session tokens are collected by this screen.</p><a href="#/status" className="primary">View connection status</a></section><aside className="login-aside"><span className="eyebrow">CAFE ERP</span><h2>One workspace.<br/>Every service.</h2><p>Sales, kitchen, cash custody and inventory — with one authoritative transaction history.</p><div className="aside-rule"/><span>Branch-local operations · Owner visibility</span></aside></div>;
}
function Overview(){return <><AccessNote/><div className="metric-grid">{['Net sales','Drawer variance','Stock availability','Branch freshness'].map(x=><section className="metric" key={x}><span>{x}</span><strong>—</strong><small>Not available</small></section>)}</div><section className="panel"><h2>Branch activity</h2><Unavailable title="No authorized branch data" description="Owner reporting requires a confirmed session, branch scope and ledger-backed reporting API. A missing result is not zero."/></section></>;}
function Pos(){return <><AccessNote/><div className="pos-grid"><section className="panel"><div className="panel-head"><div><span className="eyebrow">CATALOG</span><h2>Products</h2></div><span className="pill">Unavailable</span></div><Unavailable title="Catalog not connected" description="A qualified catalog, active drawer and branch permission are required before order entry."/></section><section className="panel basket"><span className="eyebrow">CURRENT ORDER</span><h2>Order summary</h2><div className="notice"><strong>No active shift</strong><span>Shift status has not been verified.</span></div><dl><dt>Subtotal</dt><dd>—</dd><dt>Total due</dt><dd>—</dd></dl><p className="muted">Checkout unavailable. A server-frozen bill and full confirmed payment are required before preparation.</p></section></div></>;}
function Kitchen(){return <><AccessNote/><section className="panel"><div className="panel-head"><h2>Station queue</h2><span className="pill">Not connected</span></div><div className="station-grid">{['Awaiting preparation','Preparing','Ready for handoff'].map(x=><section className="station" key={x}><h3>{x}</h3><p>Queue unavailable</p></section>)}</div><p className="muted">No ticket count or dispatch success is inferred. Financial and customer details are excluded.</p></section></>;}
function Admin(){return <><AccessNote/><div className="panel"><h2>Administration</h2><div className="rows">{[['Company & branches','Defaults, overrides and branch membership'],['Role permissions','Effective module and action grants'],['Devices & printers','Device authority, printer configuration'],['Audit & policy','Versioned policy and immutable history']].map(([a,b])=><div key={a}><span><strong>{a}</strong><small>{b}</small></span><span className="pill">Unavailable</span></div>)}</div></div></>;}
function Erp(){return <><AccessNote/><section className="panel"><h2>Operational ledgers</h2><div className="rows">{['Catalog & recipes','Stock & movements','Purchasing (PR / PO / RR)','Payables & receivables','Journal & financial reports','Refunds & settlements'].map(x=><div key={x}><strong>{x}</strong><span className="pill">Unavailable</span></div>)}</div></section></>;}
function Setup(){return <><AccessNote/><section className="panel"><h2>Readiness</h2><div className="rows">{['Company and branch','Business policy','Named users and roles','Tender methods','Catalog and opening stock','Kitchen and printers'].map((x,i)=><div key={x}><span>{i+1}. {x}</span><span className="pill">Not verified</span></div>)}</div><p>Readiness must come from the server. No setup step has been marked complete.</p></section></>;}
function Status({value,refresh}:{value:[ProbeResult,ProbeResult];refresh:()=>void}){
 return <section className="panel"><div className="panel-head"><h2>Branch server diagnostics</h2><button className="secondary" onClick={refresh}>Refresh checks</button></div><div className="rows" aria-live="polite"><div><span>Server liveness<small>GET /health/live</small></span><strong>{label(value[0],'Live')}</strong></div><div><span>Database readiness<small>GET /health/ready</small></span><strong>{label(value[1],'Ready')}</strong></div><div><span>Browser session</span><strong>Not verified</strong></div><div><span>Offline sales / central sync</span><strong>Disabled</strong></div></div><p className="muted">A healthy server is not proof of authenticated access or enabled business modules. No transaction is recorded by these checks.</p></section>;
}
export function App(){
 const [route,setRoute]=useState(readRoute);
 const [nav,setNav]=useState(false);
 const {value,refresh}=useHealth();
 useEffect(()=>{const update=()=>{setRoute(readRoute());setNav(false);};window.addEventListener('hashchange',update);return()=>window.removeEventListener('hashchange',update);},[]);
 const active=routes.find(x=>x.id===route);
 const views:Record<Route,ReactNode>={login:<Login/>,owner:<Overview/>,pos:<Pos/>,kitchen:<Kitchen/>,admin:<Admin/>,erp:<Erp/>,setup:<Setup/>,status:<Status value={value} refresh={refresh}/>};
 return <div className="shell"><a href="#main" className="skip" onClick={e=>{e.preventDefault();document.getElementById('main')?.focus();}}>Skip to content</a><header className="top"><a className="brand" href="#/login"><span className="mark" aria-hidden="true">C</span><span>Cafe <b>ERP</b><small>OPERATIONS WORKSPACE</small></span></a><div className="top-status"><span className="pill">Unauthenticated</span><a href="#/status" className="status-link">{label(value[1],'Server ready')}</a></div><button className="menu" onClick={()=>setNav(v=>!v)} aria-expanded={nav} aria-controls="navigation">Menu</button></header><aside id="navigation" className={'sidebar '+(nav?'open':'')}><div className="scope"><small>BRANCH CONTEXT</small><strong>No branch selected</strong><span>Session required</span></div><nav aria-label="Workspace navigation">{['Access','Workspace','Management'].map(g=><section key={g}><h2>{g}</h2>{routes.filter(x=>x.group===g).map(x=><a key={x.id} href={'#/'+x.id} aria-current={route===x.id?'page':undefined}>{x.name}<span aria-hidden="true">{x.id==='login'||x.id==='status'?'›':'▣'}</span></a>)}</section>)}</nav><footer>Restricted preview · No live business data</footer></aside><main id="main" tabIndex={-1}><div className="breadcrumb">Cafe ERP <span>/</span> {active?.group??'Unknown route'}</div>{route!=='login'&&<div className="page-title"><h1>{active?.name??'Page not found'}</h1><p>{active?.description??'Use navigation to return to a known workspace.'}</p></div>}{route==='unknown'?<Unavailable title="Unknown route" description="No operation was attempted."/>:views[route]}</main></div>;
}
