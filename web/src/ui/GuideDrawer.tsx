import {useEffect,useState} from 'react';
import {Dialog} from './Dialog';
import type {RouteId} from '../routes';

export interface GuideLink{
  label:string;
  href:string;
}

interface ScreenGuide{
  title:string;
  purpose:string;
  roles:string[];
  steps:string[];
  next:GuideLink[];
}

const SCREEN_GUIDES:Record<RouteId,ScreenGuide>={
  pos:{
    title:'Point of sale',
    purpose:'Take customer orders, collect cash or digital payments, hand off ready drinks, and open/close your cash shift.',
    roles:['Cashier','Shift Manager','Owner'],
    steps:[
      'Start by opening your shift (choose register, count opening cash float, confirm). The counter stays locked until a shift is open.',
      'Tap drinks or food to add them to the cart, choose Dine-in / Takeout / Delivery, and collect Cash or digital payment.',
      'Once Kitchen marks an order Ready, hand it to the guest in the Ready for handoff tab.',
      'At the end of your shift, click Close Shift… and enter your blind cash count before the system reveals expected cash.',
    ],
    next:[
      {label:'Kitchen board',href:'#/kitchen'},
      {label:'Delivery & bookings',href:'#/fulfillment/deliveries'},
      {label:'Terminals & pairing',href:'#/devices/issue'},
    ],
  },
  kitchen:{
    title:'Kitchen board',
    purpose:'Live drink and food tickets grouped by station (Bar, Kitchen, Pastry) so baristas know what to make next.',
    roles:['Barista / Kitchen','Shift Manager'],
    steps:[
      'Pick your station filter at the top (All stations, Espresso Bar, Hot Kitchen, Pastry).',
      'Paid counter orders appear automatically in Awaiting preparation.',
      'Click Start preparing when you begin making an order, then Mark ready when it goes to the pickup pass.',
    ],
    next:[
      {label:'Point of sale',href:'#/pos/handoff'},
      {label:'Delivery dispatch',href:'#/fulfillment/deliveries'},
    ],
  },
  fulfillment:{
    title:'Delivery, pop-ups & bookings',
    purpose:'Run Pop-Up Stalls with dedicated sub-inventory, manage dining floor tables, dispatch delivery riders, and schedule event bookings.',
    roles:['Delivery Driver','Cashier','Shift Manager','Owner'],
    steps:[
      'Use Pop-Up Stalls to create a temporary stall node, transfer stock out of Main Inventory into the stall, sell in Pop-Up Mode on POS, and return leftovers for event P&L.',
      'Use Floor tables & reservations to add café tables and track seated guests.',
      'Use Daily deliveries to assign a rider, mark orders out for delivery, and confirm customer drop-off.',
    ],
    next:[
      {label:'Pop-Up Stalls',href:'#/fulfillment/popups'},
      {label:'Point of sale',href:'#/pos/sell'},
      {label:'Kitchen board',href:'#/kitchen'},
    ],
  },
  owner:{
    title:'Dashboard & approvals',
    purpose:'See live daily sales, clear pending manager approvals in one inbox, and review cash shifts and bookkeeping.',
    roles:['Owner','Shift Manager','Accountant'],
    steps:[
      'Check Business overview for today’s sales, active shifts, and pending approval count.',
      'Open Approval inbox to approve or reject shift variances, petty cash expenses, digital payment proofs, and cancellations.',
      'Use Accounting, months & payroll to open/close monthly books or export payroll.',
    ],
    next:[
      {label:'Approval inbox',href:'#/owner/approvals'},
      {label:'Financial reports',href:'#/reports/income'},
      {label:'Branch policies',href:'#/settings/policies'},
    ],
  },
  menu:{
    title:'Menu & products',
    purpose:'Create and price sellable drinks, pastries, and packaged items, and connect each item to its kitchen station and recipe.',
    roles:['Owner','Shift Manager'],
    steps:[
      'Click + Add menu product to publish a drink, packaged item, or service directly to Point of Sale.',
      'For made-to-order drinks, pick the ingredients deducted per cup (the system deducts stock automatically on every sale).',
      'Use Price schedules, Promotional discounts, and Modifiers & add-ons for seasonal promos or milk/shot add-ons.',
    ],
    next:[
      {label:'Stock balances',href:'#/erp/balances'},
      {label:'Point of sale',href:'#/pos/sell'},
    ],
  },
  erp:{
    title:'Inventory & purchasing',
    purpose:'Track ingredient stock on hand, log physical counts or waste, order supplies from vendors, and match supplier bills.',
    roles:['Inventory / Buyer','Shift Manager','Accountant','Owner'],
    steps:[
      'Check Stock balances to see what is on hand and available across Main Bar, Pantry, or Cold Storage.',
      'Order supplies in Purchase requests & orders: Request → Manager Approve → Issue PO → Receive delivery → Match invoice.',
      'Use Physical stock counts or Waste, transfers & returns to record spoilage or move stock between bars.',
    ],
    next:[
      {label:'Purchase orders',href:'#/erp/orders'},
      {label:'Bills & payables',href:'#/erp/payables'},
      {label:'Menu & products',href:'#/menu/products'},
    ],
  },
  reports:{
    title:'Financial reports',
    purpose:'Inspect live café profitability, income statement, balance sheet, shift cash reconciliation, and menu item margins.',
    roles:['Accountant','Owner','Shift Manager'],
    steps:[
      'Open Income statement for revenue, ingredient cost of goods sold, and net profit over any date range.',
      'Open Close & cash reconciliation to verify closed cashier shifts match posted ledger entries.',
      'Open Product profitability to see which drinks and pastries earn the healthiest margin.',
    ],
    next:[
      {label:'Close reconciliation',href:'#/reports/reconciliation'},
      {label:'Product margins',href:'#/reports/margins'},
      {label:'Dashboard & approvals',href:'#/owner/overview'},
    ],
  },
  settings:{
    title:'Settings & receipts',
    purpose:'Customize customer receipts, configure 58mm/80mm thermal printers, and manage all branch rules in one place.',
    roles:['Owner','Shift Manager'],
    steps:[
      'Use Receipts & layout to update the receipt footer note and preview 58mm or 80mm thermal layouts.',
      'Use Printers & queue to bind each register’s receipt printer and run a test print.',
      'Use Branch policies to manage opening floats, closing cash rules, discount limits, and variance thresholds.',
    ],
    next:[
      {label:'Branch policies',href:'#/settings/policies'},
      {label:'Terminals & pairing',href:'#/devices/registers'},
    ],
  },
  people:{
    title:'Staff & attendance',
    purpose:'Clock in and out on server time, manage employee schedules, and approve time correction requests.',
    roles:['All Staff','Shift Manager','Owner'],
    steps:[
      'Staff use My time clock to clock in at shift start and clock out at shift end.',
      'Managers use Team & shift schedule to link employees to their login accounts and set shifts.',
      'Use Branch attendance & approvals to review missed punches or overtime corrections.',
    ],
    next:[
      {label:'Users & roles',href:'#/admin/staff'},
      {label:'Accounting & payroll',href:'#/owner/accounting'},
    ],
  },
  documents:{
    title:'Internal documents',
    purpose:'View, issue, and reprint non-fiscal internal café documents and receiving records with verifiable copy history.',
    roles:['Accountant','Owner','Shift Manager'],
    steps:[
      'Browse Internal document register to inspect or download verified HTML copies.',
      'Use Recorded copy history to audit reprints and voided internal slips.',
    ],
    next:[
      {label:'Financial reports',href:'#/reports/records'},
      {label:'Settings & receipts',href:'#/settings/receipts'},
    ],
  },
  devices:{
    title:'Terminals & pairing',
    purpose:'Create counter registers and securely bind each café tablet or browser to a specific cash drawer.',
    roles:['Owner','Cashier'],
    steps:[
      'Create or rename your cash registers in Counter registers (for example, Front Counter 01).',
      'In Issue pairing code, choose the staff member and register to generate a 5-minute one-time code.',
      'On the counter tablet/browser, open Pair this browser, paste the code, and click Pair this browser.',
    ],
    next:[
      {label:'Point of sale',href:'#/pos/shift'},
      {label:'Guided setup',href:'#/setup'},
    ],
  },
  admin:{
    title:'Users & roles',
    purpose:'Create named logins for every team member, assign role presets, and turn café modules on or off.',
    roles:['Owner / Admin'],
    steps:[
      'Use Roles & permissions with the 6 built-in presets (Cashier, Barista / Kitchen, Manager, Buyer, Driver, Accountant).',
      'Use Staff accounts to create one login per person and assign their branch role.',
      'Use Café modules to enable or disable major areas of the workspace.',
    ],
    next:[
      {label:'Guided setup',href:'#/setup'},
      {label:'Terminals & pairing',href:'#/devices/issue'},
    ],
  },
  setup:{
    title:'Guided setup',
    purpose:'7-step launch checklist taking a fresh café branch from zero to ready for its first sale.',
    roles:['Owner / Admin'],
    steps:[
      'Follow Steps 1–4 to turn on modules, add staff, create a counter register + opening float, and open the current bookkeeping month.',
      'Follow Steps 5–6 to add storage areas, ingredients, and opening stock.',
      'Finish Step 7 by publishing your first sellable drink or pastry to Point of Sale.',
    ],
    next:[
      {label:'Users & roles',href:'#/admin/staff'},
      {label:'Terminals & pairing',href:'#/devices/issue'},
      {label:'Point of sale',href:'#/pos/shift'},
    ],
  },
  account:{
    title:'Account security',
    purpose:'Change your own password or sign out every active browser session for your account.',
    roles:['All Staff'],
    steps:[
      'Use Change password to set a strong 14+ character password (other browsers are signed out automatically).',
      'Use Sign out all sessions if you left your account open on a shared counter tablet.',
    ],
    next:[
      {label:'System diagnostics',href:'#/status'},
    ],
  },
  status:{
    title:'System diagnostics',
    purpose:'Verify that the café server and database are online and responding normally.',
    roles:['All Staff'],
    steps:[
      'Check that Server liveness is Live and Database readiness is Ready.',
      'Click Refresh checks after any network or Wi-Fi interruption.',
    ],
    next:[
      {label:'Point of sale',href:'#/pos'},
      {label:'Dashboard & approvals',href:'#/owner'},
    ],
  },
  login:{
    title:'Sign in',
    purpose:'Sign in with your individual staff username and password to open your role’s workspace.',
    roles:['All Staff'],
    steps:[
      'Enter the username and password created for you in Users & roles.',
      'Every operator automatically lands on their primary workspace (Counter, Kitchen, Reports, or Dashboard).',
    ],
    next:[
      {label:'Connection status',href:'#/status'},
    ],
  },
};

