import {has,type Effective} from './iam';
import {businessEnabled} from './qualification-mode';

export type RouteId=
  |'login'
  |'owner'
  |'pos'
  |'kitchen'
  |'admin'
  |'erp'
  |'menu'
  |'settings'
  |'setup'
  |'status'
  |'devices'
  |'fulfillment'
  |'reports'
  |'people'
  |'documents'
  |'account';

export type NavGroup='Daily service'|'Operations'|'Administration'|'System';

export interface PrimaryRouteMeta{
  id:RouteId;
  name:string;
  group:NavGroup;
  description:string;
}

export const PRIMARY_ROUTES:PrimaryRouteMeta[]=[
  {id:'account',name:'Account security',group:'System',description:'Review your named account and sign out all sessions'},
  {id:'pos',name:'Point of sale',group:'Daily service',description:'Counter checkout, payments, handoff, and cashier shift wizards'},
  {id:'kitchen',name:'Kitchen board',group:'Daily service',description:'Station-filtered preparation tickets and order readiness'},
  {id:'fulfillment',name:'Delivery & bookings',group:'Daily service',description:'Rider dispatch, delivery rates, table reservations, and event deposits'},
  {id:'owner',name:'Dashboard & approvals',group:'Operations',description:'Executive KPIs, pending manager approvals, treasury, and bookkeeping'},
  {id:'menu',name:'Menu & products',group:'Operations',description:'Drinks, pastries, prices, recipes, discounts, and modifiers'},
  {id:'erp',name:'Inventory & purchasing',group:'Operations',description:'Stock levels, counts, waste, purchase orders, suppliers, and payables'},
  {id:'reports',name:'Financial reports',group:'Operations',description:'Statements, visual financial summaries, ledgers, aging, and exports'},
  {id:'settings',name:'Settings & receipts',group:'Administration',description:'Receipt customization, live 58/80mm previews, terminal printers, and branch policies'},
  {id:'people',name:'Staff & attendance',group:'Administration',description:'Employee directory, schedules, time clock, and approvals'},
  {id:'documents',name:'Internal documents',group:'Administration',description:'Issued non-fiscal internal records and verifiable HTML copies'},
  {id:'devices',name:'Terminals & pairing',group:'Administration',description:'Issue pairing codes, bind counter browsers, and manage device custody'},
  {id:'admin',name:'Users & roles',group:'Administration',description:'Named operator accounts, role presets, and active café modules'},
  {id:'setup',name:'Guided setup',group:'Administration',description:'Progressive first-run onboarding wizard for branch launch'},
  {id:'status',name:'System diagnostics',group:'System',description:'Live server, database, and connection verification'},
  {id:'login',name:'Sign in',group:'System',description:'Named operator authentication'},
];

