import {lazy,Suspense,useCallback,useEffect,useRef,useState,type FormEvent,type ReactNode} from 'react';
import {health,label,type ProbeResult} from './api.mjs';
import {iam,has,ApiError,reason,type Session,type Branch,type Effective} from './iam';
import {Administration} from './admin';
import {ConfirmDialog} from './ui/Dialog';
import {GuideDrawer} from './ui/GuideDrawer';
import {PRIMARY_ROUTES,landingRouteFrom,screenMeta,settingsAccessFrom,type RouteId} from './routes';
import {businessEnabled,operationalBuild,operational} from './qualification-mode';
const Qualification = (import.meta.env.MODE === 'operational' || import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS === '1') ? lazy(()=>import('./qualification')) : null;
const PeopleWorkspace = (import.meta.env.MODE === 'operational' || import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS === '1') ? lazy(()=>import('./people-documents')) : null;

type Route=RouteId;
const routes=PRIMARY_ROUTES;

function readHash():{route:Route|'unknown';subRoute:string}{
  const raw=location.hash.replace(/^#\/?/,'');
  const [head='',...rest]=raw.split('/');
  const route=head===''?'login':routes.some(x=>x.id===head)?head as Route:'unknown';
  return{route,subRoute:rest.join('/')};
}

function landingRoute(effective:Effective):Route{
  return landingRouteFrom(effective);
}

const checking:ProbeResult={state:'checking'};
function useHealth(){
  const [value,setValue]=useState<[ProbeResult,ProbeResult]>([checking,checking]);
  const [revision,setRevision]=useState(0);
  useEffect(()=>{
    let live=true;const c=new AbortController();const timer=window.setTimeout(()=>c.abort(),8000);
    health(fetch,c.signal).then(x=>{if(live)setValue(x);}).finally(()=>clearTimeout(timer));
    return()=>{live=false;clearTimeout(timer);c.abort();};
  },[revision]);
  return{value,refresh:()=>{setValue([checking,checking]);setRevision(x=>x+1);}};
}

function Note({title,children}:{title:string;children:ReactNode}){
  return <div className="notice"><strong>{title}</strong><span>{children}</span></div>;
}

function Login({onLogin,busy,error}:{onLogin:(u:string,p:string)=>Promise<void>;busy:boolean;error:string}){
  const [u,setU]=useState(''),[p,setP]=useState('');
  function submit(e:FormEvent){e.preventDefault();const password=p;setP('');void onLogin(u,password);}
  return (
    <div className="login-grid">
      <section className="login-panel">
        <span className="eyebrow">OPERATOR ACCESS</span>
        <h1>Welcome to your workspace.</h1>
        <p>Sign in with your named operator account.</p>
        {error&&<div className="notice" role="alert">{error}</div>}
        <form className="form-stack login-form" onSubmit={submit}>
          <label>Username<input required autoComplete="username" autoCapitalize="none" autoCorrect="off" spellCheck={false} value={u} onChange={e=>setU(e.target.value)} disabled={busy}/></label>
          <label>Password<input required type="password" autoComplete="current-password" value={p} onChange={e=>setP(e.target.value)} disabled={busy}/></label>
          <button type="submit" className="primary" disabled={busy}>{busy?'Signing in…':'Sign in'}</button>
        </form>
        <a href="#/status" className="status-link">Connection status</a>
      </section>
      <aside className="login-aside">
        <span className="eyebrow">CAFE ERP</span>
        <h2>One workspace.<br/>Every service.</h2>
        <p>Sales, kitchen, cash custody and inventory — one authoritative transaction history.</p>
        <div className="aside-rule"/>
        <span>Branch-local operations · Owner visibility</span>
      </aside>
    </div>
  );
}

const MODULE_LABELS:Record<string,{name:string;detail:string}>={
  sales:{name:'Point of Sale & Kitchen',detail:'Counter orders, cash shifts, kitchen board, delivery & bookings'},
  erp:{name:'Inventory & Accounting',detail:'Menu catalog, recipes, stock balances, purchasing & financial reports'},
  people:{name:'Staff & Attendance',detail:'Employee directory, time clock & shift attendance'},
  documents:{name:'Internal Documents',detail:'Issued receipts, reprints & document records'},
  platform:{name:'Core Platform',detail:'Terminal pairing, device custody & audit trail'},
  iam:{name:'Users & Roles',detail:'Named staff accounts & branch access control'},
};

function Overview({branch,effective,admin}:{branch:Branch;effective:Effective;admin:boolean}){
  const enabledCount=effective.features.filter(f=>f.enabled&&f.available).length;
  const availableDisabled=effective.features.filter(f=>f.available&&!f.enabled&&f.feature!=='iam');
  return (
    <div className="thermal-stack">
      <section className="setup-welcome-banner" role="region" aria-label="Branch workspace home">
        <div className="setup-welcome-copy">
          <span className="eyebrow">BRANCH HOME · {branch.name}</span>
          <h2>{availableDisabled.length>0?'Activate your café modules to begin':'Welcome to '+branch.name}</h2>
          <p>{availableDisabled.length>0
            ?`${enabledCount} module${enabledCount===1?' is':'s are'} active. Enable Point of Sale and Inventory & Accounting in Guided Setup to start configuring registers, staff, and your menu.`
            :`${enabledCount} active café modules are ready for this branch.`}</p>
        </div>
        <div className="setup-welcome-actions">
          {admin&&<a href="#/setup" className="primary-link-btn">Open guided setup</a>}
          {admin&&<a href="#/admin" className="secondary-link-btn">Modules &amp; staff</a>}
        </div>
      </section>
      <section className="panel">
        <div className="panel-head">
          <div>
            <h2>Café modules</h2>
            <p className="muted">Modules enabled for this branch appear in your sidebar based on your role.</p>
          </div>
          {admin&&<a className="secondary compact-btn" href="#/admin">Manage modules</a>}
        </div>
        <div className="rows">
          {effective.features.map(f=>{
            const info=MODULE_LABELS[f.feature]??{name:f.feature,detail:'Branch capability'};
            return (
              <div key={f.feature}>
                <div>
                  <strong>{info.name}</strong>
                  <small className="muted">{info.detail}</small>
                </div>
                <span className={'pill '+(!f.available?'':f.enabled?'status-delivered':'status-pending')}>
                  {!f.available?'Unavailable':f.enabled?'Active':'Not enabled'}
                </span>
              </div>
            );
          })}
        </div>
      </section>
    </div>
  );
}

function SetupGuide({branch,effective,admin,deviceAccess,sales,erpAccess,pos,kitchen}:{branch:Branch;effective:Effective;admin:boolean;deviceAccess:boolean;sales:boolean;erpAccess:boolean;pos:boolean;kitchen:boolean}){
  const canRegisters=sales&&(has(effective,'sales','register.manage')||has(effective,'sales','recipe.manage'));
  const steps=[
    {step:'1. Users & role grants',detail:'Create named staff accounts and assign branch-scoped roles.',allowed:admin,href:'#/admin',cta:'Open Users & roles',blocked:'Requires IAM admin grant.'},
    {step:'2. Terminal & device custody',detail:'Pair and approve the counter or kitchen browser device.',allowed:deviceAccess,href:'#/devices',cta:'Open Terminal custody',blocked:'Requires device custody grant.'},
    {step:'3. Registers & recipe bindings',detail:'Configure cash drawers, thermal printers and menu recipe links.',allowed:canRegisters,href:'#/owner',cta:'Open Overview & approvals',blocked:'Requires register or recipe management grant.'},
    {step:'4. Storage, stock & menu catalog',detail:'Define locations, ingredients, initial stock and sellable menu variants.',allowed:erpAccess,href:'#/erp',cta:'Open Inventory & receiving',blocked:'Requires ERP inventory access.'},
    {step:'5. Daily counter & kitchen',detail:'Open a cashier shift and verify paid orders appear on the kitchen display.',allowed:pos||kitchen,href:pos?'#/pos':'#/kitchen',cta:pos?'Open Point of sale':'Open Kitchen display',blocked:'Requires cashier or kitchen grant.'}
  ];
  return (
    <section className="panel">
      <div className="scope-summary">
        <span className="eyebrow">FIRST-DAY ONBOARDING · {branch.name}</span>
        <h2>Branch setup checklist</h2>
        <p className="muted">Only tasks authorized for your current account are linked below. Live operational readiness still depends on server-verified configuration, paired device custody, and separate fiscal/hardware acceptance.</p>
      </div>
      <div className="rows">
        {steps.map(item=>(
          <div key={item.step}>
            <div>
              <strong>{item.step}</strong>
              <small className="muted">{item.detail}</small>
            </div>
            {item.allowed?<a className="pill" href={item.href}>{item.cta} →</a>:<span className="muted">{item.blocked}</span>}
          </div>
        ))}
      </div>
    </section>
  );
}

function Business({route}:{route:Route}){
  if(route==='pos')return <><Note title="Sales unavailable">The platform has not registered a qualified Sales API. No shift status or order data has been verified.</Note><div className="pos-grid"><section className="panel"><h2>Products</h2><div className="unavailable"><h3>Catalog not connected</h3><p>Checkout requires an authorized catalog and confirmed drawer custody.</p></div></section><section className="panel basket"><h2>Order summary</h2><Note title="Shift status unknown">No authoritative shift query is available.</Note><dl><dt>Subtotal</dt><dd>—</dd><dt>Total due</dt><dd>—</dd></dl><p>Payment unavailable.</p></section></div></>;
  if(route==='kitchen')return <><Note title="Kitchen unavailable">No qualified ticket projection or mutation endpoint exists.</Note><section className="panel"><h2>Station queue</h2><div className="station-grid">{['Awaiting preparation','Preparing','Ready for handoff'].map(x=><section className="station" key={x}><h3>{x}</h3><p>Queue unavailable</p></section>)}</div></section></>;
  return <section className="panel"><Note title="Capability unavailable">This workspace requires registered and authorized business APIs. No status or balance is inferred.</Note><div className="rows">{(route==='erp'?['Catalog & recipes','Stock & movements','Purchasing','Payables & receivables','Journal & reports']:['Company policy','Tenders','Catalog and stock','Kitchen and printers']).map(x=><div key={x}><strong>{x}</strong><span className="pill">Not verified</span></div>)}</div></section>;
}

function Status({value,refresh,session}:{value:[ProbeResult,ProbeResult];refresh:()=>void;session:Session|null}){
  return (
    <section className="panel">
      <div className="panel-head"><h2>Server diagnostics</h2><button type="button" className="secondary" onClick={refresh}>Refresh checks</button></div>
      <div className="rows" aria-live="polite">
        <div>Server liveness<strong>{label(value[0],'Live')}</strong></div>
        <div>Database readiness<strong>{label(value[1],'Ready')}</strong></div>
        <div>Browser session<strong>{session?'Authenticated':'Not verified'}</strong></div>
        <div>Offline sales / central sync<strong>Disabled</strong></div>
      </div>
    </section>
  );
}

export function App(){
  const [securityConfirm,setSecurityConfirm]=useState(false),[securityNotice,setSecurityNotice]=useState('');
  const [curPw,setCurPw]=useState(''),[newPw,setNewPw]=useState(''),[confirmPw,setConfirmPw]=useState(''),[pwBusy,setPwBusy]=useState(false),[pwMsg,setPwMsg]=useState(''),[pwErr,setPwErr]=useState('');
  const [hashState,setHashState]=useState(readHash),[nav,setNav]=useState(false),[guideOpen,setGuideOpen]=useState(false),[session,setSession]=useState<Session|null>(null),[branches,setBranches]=useState<Branch[]>([]),[branchId,setBranchId]=useState(''),[effective,setEffective]=useState<Effective|null>(null),[loading,setLoading]=useState(true),[busy,setBusy]=useState(false),[error,setError]=useState('');
  const route=hashState.route,subRoute=hashState.subRoute;
  const generation=useRef(0),selected=useRef(''),authBusy=useRef(false),lastRoute=useRef<Route|'unknown'|undefined>(undefined);
  const menuBtnRef=useRef<HTMLButtonElement>(null),closeNavBtnRef=useRef<HTMLButtonElement>(null),mainRef=useRef<HTMLElement>(null),headerRef=useRef<HTMLElement>(null),asideRef=useRef<HTMLElement>(null);
  const [isNarrow,setIsNarrow]=useState(()=>typeof window!=='undefined'&&window.matchMedia('(max-width: 860px)').matches);
  const {value,refresh:refreshHealth}=useHealth();

  useEffect(()=>{
    if(typeof window==='undefined')return;
    const mq=window.matchMedia('(max-width: 860px)');
    const onChange=(e:MediaQueryListEvent)=>setIsNarrow(e.matches);
    setIsNarrow(mq.matches);
    mq.addEventListener('change',onChange);
    return()=>mq.removeEventListener('change',onChange);
  },[]);

  const closeNav=useCallback((restoreFocus=false)=>{
    setNav(false);
    if(restoreFocus)window.requestAnimationFrame(()=>menuBtnRef.current?.focus());
  },[]);

  // Dismiss mobile/tablet overlay drawer cleanly on Escape key (Nairis UX-A04 / Modern Web Guidance).
  useEffect(()=>{
    if(!nav)return;
    closeNavBtnRef.current?.focus();
    const onKey=(e:KeyboardEvent)=>{
      if(e.key==='Escape'){e.preventDefault();closeNav(true);}
    };
    document.addEventListener('keydown',onKey);
    return()=>document.removeEventListener('keydown',onKey);
  },[nav,closeNav]);

  // Enforce focus containment & hide closed off-screen drawer from keyboard tab order on narrow screens.
  useEffect(()=>{
    const mainEl=mainRef.current as (HTMLElement & {inert?:boolean})|null;
    const headerEl=headerRef.current as (HTMLElement & {inert?:boolean})|null;
    const asideEl=asideRef.current as (HTMLElement & {inert?:boolean})|null;
    if(mainEl)mainEl.inert=isNarrow&&nav;
    if(headerEl)headerEl.inert=isNarrow&&nav;
    if(asideEl)asideEl.inert=isNarrow&&!nav;
    return()=>{
      if(mainEl)mainEl.inert=false;
      if(headerEl)headerEl.inert=false;
      if(asideEl)asideEl.inert=false;
    };
  },[nav,isNarrow]);

  const clear=useCallback(()=>{generation.current++;selected.current='';setSession(null);setBranches([]);setBranchId('');setEffective(null);},[]);
  const onError=useCallback((e:unknown)=>{if(e instanceof ApiError&&e.status===401){clear();setError('Session expired or revoked. Sign in again.');location.hash='/login';}else if(e instanceof ApiError&&e.status===403){setEffective(null);setError(reason(e));}},[clear]);
  const refresh=useCallback(async()=>{const id=++generation.current;let current:Effective|null=null;try{const s=await iam.session();const bs=await iam.branches();if(id!==generation.current)return null;setSession(s);setBranches(bs);const choice=bs.some(b=>b.branchId===selected.current)?selected.current:bs.length===1?bs[0].branchId:'';selected.current=choice;setBranchId(choice);if(!choice)setEffective(null);if(choice){const e=await iam.effective(choice);if(id===generation.current){if(e.branchId===choice){current=e;setEffective(e);}else setEffective(null);}}if(id===generation.current)setError('');return current;}catch(e){if(id!==generation.current)return null;clear();if(!(e instanceof ApiError&&e.status===401))setError(reason(e));return null;}finally{if(id===generation.current)setLoading(false);else if(!selected.current)setLoading(false);}},[clear]);
  useEffect(()=>{void refresh();return()=>{generation.current++;};},[refresh]);
  useEffect(()=>{if(session&&effective&&route==='login')location.hash='/'+landingRoute(effective);},[session,effective,route]);
  useEffect(()=>{const update=()=>{setHashState(readHash());setNav(false);};window.addEventListener('hashchange',update);return()=>window.removeEventListener('hashchange',update);},[]);
  useEffect(()=>{if(lastRoute.current!==undefined&&lastRoute.current!==route)mainRef.current?.focus({preventScroll:true});lastRoute.current=route;},[route]);
  useEffect(()=>{if(!session||busy)return;const focus=()=>{if(document.visibilityState==='visible')void refresh();};const onFocus=()=>void refresh();const timer=window.setInterval(onFocus,60000);window.addEventListener('focus',onFocus);window.addEventListener('online',onFocus);document.addEventListener('visibilitychange',focus);return()=>{clearInterval(timer);window.removeEventListener('focus',onFocus);window.removeEventListener('online',onFocus);document.removeEventListener('visibilitychange',focus);};},[session,busy,refresh]);

  async function login(u:string,p:string){if(authBusy.current)return;authBusy.current=true;setBusy(true);setError('');try{await iam.login(u,p);const e=await refresh();if(readHash().route==='login')location.hash='/'+(e?landingRoute(e):'owner');}catch(e){clear();setError(reason(e));}finally{authBusy.current=false;setBusy(false);}}
  async function logout(){if(authBusy.current)return;authBusy.current=true;setBusy(true);setError('');try{await iam.logout();clear();location.hash='/login';}catch(e){clear();setError('Sign-out not confirmed. '+reason(e));location.hash='/login';}finally{authBusy.current=false;setBusy(false);}}
  async function revokeAll(){
    if(authBusy.current||!session)return;authBusy.current=true;setBusy(true);setError('');setSecurityNotice('');
    try{await iam.revoke(session.actorId);clear();setSecurityNotice('All sessions for this account were signed out by the server. Retained transaction requests remain saved.');location.hash='/login';}
    catch(e){if(e instanceof ApiError&&(e.status===0||e.status>=500||e.status===401)){clear();setSecurityNotice('All-session sign-out is not confirmed. Local access is paused. Sign in as the same operator to recheck retained requests. A new sign-in does not prove older sessions were revoked; review Account security before making another explicit revocation.');location.hash='/login';}else setError(e instanceof Error&&['Another tab is handling this session. Refresh and retry.','Named operator changed. Refresh account security before continuing.','Browser session serialization unavailable.'].includes(e.message)?e.message:reason(e));}
    finally{setSecurityConfirm(false);authBusy.current=false;setBusy(false);}
  }
  async function selectBranch(id:string){if(authBusy.current||!branches.some(b=>b.branchId===id))return;const firstSelection=!selected.current;const n=++generation.current;selected.current=id;setBranchId(id);setEffective(null);setError('');try{const e=await iam.effective(id);if(n===generation.current&&e.branchId===id){setEffective(e);if(firstSelection&&(readHash().route==='login'||readHash().route==='owner'))location.hash='/'+landingRoute(e);}}catch(e){if(n===generation.current){setError(reason(e));onError(e);}}}

  const branch=branches.find(b=>b.branchId===branchId);
  const admin=has(effective,'iam','admin');
  const sales=businessEnabled&&!!effective?.features.some(f=>f.feature==='sales'&&f.enabled&&f.available);
  const erp=businessEnabled&&!!effective?.features.some(f=>f.feature==='erp'&&f.enabled&&f.available);
  const pos=sales&&has(effective,'sales','shift.read'), kitchen=sales&&has(effective,'sales','kitchen.read');
  const fulfillmentAccess=sales&&['delivery-rates.read','delivery.read','booking-resources.read','booking.read'].some(a=>has(effective,'sales',a));
  const deviceAccess=businessEnabled&&(admin||has(effective,'platform','device.pair'));
  const erpAccess=erp&&!!effective?.permissions.some(p=>p.feature==='erp');
  const menuAccess=erp&&(has(effective,'erp','catalog_read')||has(effective,'erp','catalog_write'));
  const reportsAccess=erp&&['stock_read','procurement_read','finance_read','journal_read'].some(a=>has(effective,'erp',a));
  const peopleAccess=businessEnabled&&['employee.read','employee.manage','attendance.self','attendance.manage','attendance.approve','incident.read','incident.write'].some(a=>has(effective,'people',a));
  const documentAccess=businessEnabled&&['read','issue','reprint','void'].some(a=>has(effective,'documents',a));

  const settingsAccess=settingsAccessFrom(effective);
  const setupAccess=admin||(sales&&(has(effective,'sales','register.manage')||has(effective,'sales','recipe.manage')))||(erp&&has(effective,'erp','stock_setup'));

  const ownerFinanceAccess=erp&&(has(effective,'erp','finance_read')||has(effective,'erp','journal_read'));
  const ownerSalesAccess=sales&&['report.read','approve-close','approve_void','evidence-resolve','approve-cash-operation','register.manage','physical-recovery-review','drawer-recovery-review','delivery-custody-review','delivery-custody-approve','delivery-custody-resolve'].some(a=>has(effective,'sales',a));
  const ownerAccess=ownerSalesAccess||ownerFinanceAccess;

  // Role-first navigation: only show routes the operator is authorized to use (hiding disabled clutter).
  const visible=routes.filter(x=>
    (session&&x.id==='account')||
    (!session&&x.id==='login')||
    (session&&x.id==='pos'&&pos)||
    (session&&x.id==='kitchen'&&kitchen)||
    (session&&x.id==='fulfillment'&&fulfillmentAccess)||
    (session&&x.id==='owner'&&ownerAccess)||
    (session&&x.id==='menu'&&menuAccess)||
    (session&&x.id==='erp'&&erpAccess)||
    (session&&x.id==='reports'&&reportsAccess)||
    (session&&x.id==='settings'&&settingsAccess)||
    (session&&x.id==='people'&&peopleAccess)||
    (session&&x.id==='documents'&&documentAccess)||
    (session&&x.id==='devices'&&deviceAccess)||
    (session&&admin&&x.id==='admin')||
    (session&&setupAccess&&x.id==='setup')
  );
  const navGroups=['Daily service','Operations','Administration','System'].filter(g=>visible.some(x=>x.group===g));
  const active=routes.find(x=>x.id===route);const restricted=route==='admin'&&!admin;

  let view:ReactNode;
  if(route==='status')view=<Status value={value} refresh={refreshHealth} session={session}/>;
  else if(loading)view=<section className="panel" aria-busy="true">Checking session…</section>;
  else if(!session)view=<Login onLogin={login} busy={busy} error={error}/>;
  else if(route==='account')view=(
    <div className="thermal-stack">
      <section className="panel">
        <h2>Change password</h2>
        <p className="muted">Update your password for @{session.username}. Use 14 to 128 characters. Other active sessions on other browsers are signed out automatically.</p>
        {pwErr&&<div className="notice" role="alert">{pwErr}</div>}
        {pwMsg&&<div className="notice" role="status">{pwMsg}</div>}
        <form className="form-stack" style={{maxWidth:'420px'}} onSubmit={async e=>{
          e.preventDefault();setPwErr('');setPwMsg('');
          if(newPw.length<14||newPw.length>128){setPwErr('New password must be 14 to 128 characters.');return;}
          if(newPw!==confirmPw){setPwErr('New password and confirmation do not match.');return;}
          if(newPw===curPw){setPwErr('New password must differ from current password.');return;}
          setPwBusy(true);
          try{await iam.changePassword(curPw,newPw);setCurPw('');setNewPw('');setConfirmPw('');setPwMsg('Password updated. Other active sessions were signed out.');}
          catch(err){setPwErr(reason(err));}
          finally{setPwBusy(false);}
        }}>
          <label>Current password<input type="password" autoComplete="current-password" value={curPw} onChange={e=>setCurPw(e.target.value)} required/></label>
          <label>New password (14+ characters)<input type="password" autoComplete="new-password" minLength={14} maxLength={128} value={newPw} onChange={e=>setNewPw(e.target.value)} required/></label>
          <label>Confirm new password<input type="password" autoComplete="new-password" minLength={14} maxLength={128} value={confirmPw} onChange={e=>setConfirmPw(e.target.value)} required/></label>
          <div className="action-row"><button type="submit" className="primary" disabled={pwBusy||!curPw||!newPw||!confirmPw}>{pwBusy?'Updating…':'Update password'}</button></div>
        </form>
      </section>
      <section className="panel"><h2>Sign out all sessions</h2><p>Signed in as {session.displayName}. This ends every session for your named account, including this browser.</p><p>Pending transaction recovery stays saved. Sign in as the same operator to recheck the original request. Do not repeat any cash, payout or physical effect.</p><button type="button" className="danger" disabled={busy} onClick={()=>setSecurityConfirm(true)}>Sign out all sessions</button></section>
    </div>
  );
  else if(route==='admin'&&branch&&effective&&!admin)view=<div role="alert"><Note title="Access denied">Administration requires an effective IAM admin grant.</Note></div>;
  else if(!branch||!effective)view=(
    <section className="panel">
      <h2>Branch access</h2>
      <p>{error||(branches.length>0?'Choose an authorized branch below to load your effective permissions.':'No authorized branches are currently assigned to this account. Ask an administrator to review branch access.')}</p>
      {branches.length>0&&(
        <div className="form-stack" style={{maxWidth:'420px',marginBottom:'14px'}}>
          <label>Authorized branch
            <select aria-label="Choose authorized branch" value={branchId} onChange={e=>void selectBranch(e.target.value)} disabled={busy}>
              <option value="" disabled>Select branch</option>
              {branches.map(b=><option key={b.branchId} value={b.branchId}>{b.name}</option>)}
            </select>
          </label>
        </div>
      )}
      <button type="button" className="secondary" onClick={()=>void refresh()}>Refresh access</button>
    </section>
  );
  else if(restricted)view=<div role="alert"><Note title="Access denied">Administration requires an effective IAM admin grant.</Note></div>;
  else if(route==='admin')view=<Administration key={session.actorId+branchId} actor={session.actorId} branch={branchId} subRoute={subRoute} refresh={async()=>{await refresh();}} onError={onError}/>;
  else if(route==='setup')view=Qualification&&businessEnabled&&(erpAccess||admin)?<Suspense fallback={<section className="panel">Loading guided setup…</section>}><Qualification key={session.actorId+branchId+'setup'} actor={session.actorId} branch={branchId} branchName={branch.name} sessionReadIdentity={session.expiresAt} effective={effective} route="setup" subRoute={subRoute} onError={onError} onRefreshAccess={()=>{void refresh();}}/></Suspense>:<SetupGuide branch={branch} effective={effective} admin={admin} deviceAccess={deviceAccess} sales={sales} erpAccess={erpAccess} pos={pos} kitchen={kitchen}/>;
  else if(PeopleWorkspace&&((route==='people'&&peopleAccess)||(route==='documents'&&documentAccess)))view=<Suspense fallback={<section className="panel">Loading records…</section>}><PeopleWorkspace key={session.actorId+branchId+route} actor={session.actorId} branch={branchId} branchName={branch.name} effective={effective} route={route} subRoute={subRoute} onError={onError}/></Suspense>;
  else if(route==='people'||route==='documents')view=<Note title="Access denied">This workspace requires an available server feature and current action grant.</Note>;
  else if(Qualification&&businessEnabled&&((route==='menu'&&menuAccess)||(route==='reports'&&reportsAccess)||(route==='settings'&&settingsAccess)||(route==='fulfillment'&&fulfillmentAccess)||(route==='devices'&&deviceAccess)||(route==='pos'&&pos)||(route==='kitchen'&&kitchen)||(route==='erp'&&erpAccess)||((route==='owner'||route==='login')&&ownerAccess)))view=<Suspense fallback={<section className="panel">Loading operations…</section>}><Qualification key={session.actorId+branchId+route} actor={session.actorId} branch={branchId} branchName={branch.name} sessionReadIdentity={session.expiresAt} effective={effective} route={route==='login'?landingRoute(effective):route} subRoute={subRoute} onError={onError} onRefreshAccess={()=>{void refresh();}}/></Suspense>;
  else if(route==='owner'||route==='login')view=<Overview branch={branch} effective={effective} admin={admin}/>;
  else if(route==='settings')view=<Note title="Access denied">Receipt &amp; branch settings require an authorized administrator or register/stock permission.</Note>;
  else if(route==='menu')view=<Note title="Access denied">Menu management requires an available ERP catalog grant.</Note>;
  else if(route==='reports')view=<Note title="Access denied">Reporting requires an available ERP read grant.</Note>;
  else if(route==='fulfillment')view=<Note title="Access denied">Delivery and reservations require available qualified server grants.</Note>;
  else if(route==='devices')view=<Note title="Access denied">Device custody requires an available qualified workspace and current device or administration grant.</Note>;
  else if(route==='unknown')view=<Note title="Page not found">No operation was attempted.</Note>;
  else view=<Business route={route}/>;

  return (
    <div className="shell">
      <a className="skip" href="#main" onClick={e=>{e.preventDefault();document.getElementById('main')?.focus();}}>Skip to content</a>
      <header ref={headerRef} className="top">
        <div className="top-left">
          <button
            ref={menuBtnRef}
            type="button"
            className="menu"
            onClick={()=>setNav(v=>!v)}
            aria-expanded={nav}
            aria-controls="navigation"
            aria-label={nav?'Close navigation menu':'Open navigation menu'}
          >
            Menu
          </button>
          <a className="brand" href={session&&effective?'#/'+landingRoute(effective):session?'#/owner':'#/login'}>
            <span className="mark" aria-hidden="true">C</span>
            <span className="brand-title">Cafe <b>ERP</b><small>OPERATIONS WORKSPACE</small></span>
          </a>
        </div>
        <div className="top-status">
          {branch&&branches.length===1&&<span className="branch-chip">{branch.name}</span>}
          <span className={'pill top-health-pill '+(value[1].state==='ok'?'status-delivered':value[1].state==='checking'?'':'status-pending')} title="Server & database connectivity">
            {value[1].state==='ok'?'Online':value[1].state==='checking'?'Checking…':'Degraded'}
          </span>
          {session&&<button type="button" className="secondary compact-btn top-guide-btn" aria-label="Open workspace guide" onClick={()=>setGuideOpen(true)}>?<span className="guide-label"> Guide</span></button>}
          {session?<a className="secondary-link-btn" href="#/account/security" aria-label={'Account security for '+session.displayName}>{session.displayName}</a>:<span className="pill actor-pill">Unauthenticated</span>}
          {session&&<button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>void logout()}>Sign out</button>}
        </div>
      </header>
      {nav&&<div className="drawer-backdrop" aria-hidden="true" onClick={()=>closeNav(true)}/>}
      <aside ref={asideRef} id="navigation" className={'sidebar '+(nav?'open':'')} aria-label="Workspace navigation">
        <div className="drawer-head">
          <strong>Navigation</strong>
          <button ref={closeNavBtnRef} type="button" className="secondary compact-btn drawer-close" onClick={()=>closeNav(true)} aria-label="Close navigation menu">
            Close
          </button>
        </div>
        <div className="scope">
          <small>BRANCH CONTEXT</small>
          {session&&branches.length===1?(
            <strong>{branch?.name??'Loading authorized branch…'}</strong>
          ):session?(
            <label>Authorized branch
              <select aria-label="Authorized branch" value={branchId} onChange={e=>void selectBranch(e.target.value)} disabled={busy}>
                <option value="" disabled>Select branch</option>
                {branches.map(b=><option key={b.branchId} value={b.branchId}>{b.name}</option>)}
              </select>
            </label>
          ):<strong>No authenticated branch</strong>}
        </div>
        <nav aria-label="Authorized workspaces">
          {navGroups.map(g=>(
            <section key={g}>
              <h2>{g}</h2>
              {visible.filter(x=>x.group===g).map(x=>(
                <a key={x.id} href={'#/'+x.id} aria-current={route===x.id?'page':undefined} onClick={()=>setNav(false)}>
                  <span>{x.name}</span>
                  <span aria-hidden="true">›</span>
                </a>
              ))}
            </section>
          ))}
        </nav>
        <footer>
          <a href="#/status" className="footer-status" onClick={()=>setNav(false)}>System diagnostics</a>
          <div>{operationalBuild?(operational?'Online workspace · Server-verified':'Operational HTTPS required'):'Online only · Offline disabled'}</div>
        </footer>
      </aside>
      <main id="main" ref={mainRef} tabIndex={-1}>
        {(()=>{
          const effectiveRoute=(!session&&route!=='status')?'login':route;
          const displayActive=routes.find(x=>x.id===effectiveRoute);
          const meta=screenMeta(effectiveRoute,effectiveRoute===route?subRoute:'',displayActive?.name);
          const showParentTag=!!displayActive?.name&&meta.title!==displayActive.name;
          return <>
            <nav className="breadcrumb" aria-label="Breadcrumb">
              <span>Cafe ERP</span>
              <span aria-hidden="true">/</span>
              <span>{displayActive?.group??'Workspace'}</span>
              {displayActive?.name&&<><span aria-hidden="true">/</span>{showParentTag?<a href={`#/${effectiveRoute}`}>{displayActive.name}</a>:<span className="breadcrumb-current">{displayActive.name}</span>}</>}
              {showParentTag&&<><span aria-hidden="true">/</span><span className="breadcrumb-current">{meta.title}</span></>}
            </nav>
            {effectiveRoute!=='login'&&!restricted&&(
              <div className="page-title">
                <div className="page-title-main">
                  <div className="page-title-row">
                    <h1>{meta.title}</h1>
                    {showParentTag&&<span className="page-module-tag">{displayActive?.name}</span>}
                  </div>
                  {meta.summary&&<p className="page-subtitle">{meta.summary}</p>}
                </div>
                {session&&branch&&branches.length>1&&<label className="page-branch"><span>Current branch</span><select aria-label="Workspace branch" value={branchId} onChange={e=>void selectBranch(e.target.value)} disabled={busy}>{branches.map(b=><option key={b.branchId} value={b.branchId}>{b.name}</option>)}</select></label>}
              </div>
            )}
          </>;
        })()}
        {securityNotice&&<div className="notice" role="status">{securityNotice}</div>}
        <ConfirmDialog open={securityConfirm} onClose={()=>{if(!busy)setSecurityConfirm(false);}} onConfirm={()=>void revokeAll()} title="Sign out every session?" body="This signs out all sessions for your named account, including this browser. Retained financial requests stay saved and must be rechecked after signing in as the same operator. Do not repeat a physical effect." confirmLabel="Confirm all-session sign-out" tone="danger" busy={busy}/>
        {session&&error&&<div className="notice" role="alert">{error}</div>}
        {view}
      </main>
      {session&&<GuideDrawer open={guideOpen} onClose={()=>setGuideOpen(false)} route={route}/>}
      {session&&route!=='login'&&visible.length>0&&(
        <nav className="mobile-footnav" aria-label="Mobile quick navigation">
          {(()=>{
            const primaryId=effective?landingRoute(effective):'owner';
            const ordered=[
              ...visible.filter(x=>x.id===primaryId),
              ...visible.filter(x=>x.id!==primaryId&&x.id!=='setup'&&x.id!=='status'&&x.id!=='account'),
            ];
            return ordered.slice(0,3).map(x=>(
              <a key={x.id} href={`#/${x.id}`} className="mobile-footnav-link" aria-current={route===x.id?'page':undefined}>
                <span>{x.name.replace('Point of sale','Counter').replace('Inventory & purchasing','Stock').replace('Dashboard & approvals','Today').replace('Financial reports','Reports').replace('Kitchen board','Kitchen').replace('Delivery & bookings','Fulfill').replace('Menu & products','Menu').replace('Settings & receipts','Settings').replace('Staff & attendance','Staff').replace('Internal documents','Docs').replace('Terminals & pairing','Devices').replace('Users & roles','Roles')}</span>
              </a>
            ));
          })()}
          <button type="button" className="mobile-footnav-more" onClick={()=>setNav(v=>!v)} aria-expanded={nav} aria-controls="navigation">
            More
          </button>
        </nav>
      )}
    </div>
  );
}