const DAILY_PLAYBOOK:{stage:string;who:string;summary:string;href:string;cta:string}[]=[
  {stage:'1. Morning check',who:'Owner / Manager',summary:'Confirm the branch is ready, check low stock, and review any overnight alerts.',href:'#/owner/overview',cta:'Open Dashboard'},
  {stage:'2. Open counter shift',who:'Cashier',summary:'Pick the paired register, physically count the opening cash float, and unlock the counter.',href:'#/pos/shift',cta:'Open Shift'},
  {stage:'3. Serve guests',who:'Cashier → Barista / Driver',summary:'Ring orders at POS; paid tickets appear on the Kitchen Board immediately; hand off at counter or dispatch riders.',href:'#/pos/sell',cta:'Open Counter'},
  {stage:'4. Restock & buy',who:'Inventory / Buyer',summary:'Request low ingredients, get manager approval, issue purchase orders, receive deliveries, and match supplier bills.',href:'#/erp/orders',cta:'Open Purchasing'},
  {stage:'5. Clear approvals',who:'Manager / Owner',summary:'Review digital payment proofs, petty cash requests, cancellations, and shift variances in one Approval Inbox.',href:'#/owner/approvals',cta:'Open Approvals'},
  {stage:'6. Blind close & books',who:'Cashier → Accountant',summary:'Lock counter, enter blind physical cash count, finalize shift (with manager sign-off if off), and inspect Financial Reports.',href:'#/reports/income',cta:'Open Reports'},
];