export const SUBROUTE_META:Record<string,{title:string;summary:string}>={
  'account/security':{title:'Account security',summary:'Sign out every session for your named account while preserving retained transaction recovery.'},
  'owner/recovery':{title:'Independent recovery reviews',summary:'Record physical, drawer and delivery custody evidence without repeating an external effect.'},
  'erp/balances':{title:'Stock balances',summary:'Live on-hand quantities across active storage locations. Restock directly or start guided item setup.'},
  'erp/counts':{title:'Physical stock counts',summary:'Record blind or cycle inventory counts without blocking counter sales.'},
  'erp/adjustments':{title:'Waste, transfers & returns',summary:'Log spoilage, move stock between bars, or return unopened goods.'},
  'erp/lots':{title:'Lots & expiry tracking',summary:'Monitor batch expiration dates and lot-level depletion.'},
  'erp/orders':{title:'Purchase requests & orders',summary:'Request supplies, issue purchase orders, receive documented deliveries under branch tolerances, and match exact-cost invoices to orders and receipts.'},
  'erp/batches':{title:'Multi-line purchase batches',summary:'Create, approve, and receive multi-item supplier orders together.'},
  'erp/replenishment':{title:'Direct buy & reorder policies',summary:'Record direct petty-cash purchases and maintain par-level reorder rules.'},
  'erp/payables':{title:'Bills & payables',summary:'Review matched supplier invoices and record vendor payments.'},
  'erp/parties':{title:'Suppliers & customers',summary:'Manage active vendors and approved credit customer accounts.'},
  'erp/disbursements':{title:'Supplier disbursements',summary:'Request, approve, and release treasury payouts to suppliers.'},
  'erp/receivables':{title:'Customer receivables',summary:'Originate and track approved customer credit receivables.'},
  'erp/items':{title:'Ingredients & packaged items',summary:'Master catalog of ingredients and packaged stock feeding active pickers.'},
  'erp/locations':{title:'Storage locations',summary:'Configure branch bars, pantries, and storage rooms holding physical stock.'},
  'erp/units':{title:'Purchasing units',summary:'Define case, pack, and bag conversions into base stock units.'},
  'erp/activity':{title:'Stock movement ledger',summary:'Audit trail of stock receipts, sales usage, physical counts, and transfers.'},
  'menu/products':{title:'Menu products',summary:'Manage sellable drinks, pastries, station routing, and live POS availability.'},
  'menu/pricing':{title:'Price schedules',summary:'Publish branch or sales-channel price overrides.'},
  'menu/discounts':{title:'Promotional discounts',summary:'Configure scheduled and coupon discounts enforced at POS.'},
  'menu/recipes':{title:'Published recipes',summary:'Lock exact base-unit ingredient quantities per menu item.'},
  'menu/bindings':{title:'Recipe bindings',summary:'Bind published recipes to menu variants or switch to packaged mode.'},
  'menu/modifiers':{title:'Modifiers & add-ons',summary:'Set milk swaps, espresso shots, and add-on pricing and stock deductions.'},
  'owner/overview':{title:'Business overview',summary:'Live branch metrics, pending manager approvals, and financial shortcuts.'},
  'owner/approvals':{title:'Approval inbox',summary:'Review shift counts, cancellations, payments, movements, expenses and reversals, and inspect recorded credit preparation authorizations.'},
  'owner/registers':{title:'Counter registers',summary:'Manage cash drawers and terminal assignments (canonical home: Terminals & pairing).'},
  'owner/tables':{title:'Floor tables',summary:'Configure dining tables, seating capacity, and table transfers (canonical home: Delivery & bookings).'},
  'owner/reservations':{title:'Table reservations',summary:'Manage dining room reservations and seating status (canonical home: Delivery & bookings).'},
  'owner/shifts':{title:'Shift count reviews',summary:'Verify cash variances and approve counted shift closeouts.'},
  'owner/voids':{title:'Order cancellations',summary:'Approve eligible unpaid pre-preparation order cancellations so cashiers can release reserved stock.'},
  'owner/evidence':{title:'Payment evidence review',summary:'Confirm or reject pending digital wallet and bank transfer proofs.'},
  'owner/drawer-ops':{title:'Drawer movement reviews',summary:'Approve or cancel cash-in, drop, and payout requests.'},
  'owner/expenses':{title:'Cashier expense requests',summary:'Review expenses, opening funding and independent closing custody evidence.'},
  'owner/reversals':{title:'Full order reversals',summary:'Authorize pre-preparation full tender reversals.'},
  'owner/settlements':{title:'Merchant settlement batches',summary:'Reconcile digital clearing queues against bank deposit statements.'},
  'owner/refunds':{title:'Historical refunds',summary:'Process clearing-first refunds for completed orders.'},
  'owner/tmethods':{title:'Treasury payment methods',summary:'Link disbursement methods to approved cash and bank accounts.'},
  'owner/accounting':{title:'Accounting, months & payroll',summary:'Initialize bookkeeping, manage accounting periods, balance adjustments, and payroll exports.'},
  'owner/closed-shifts':{title:'Closed drawer shifts',summary:'Audit closed shift counts, expected cash, and variances.'},
  'owner/trace':{title:'Stock & journal trace',summary:'Inspect stocked inventory valuation alongside balanced ledger journals.'},
  'owner/readiness':{title:'Branch readiness',summary:'Check setup prerequisites required before live daily service.'},
  'admin/staff':{title:'Named staff accounts',summary:'Create named operator accounts and assign branch roles.'},
  'admin/roles':{title:'Roles & permissions',summary:'Configure Cashier, Kitchen, Manager, and custom branch role grants.'},
  'admin/modules':{title:'Café modules',summary:'Enable or disable branch modules for authorized staff.'},
  'people/my-time':{title:'My time clock',summary:'Clock in or out on server time and request attendance corrections.'},
  'people/team':{title:'Team & shift schedule',summary:'Manage employee profiles linked to named accounts and Manila shift rosters.'},
  'people/branch-time':{title:'Branch attendance & approvals',summary:'Review branch attendance logs and decide employee time correction requests.'},
  'people/incidents':{title:'Restricted incident log',summary:'Confidential employee incident records for authorized managers.'},
  'documents/registry':{title:'Internal document register',summary:'Issue, inspect, reprint, or void internal non-fiscal branch documents.'},
  'documents/prints':{title:'Recorded copy history',summary:'Audit trail of verified HTML document copies generated for this branch.'},
  'devices/registers':{title:'Counter registers',summary:'Create, rename, and enable branch cash registers before issuing pairing codes.'},
  'devices/issue':{title:'Issue pairing code',summary:'Generate 5-minute one-time browser pairing codes and manage paired counter devices.'},
  'devices/pair':{title:'Pair this browser',summary:'Bind this counter browser to a branch cash register using an owner-issued code.'},
  'reports/trial-balance':{title:'Trial balance & party statements',summary:'Authoritative financial balances, operating summary, and visual breakdown.'},
  'reports/income':{title:'Income statement',summary:'Revenue, cost of goods sold, operating expenses, and period performance.'},
  'reports/position':{title:'Statement of financial position',summary:'Branch assets, liabilities, equity, and composition at the selected date.'},
  'reports/ledger':{title:'General ledger',summary:'Account-level journal postings and running balance over the selected date range.'},
  'reports/aging':{title:'AP & AR aging',summary:'Open supplier bills and customer receivables grouped by explicit due dates.'},
  'reports/reconciliation':{title:'Close & cash reconciliation',summary:'Compare closed shift drawer counts with posted ledger entries.'},
  'reports/margins':{title:'Product profitability',summary:'Revenue, recipe COGS, and gross margin across menu items.'},
  'reports/sale-costs':{title:'Order cost trace',summary:'Trace ingredient consumption and cost postings per completed sale.'},
  'reports/records':{title:'Records browser',summary:'Inspect paginated authoritative inventory, procurement, finance, and journal records.'},
  'settings/receipts':{title:'Receipt customization',summary:'Customize persisted non-fiscal receipt footer, paper width, and live 58/80mm sample previews.'},
  'settings/printers':{title:'Terminal printers & queue',summary:'Configure 58/80mm printer bindings, queue test prints, and inspect closed shift print history.'},
  'settings/policies':{title:'Branch operational policies',summary:'Review and publish company defaults, credit, discount, cash discrepancy, settlement, procurement and stock policies.'},
  'fulfillment/floor':{title:'Floor tables & reservations',summary:'Configure dining room tables, track active seating, transfer table orders, and manage table bookings.'},
  'fulfillment/popups':{title:'Pop-Up Stalls & Sub-Inventory',summary:'Create pop-up market stalls with dedicated sub-inventory drawn from main stock, curated menus, and event P&L.'},
  'fulfillment/deliveries':{title:'Daily deliveries',summary:'Assign riders, dispatch ready orders, and confirm completed deliveries.'},
  'fulfillment/rates':{title:'Delivery rates',summary:'Configure delivery fee rates frozen onto orders at checkout.'},
  'fulfillment/bookings':{title:'Reservation calendar',summary:'Schedule room and coffee cart bookings in Asia/Manila time.'},
  'fulfillment/commitments':{title:'Booking stock commitments',summary:'Reserve stock against confirmed bookings and convert to unpaid sales.'},
  'fulfillment/deposits':{title:'Booking deposits',summary:'Record unearned liability deposits and apply or refund after cancellation.'},
  'fulfillment/resources':{title:'Booking resources',summary:'Configure reservable spaces, events, and mobile coffee carts.'},
  'pos/sell':{title:'Counter sell & tender',summary:'Ring orders, apply discounts or parked drafts, and complete cash or verified digital payments.'},
  'pos/handoff':{title:'Ready for handoff',summary:'Serve prepared orders to counter or dine-in customers after kitchen completion.'},
  'pos/open-orders':{title:'Open & parked orders',summary:'Resume unpaid orders, park dining carts safely, or process manager-approved cancellations.'},
  'pos/history':{title:'Sales history & reprints',summary:'Review completed orders, verify tender records, print audited receipt copies, and view print logs.'},
  'pos/shift':{title:'My shift & cash count',summary:'Open register custody, perform blind cash counts, and complete shift closeout wizards.'},
  'pos/shift-records':{title:'Shift receipts & print queue',summary:'Reprint shift Z-close reports and monitor thermal printer jobs.'},
  'pos/exceptions':{title:'Expenses, transfers & reversals',summary:'Submit cash expense requests, handle manager-approved drawer movements, and review carry-overs.'},
};

