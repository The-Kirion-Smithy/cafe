import {lazy,Suspense,useCallback,useEffect,useRef,useState,type FormEvent,type ReactNode} from 'react';
import {health,label,type ProbeResult} from './api.mjs';
import {iam,has,ApiError,reason,type Session,type Branch,type Effective} from './iam';
import {Administration} from './admin';
import {businessEnabled,operationalBuild,operational} from './qualification-mode';
const Qualification = (import.meta.env.MODE === 'operational' || import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS === '1') ? lazy(()=>import('./qualification')) : null;
const PeopleWorkspace = (import.meta.env.MODE === 'operational' || import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS === '1') ? lazy(()=>import('./people-documents')) : null;

type Route='login'|'owner'|'pos'|'kitchen'|'admin'|'erp'|'menu'|'setup'|'status'|'devices'|'fulfillment'|'reports'|'people'|'documents';
const routes:{id:Route;name:string;group:string}[]=[
  {id:'pos',name:'Point of sale',group:'Daily service'},
  {id:'kitchen',name:'Kitchen board',group:'Daily service'},
  {id:'fulfillment',name:'Delivery & bookings',group:'Daily service'},
  {id:'owner',name:'Dashboard & approvals',group:'Operations'},
  {id:'menu',name:'Menu & products',group:'Operations'},
  {id:'erp',name:'Inventory & purchasing',group:'Operations'},
  {id:'reports',name:'Financial reports',group:'Operations'},
  {id:'people',name:'Staff & attendance',group:'Administration'},
  {id:'documents',name:'Internal documents',group:'Administration'},
  {id:'devices',name:'Terminals & pairing',group:'Administration'},
  {id:'admin',name:'Users & roles',group:'Administration'},
  {id:'setup',name:'Guided setup',group:'Administration'},
  {id:'status',name:'System diagnostics',group:'System'},
  {id:'login',name:'Sign in',group:'System'},
];