const GLOSSARY:{term:string;meaning:string}[]=[
  {term:'Opening float',meaning:'The starting petty cash placed in the drawer before the first sale so cashiers can make change.'},
  {term:'Blind cash count',meaning:'Counting the physical cash in the drawer BEFORE seeing what the system expects — prevents faking balanced numbers.'},
  {term:'Shift variance',meaning:'The difference between physical cash counted and expected cash (short or over). Over-threshold differences need a manager to authorize.'},
  {term:'Dual control',meaning:'A safety rule where the person who requests a sensitive action (expense, purchase, variance close) cannot approve their own request.'},
  {term:'Made-to-order recipe',meaning:'The exact ingredient amounts (for example 18 g beans + 180 ml milk) deducted automatically every time a drink is sold.'},
  {term:'Base unit (g / ml / each)',meaning:'The smallest standard unit used to track an ingredient accurately across recipes, stock counts, and deliveries.'},
  {term:'Purchase request vs. PO',meaning:'A Purchase Request asks for budget approval; once approved by a manager, it becomes an official Purchase Order sent to the supplier.'},
  {term:'Invoice match',meaning:'Checking that the supplier’s paper/PDF bill matches what was actually ordered and physically received before paying it.'},
  {term:'Terminal pairing',meaning:'Linking a specific tablet or counter browser to a named cash register with a 5-minute one-time code so random devices cannot open the drawer.'},
  {term:'Accounting month',meaning:'The active calendar month open for posting sales, stock receipts, and bills. Closing a month locks historical books cleanly.'},
];