export function screenMeta(route:RouteId|'unknown',subRoute:string,activeName?:string){
  const exact=subRoute?SUBROUTE_META[`${route}/${subRoute}`]:undefined;
  if(exact)return exact;
  if(route==='erp')return SUBROUTE_META['erp/balances'];
  if(route==='menu')return SUBROUTE_META['menu/products'];
  if(route==='owner')return SUBROUTE_META['owner/overview'];
  if(route==='account')return SUBROUTE_META['account/security'];
  if(route==='reports')return SUBROUTE_META['reports/trial-balance'];
  if(route==='settings')return SUBROUTE_META['settings/receipts'];
  if(route==='fulfillment')return SUBROUTE_META['fulfillment/deliveries'];
  if(route==='pos')return {title:'Point of sale',summary:'Take customer orders, complete cash or verified digital payments, hand off ready items, and run shifts.'};
  if(route==='kitchen')return {title:'Kitchen board',summary:'View station tickets, begin preparation, and mark paid orders ready for counter handoff.'};
  if(route==='devices')return {title:'Terminals & pairing',summary:'Pair counter browsers to branch cash registers and verify terminal custody.'};
  if(route==='admin')return {title:'Users & roles',summary:'Manage named staff accounts, branch role permissions, and active café modules.'};
  if(route==='setup')return {title:'Guided setup',summary:'Step-by-step branch initialization from modules and bookkeeping through opening stock and menu.'};
  if(route==='people')return {title:'Staff & attendance',summary:'Employee directory, shift schedules, clock-in/out records, and correction approvals.'};
  if(route==='documents')return {title:'Internal documents',summary:'Non-fiscal branch receiving and operational records with verified copy downloads.'};
  return {title:activeName??'Page not found',summary:''};
}