const SUBROUTE_META:Record<string,{title:string;summary:string}>={
  'erp/balances':{title:'Stock balances',summary:'Live on-hand quantities across active storage locations. Restock directly or start guided item setup.'},
  'erp/counts':{title:'Physical stock counts',summary:'Record blind or cycle inventory counts without blocking counter sales.'},
  'erp/adjustments':{title:'Waste, transfers & returns',summary:'Log spoilage, move stock between bars, or return unopened goods.'},
  'erp/lots':{title:'Lots & expiry tracking',summary:'Monitor batch expiration dates and lot-level depletion.'},
  'erp/orders':{title:'Purchase requests & orders',summary:'Request supplies, issue purchase orders, receive deliveries, and match invoices.'},
  'erp/batches':{title:'Multi-line purchase batches',summary:'Create, approve, and receive multi-item supplier orders together.'},
  'erp/replenishment':{title:'Direct buy & reorder policies',summary:'Record direct petty-cash purchases and maintain par-level reorder rules.'},
  'erp/payables':{title:'Bills & payables',summary:'Review matched supplier invoices and record vendor payments.'},
  'erp/parties':{title:'Suppliers & customers',summary:'Manage active vendors and approved credit customer accounts.'},
  'erp/disbursements':{title:'Supplier disbursements',summary:'Request, approve, and release treasury payouts to suppliers.'},
  'erp/receivables':{title:'Customer receivables',summary:'Originate and track approved customer credit receivables.'},
  'erp/items':{title:'Ingredients & packaged items',summary:'Master catalog of ingredients (g, ml, each) and packaged stock; active rows feed pickers.'},
  'erp/locations':{title:'Storage locations',summary:'Configure branch bars, pantries, and storage rooms holding physical stock.'},
  'erp/units':{title:'Purchasing units',summary:'Define case, pack, and bag conversions into base stock units.'},
  'erp/activity':{title:'Stock movement ledger',summary:'Audit trail of stock receipts, sales usage, physical counts, and transfers.'},
  'menu/products':{title:'Menu products',summary:'Manage sellable drinks, pastries, station routing, and live POS availability.'},
  'menu/pricing':{title:'Price schedules',summary:'Publish branch or sales-channel price overrides.'},
  'menu/discounts':{title:'Promotional discounts',summary:'Configure scheduled and coupon discounts enforced at POS.'},
  'menu/recipes':{title:'Published recipes',summary:'Lock exact base-unit ingredient quantities per menu item.'},
  'menu/bindings':{title:'Recipe bindings',summary:'Bind published recipes to menu variants or switch to packaged mode.'},
  'menu/modifiers':{title:'Modifiers & add-ons',summary:'Set milk swaps, espresso shots, and add-on pricing and stock deductions.'},
  'owner/overview':{title:'Dashboard & approvals',summary:'Branch readiness, pending manager reviews, and daily service shortcuts.'},
  'owner/registers':{title:'Counter registers',summary:'Manage cash drawers and terminal assignments.'},
  'owner/tables':{title:'Floor tables',summary:'Configure dining tables, seating capacity, and table transfers.'},
  'owner/reservations':{title:'Table reservations',summary:'Manage dining room reservations and seating status.'},
  'owner/shifts':{title:'Shift count reviews',summary:'Verify cash variances and approve counted shift closeouts.'},
  'owner/evidence':{title:'Payment evidence review',summary:'Confirm or reject digital wallet and bank transfer proofs.'},
  'owner/drawer-ops':{title:'Drawer movement reviews',summary:'Approve or cancel cash-in, drop, and payout requests.'},
  'owner/expenses':{title:'Cashier expense requests',summary:'Review and approve drawer expense vouchers.'},
  'owner/reversals':{title:'Full order reversals',summary:'Authorize pre-preparation full tender reversals.'},
  'owner/settlements':{title:'Merchant settlement batches',summary:'Reconcile digital clearing queues against bank deposit statements.'},
  'owner/refunds':{title:'Historical refunds',summary:'Process clearing-first refunds for completed orders.'},
  'owner/tmethods':{title:'Treasury payment methods',summary:'Link disbursement methods to approved cash and bank accounts.'},
  'owner/accounting':{title:'Accounting, months & payroll',summary:'Initialize bookkeeping, manage accounting periods, balance adjustments, and payroll exports.'},
  'owner/closed-shifts':{title:'Closed drawer shifts',summary:'Audit closed shift counts, expected cash, and variances.'},
  'owner/trace':{title:'Stock & journal trace',summary:'Inspect stocked inventory valuation alongside balanced ledger journals.'},
  'owner/readiness':{title:'Branch readiness',summary:'Check setup prerequisites required before live daily service.'},
  'owner/policies':{title:'Business & procurement policies',summary:'Configure branch defaults, rounding, and three-way matching rules.'},
  'reports/trial-balance':{title:'Trial balance',summary:'Debit and credit totals across active general ledger accounts.'},
  'reports/income':{title:'Income statement',summary:'Revenue, cost of goods sold, and net operating performance.'},
  'reports/position':{title:'Statement of financial position',summary:'Branch assets, liabilities, and equity at the selected date.'},
  'reports/ledger':{title:'General ledger',summary:'Account-level journal postings over the selected date range.'},
  'reports/aging':{title:'AP & AR aging',summary:'Open supplier bills and customer receivables grouped by age.'},
  'reports/reconciliation':{title:'Close & cash reconciliation',summary:'Compare closed shift drawer counts with posted ledger entries.'},
  'reports/margins':{title:'Product profitability',summary:'Revenue, recipe COGS, and gross margin across menu items.'},
  'reports/sale-costs':{title:'Order cost trace',summary:'Trace ingredient consumption and cost postings per completed sale.'},
  'reports/records':{title:'Receipts & historical records',summary:'Review and reprint historical customer receipts and shift records.'},
  'fulfillment/deliveries':{title:'Daily deliveries',summary:'Assign riders, dispatch ready orders, and confirm completed deliveries.'},
  'fulfillment/rates':{title:'Delivery rates',summary:'Configure delivery fee rates frozen onto orders at checkout.'},
  'fulfillment/bookings':{title:'Reservation calendar',summary:'Schedule room and coffee cart bookings in Asia/Manila time.'},
  'fulfillment/commitments':{title:'Booking stock commitments',summary:'Reserve stock against confirmed bookings and convert to unpaid sales.'},
  'fulfillment/deposits':{title:'Booking deposits',summary:'Record unearned liability deposits and apply or refund after cancellation.'},
  'fulfillment/resources':{title:'Booking resources',summary:'Configure reservable spaces, events, and mobile coffee carts.'},
};