export function InlineGuide({
  title='How this works',
  steps,
  nextLinks,
}:{
  title?:string;
  steps:string[];
  nextLinks?:GuideLink[];
}){
  return (
    <details className="inline-guide">
      <summary>{title}</summary>
      <ol className="inline-guide-steps">
        {steps.map((s,i)=><li key={i}>{s}</li>)}
      </ol>
      {nextLinks&&nextLinks.length>0&&(
        <div className="action-row" style={{marginTop:'8px'}}>
          {nextLinks.map(l=>(
            <a key={l.href} href={l.href} className="secondary-link-btn">{l.label} →</a>
          ))}
        </div>
      )}
    </details>
  );
}

export function GuideDrawer({
  open,
  onClose,
  route,
}:{
  open:boolean;
  onClose:()=>void;
  route:RouteId|'unknown';
}){
  const [tab,setTab]=useState<'screen'|'daily'|'glossary'>('screen');
  useEffect(()=>{if(open)setTab('screen');},[open,route]);

  const guide=route==='unknown'?SCREEN_GUIDES.owner:SCREEN_GUIDES[route];

  return (
    <Dialog
      open={open}
      onClose={onClose}
      title="Café Workspace Guide"
      subtitle="Plain-English help for this screen, the daily workflow, and café terms"
      variant="drawer-right"
      size="lg"
    >
      <div className="form-stack" style={{marginTop:0}}>
        <div
          className="pill-tabs"
          role="tablist"
          aria-label="Guide sections"
          onKeyDown={e=>{
            const order:('screen'|'daily'|'glossary')[]=['screen','daily','glossary'];
            const idx=order.indexOf(tab);
            if(e.key==='ArrowRight'){e.preventDefault();setTab(order[(idx+1)%order.length]);}
            else if(e.key==='ArrowLeft'){e.preventDefault();setTab(order[(idx+order.length-1)%order.length]);}
          }}
        >
          <button type="button" id="guide-tab-screen" role="tab" aria-selected={tab==='screen'} aria-controls="guide-panel-screen" className={tab==='screen'?'active':''} onClick={()=>setTab('screen')}>This screen</button>
          <button type="button" id="guide-tab-daily" role="tab" aria-selected={tab==='daily'} aria-controls="guide-panel-daily" className={tab==='daily'?'active':''} onClick={()=>setTab('daily')}>Daily café playbook</button>
          <button type="button" id="guide-tab-glossary" role="tab" aria-selected={tab==='glossary'} aria-controls="guide-panel-glossary" className={tab==='glossary'?'active':''} onClick={()=>setTab('glossary')}>Plain-English glossary</button>
        </div>

        {tab==='screen'&&(
          <div id="guide-panel-screen" role="tabpanel" aria-labelledby="guide-tab-screen" className="form-stack" style={{marginTop:'4px'}}>
            <div className="review-confirm-box">
              <span className="eyebrow">CURRENT SCREEN</span>
              <h3 style={{margin:'4px 0 6px'}}>{guide.title}</h3>
              <p style={{margin:'0 0 10px'}}>{guide.purpose}</p>
              <div className="action-row" style={{gap:'6px'}}>
                <span className="muted" style={{fontSize:'12px'}}>Typically used by:</span>
                {guide.roles.map(r=><span key={r} className="pill">{r}</span>)}
              </div>
            </div>

            <div>
              <h3 style={{margin:'0 0 8px'}}>Step-by-step</h3>
              <ol className="guide-step-list">
                {guide.steps.map((s,i)=><li key={i}>{s}</li>)}
              </ol>
            </div>

            {guide.next.length>0&&(
              <div>
                <h3 style={{margin:'0 0 8px'}}>Where this connects next</h3>
                <div className="action-row">
                  {guide.next.map(link=>(
                    <a
                      key={link.href}
                      href={link.href}
                      className="secondary-link-btn"
                      onClick={()=>onClose()}
                    >
                      {link.label} →
                    </a>
                  ))}
                </div>
              </div>
            )}
          </div>
        )}

        {tab==='daily'&&(
          <div id="guide-panel-daily" role="tabpanel" aria-labelledby="guide-tab-daily" className="form-stack" style={{marginTop:'4px'}}>
            <p className="muted" style={{margin:0}}>How every role works together from opening the café to closing the books:</p>
            <div className="inbox-list">
              {DAILY_PLAYBOOK.map(item=>(
                <div key={item.stage} className="inbox-row">
                  <div className="inbox-row-main">
                    <div className="inbox-row-top">
                      <strong>{item.stage}</strong>
                      <span className="pill">{item.who}</span>
                    </div>
                    <span className="inbox-row-meta">{item.summary}</span>
                  </div>
                  <a href={item.href} className="secondary-link-btn" onClick={()=>onClose()}>{item.cta} →</a>
                </div>
              ))}
            </div>
          </div>
        )}

        {tab==='glossary'&&(
          <div id="guide-panel-glossary" role="tabpanel" aria-labelledby="guide-tab-glossary" className="form-stack" style={{marginTop:'4px'}}>
            <p className="muted" style={{margin:0}}>Simple explanations for common café POS, inventory, and accounting terms:</p>
            <dl className="guide-glossary">
              {GLOSSARY.map(g=>(
                <div key={g.term} className="guide-glossary-item">
                  <dt>{g.term}</dt>
                  <dd>{g.meaning}</dd>
                </div>
              ))}
            </dl>
          </div>
        )}
      </div>
    </Dialog>
  );
}