export function settingsAccessFrom(effective:Effective|null):boolean{
  if(!effective||!businessEnabled)return false;
  const erpOn=effective.features.some(f=>f.feature==='erp'&&f.enabled&&f.available);
  const salesOn=effective.features.some(f=>f.feature==='sales'&&f.enabled&&f.available);
  return (
    (erpOn&&(has(effective,'erp','stock_read')||has(effective,'erp','stock_setup')||has(effective,'erp','procurement_read')||has(effective,'erp','approve_finance')))||
    (salesOn&&(has(effective,'sales','register.manage')||has(effective,'sales','approve-close')||has(effective,'sales','approve-cash-operation')))
  );
}

/**
 * Derive role-first landing destination strictly from active features and effective grants (G2).
 * Finance-only users without Sales land directly in Financial Reports instead of a Sales-gated overview.
 */
export function landingRouteFrom(effective:Effective|null):RouteId{
  if(!effective)return 'owner';
  const admin=has(effective,'iam','admin');
  const salesOn=businessEnabled&&effective.features.some(f=>f.feature==='sales'&&f.enabled&&f.available);
  const erpOn=businessEnabled&&effective.features.some(f=>f.feature==='erp'&&f.enabled&&f.available);
  const peopleOn=businessEnabled&&effective.features.some(f=>f.feature==='people'&&f.enabled&&f.available);
  const docsOn=businessEnabled&&effective.features.some(f=>f.feature==='documents'&&f.enabled&&f.available);

  if(salesOn&&['physical-recovery-review','drawer-recovery-review','delivery-custody-review','delivery-custody-approve','delivery-custody-resolve'].some(a=>has(effective,'sales',a)))return 'owner';
  if(salesOn&&(has(effective,'sales','approve-close')||has(effective,'sales','report.read')))return 'owner';
  if(admin&&(salesOn||erpOn))return 'owner';
  if(admin)return 'admin';
  if(erpOn&&(has(effective,'erp','finance_read')||has(effective,'erp','journal_read')))return 'reports';
  if(salesOn&&(has(effective,'sales','prepare')||has(effective,'sales','ready')||has(effective,'sales','kitchen.read')))return 'kitchen';
  if(salesOn&&(has(effective,'sales','close')||has(effective,'sales','shift.read')))return 'pos';
  if(salesOn&&(has(effective,'sales','delivery.read')||has(effective,'sales','booking.read')))return 'fulfillment';
  if(erpOn&&(has(effective,'erp','stock_read')||has(effective,'erp','procurement_read')))return 'erp';
  if(erpOn&&(has(effective,'erp','catalog_read')||has(effective,'erp','catalog_write')))return 'menu';
  if(peopleOn&&(has(effective,'people','attendance.self')||has(effective,'people','employee.read')||has(effective,'people','attendance.manage')))return 'people';
  if(docsOn&&has(effective,'documents','read'))return 'documents';
  return 'owner';
}