function screenMeta(route:Route|'unknown',subRoute:string,activeName?:string){
  const exact=subRoute?SUBROUTE_META[`${route}/${subRoute}`]:undefined;
  if(exact)return exact;
  if(route==='erp')return SUBROUTE_META['erp/balances'];
  if(route==='menu')return SUBROUTE_META['menu/products'];
  if(route==='owner')return SUBROUTE_META['owner/overview'];
  if(route==='reports')return SUBROUTE_META['reports/trial-balance'];
  if(route==='fulfillment')return SUBROUTE_META['fulfillment/deliveries'];
  return{title:activeName??'Page not found',summary:''};
}

function readHash():{route:Route|'unknown';subRoute:string}{
  const raw=location.hash.replace(/^#\/?/,'');
  const [head='',...rest]=raw.split('/');
  const route=head===''?'login':routes.some(x=>x.id===head)?head as Route:'unknown';
  return{route,subRoute:rest.join('/')};
}

function landingRoute(effective:Effective):Route{
  if(has(effective,'iam','admin')||has(effective,'sales','approve-close')||has(effective,'sales','report.read')||has(effective,'erp','finance_read')||has(effective,'erp','journal_read'))return 'owner';
  if(has(effective,'sales','prepare')||has(effective,'sales','ready'))return 'kitchen';
  if(has(effective,'sales','close')||has(effective,'sales','shift.read'))return 'pos';
  if(has(effective,'erp','stock_read')||has(effective,'erp','procurement_read'))return 'erp';
  if(has(effective,'people','employee.read')||has(effective,'people','attendance.self')||has(effective,'people','attendance.manage'))return 'people';
  if(has(effective,'documents','read'))return 'documents';
  return 'owner';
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
  const [hashState,setHashState]=useState(readHash),[nav,setNav]=useState(false),[session,setSession]=useState<Session|null>(null),[branches,setBranches]=useState<Branch[]>([]),[branchId,setBranchId]=useState(''),[effective,setEffective]=useState<Effective|null>(null),[loading,setLoading]=useState(true),[busy,setBusy]=useState(false),[error,setError]=useState('');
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
  useEffect(()=>{const update=()=>{setHashState(readHash());setNav(false);};window.addEventListener('hashchange',update);return()=>window.removeEventListener('hashchange',update);},[]);
  useEffect(()=>{if(lastRoute.current!==undefined&&lastRoute.current!==route)mainRef.current?.focus({preventScroll:true});lastRoute.current=route;},[route]);
  useEffect(()=>{if(!session||busy)return;const focus=()=>{if(document.visibilityState==='visible')void refresh();};const onFocus=()=>void refresh();const timer=window.setInterval(onFocus,60000);window.addEventListener('focus',onFocus);window.addEventListener('online',onFocus);document.addEventListener('visibilitychange',focus);return()=>{clearInterval(timer);window.removeEventListener('focus',onFocus);window.removeEventListener('online',onFocus);document.removeEventListener('visibilitychange',focus);};},[session,busy,refresh]);

  async function login(u:string,p:string){if(authBusy.current)return;authBusy.current=true;setBusy(true);setError('');try{await iam.login(u,p);const e=await refresh();if(readHash().route==='login')location.hash='/'+(e?landingRoute(e):'owner');}catch(e){clear();setError(reason(e));}finally{authBusy.current=false;setBusy(false);}}
  async function logout(){if(authBusy.current)return;authBusy.current=true;setBusy(true);setError('');try{await iam.logout();clear();location.hash='/login';}catch(e){clear();setError('Sign-out not confirmed. '+reason(e));location.hash='/login';}finally{authBusy.current=false;setBusy(false);}}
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

  const setupAccess=admin||(sales&&(has(effective,'sales','register.manage')||has(effective,'sales','recipe.manage')))||(erp&&has(effective,'erp','stock_setup'));

  // Role-first navigation: only show routes the operator is authorized to use (hiding disabled clutter).
  const visible=routes.filter(x=>
    (!session&&x.id==='login')||
    (session&&x.id==='pos'&&pos)||
    (session&&x.id==='kitchen'&&kitchen)||
    (session&&x.id==='fulfillment'&&fulfillmentAccess)||
    (session&&x.id==='owner')||
    (session&&x.id==='menu'&&menuAccess)||
    (session&&x.id==='erp'&&erpAccess)||
    (session&&x.id==='reports'&&reportsAccess)||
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
  else if(route==='admin')view=<Administration key={session.actorId+branchId} actor={session.actorId} branch={branchId} refresh={async()=>{await refresh();}} onError={onError}/>;
  else if(route==='setup')view=Qualification&&businessEnabled&&(erpAccess||admin)?<Suspense fallback={<section className="panel">Loading guided setup…</section>}><Qualification key={session.actorId+branchId+'setup'} actor={session.actorId} branch={branchId} sessionReadIdentity={session.expiresAt} effective={effective} route="setup" subRoute={subRoute} onError={onError} onRefreshAccess={()=>{void refresh();}}/></Suspense>:<SetupGuide branch={branch} effective={effective} admin={admin} deviceAccess={deviceAccess} sales={sales} erpAccess={erpAccess} pos={pos} kitchen={kitchen}/>;
  else if(PeopleWorkspace&&((route==='people'&&peopleAccess)||(route==='documents'&&documentAccess)))view=<Suspense fallback={<section className="panel">Loading records…</section>}><PeopleWorkspace key={session.actorId+branchId+route} actor={session.actorId} branch={branchId} effective={effective} route={route} onError={onError}/></Suspense>;
  else if(route==='people'||route==='documents')view=<Note title="Access denied">This workspace requires an available server feature and current action grant.</Note>;
  else if(Qualification&&businessEnabled&&((route==='menu'&&menuAccess)||(route==='reports'&&reportsAccess)||(route==='fulfillment'&&fulfillmentAccess)||(route==='devices'&&deviceAccess)||(route==='pos'&&pos)||(route==='kitchen'&&kitchen)||(route==='erp'&&erpAccess)||((route==='owner'||route==='login')&&sales)))view=<Suspense fallback={<section className="panel">Loading operations…</section>}><Qualification key={session.actorId+branchId+route} actor={session.actorId} branch={branchId} sessionReadIdentity={session.expiresAt} effective={effective} route={route==='login'?'owner':route} subRoute={subRoute} onError={onError} onRefreshAccess={()=>{void refresh();}}/></Suspense>;
  else if(route==='owner'||route==='login')view=<Overview branch={branch} effective={effective} admin={admin}/>;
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
            <span>Cafe <b>ERP</b><small>OPERATIONS WORKSPACE</small></span>
          </a>
        </div>
        <div className="top-status">
          {branch&&branches.length===1&&<span className="branch-chip">{branch.name}</span>}
          <span className="pill">{session?session.displayName:'Unauthenticated'}</span>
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
          const meta=screenMeta(route,subRoute,active?.name);
          const showParentTag=!!active?.name&&meta.title!==active.name;
          return <>
            <nav className="breadcrumb" aria-label="Breadcrumb">
              <span>Cafe ERP</span>
              <span aria-hidden="true">/</span>
              <span>{active?.group??'Workspace'}</span>
              {active?.name&&<><span aria-hidden="true">/</span>{showParentTag?<a href={`#/${route}`}>{active.name}</a>:<span className="breadcrumb-current">{active.name}</span>}</>}
              {showParentTag&&<><span aria-hidden="true">/</span><span className="breadcrumb-current">{meta.title}</span></>}
            </nav>
            {route!=='login'&&(
              <div className="page-title">
                <div className="page-title-main">
                  <div className="page-title-row">
                    <h1>{meta.title}</h1>
                    {showParentTag&&<span className="page-module-tag">{active?.name}</span>}
                  </div>
                  {meta.summary&&<p className="page-subtitle">{meta.summary}</p>}
                </div>
                {session&&branch&&branches.length>1&&<label className="page-branch"><span>Current branch</span><select aria-label="Workspace branch" value={branchId} onChange={e=>void selectBranch(e.target.value)} disabled={busy}>{branches.map(b=><option key={b.branchId} value={b.branchId}>{b.name}</option>)}</select></label>}
              </div>
            )}
          </>;
        })()}
        {session&&error&&<div className="notice" role="alert">{error}</div>}
        {view}
      </main>
    </div>
  );
}
