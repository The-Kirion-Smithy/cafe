import {money} from '../qualification-api';

const STATUS_MAP:Record<string,string>={
  // Shift & reconciliation states
  Open:'Open',
  Paused:'Paused',
  ClosingBlindCount:'Closing: Blind count',
  Counted:'Counted (reconciliation)',
  ClosingAuthorization:'Awaiting supervisor variance approval',
  Closed:'Closed',
  ACTIVE:'Shift Active',
  PAUSED:'Shift Paused',
  CLOSING_BLIND_COUNT:'Closing: Blind Cash Count',
  CLOSING_RECONCILIATION:'Closing: Reconciliation & Review',
  CLOSING_AUTHORIZATION:'Closing: Variance Authorization',
  CLOSED:'Register Closed',
  Balanced:'Balanced',
  ExactMatch:'Balanced',
  Shortage:'Cash shortage',
  Overage:'Cash overage',
  ApprovedShortage:'Approved shortage',
  ApprovedOverage:'Approved overage',

  // Dispositions & drawer ops
  FullTurnover:'Full turnover (zero retained)',
  RetainedFloat:'Retained float',
  NextShiftTransfer:'Next-shift cash transfer',
  TreasuryDeposit:'Treasury deposit',
  CashIn:'Cash added to drawer',
  CashOut:'Cash removed from drawer',
  Drop:'Safe drop',
  Expense:'Petty cash expense',

  // Payments & tenders
  Cash:'Cash',
  ManualClearing:'Electronic / Transfer',
  GCASH:'GCash',
  MAYA:'Maya',
  CARD:'Card',
  BANK:'Bank transfer',
  Confirmed:'Confirmed',
  Pending:'Pending',
  Applied:'Applied',
  Delivered:'Delivered',
  Failed:'Failed',
  Uncertain:'Needs check',

  // Order lifecycle
  Preparing:'Preparing',
  Ready:'Ready for handoff',
  Fulfilled:'Handed off',
  Voided:'Cancelled',

  // Approvals & settlements
  PendingReview:'Awaiting approval',
  DiscrepancyReview:'Variance review needed',
  PendingApproval:'Awaiting approval',
  ApprovalStale:'Approval expired — re-approve',
  approval_stale:'Approver signed out — new request required',
  Approved:'Approved',
  Rejected:'Rejected',
  Recorded:'Recorded',
  HeldLiability:'Held deposit',
  Refunded:'Refunded',
  Expired:'Expired',
  Dispatched:'Out for delivery',
  Assigned:'Driver assigned',
  no_due_date:'No due date',
  current:'Current',
  days_1_30:'1–30 days past due',
  days_31_60:'31–60 days past due',
  days_61_90:'61–90 days past due',
  over_90:'Over 90 days past due',
  monetary_posted:'Monetary posted',
  non_monetary:'Non-monetary',
  asset:'Asset',
  liability:'Liability',
  equity:'Equity',
  income:'Income',
  expense:'Expense',
  cost_of_goods:'Cost of goods',

  // Purchasing, bookings & batch states
  requested:'Requested',
  approved:'Approved',
  rejected:'Rejected',
  request:'Purchase request',
  order:'Purchase order',
  receipt:'Goods receipt',
  Reserved:'Reserved',
  Cancelled:'Cancelled',
  Booking:'Table / space booking',
  Event:'Private event',
  CoffeeCart:'Coffee cart',
  Store:'Store mode',
  PopUp:'Pop-Up mode',
  DirectCounter:'Solo Pop-Up Bar',
  KitchenBoard:'Kitchen Board',
  popup_load_out:'Pop-up load out',
  popup_load_in:'Pop-up load in',
  popup_return_out:'Pop-up return out',
  popup_return_in:'Pop-up return in',
  popup_waste:'Pop-up teardown waste',
  Draft:'Draft',
  Active:'Active',

  // Balance adjustment & AR/AP
  BadDebtWriteOff:'Bad debt write-off',
  SupplierCreditNote:'Supplier credit note',
  NegotiatedSettlement:'Negotiated settlement',
  BalanceCorrection:'Balance correction',
  AP:'Supplier payable',
  AR:'Customer receivable',
};

const POSTING_MAP:Record<string,string>={
  tender_cash:'Cash payment',
  tender_clearing:'Electronic payment clearing',
  sale_revenue:'Sales revenue',
  sale_cogs:'Cost of goods sold',
  stock_receipt:'Inventory receipt',
  stock_consumption:'Recipe / stock usage',
  stock_waste:'Spoilage / waste',
  stock_count:'Physical count adjustment',
  stock_return:'Supplier return',
  drawer_variance:'Shift cash variance',
  drawer_drop:'Cash drawer drop',
  drawer_expense:'Petty cash expense',
  ap_invoice:'Supplier invoice',
  ap_settlement:'Supplier payment',
  ar_origination:'Customer receivable',
  ar_settlement:'Customer collection',
  merchant_settlement:'Merchant bank settlement',
  historical_refund:'Customer refund',
};

const ACTION_READABLE:Record<string,string>={
  'delivery-assign':'Assign driver',
  'delivery-dispatch':'Dispatch order',
  'delivery-deliver':'Confirm delivered',
  'delivery-fail':'Record failed delivery',
  'delivery-recover':'Retry returned goods',
  close:'Shift close variance',
  'cash-operation':'Drawer cash movement',
  void:'Order cancellation',
};

export function humanStatus(v:unknown):string{
  if(typeof v==='boolean')return v?'Yes':'No';
  if(typeof v!=='string'||!v.trim())return '—';
  const trimmed=v.trim();
  if(STATUS_MAP[trimmed])return STATUS_MAP[trimmed];
  return trimmed.replace(/([a-z])([A-Z])/g,'$1 $2').replace(/[_-]+/g,' ');
}

export function humanPosting(v:unknown):string{
  if(typeof v!=='string'||!v.trim())return '—';
  const key=v.trim();
  if(POSTING_MAP[key])return POSTING_MAP[key];
  return key.replace(/[_-]+/g,' ').replace(/^\w/,c=>c.toUpperCase());
}

export function humanActionName(v:unknown):string{
  if(typeof v!=='string'||!v.trim())return '—';
  const key=v.trim();
  if(ACTION_READABLE[key])return ACTION_READABLE[key];
  return key.replace(/[-_]+/g,' ').replace(/^\w/,c=>c.toUpperCase());
}

export function shortCode(idValue:unknown,prefix='#'):string{
  if(typeof idValue!=='string'||!idValue.trim())return '—';
  return prefix+idValue.trim().slice(0,6).toUpperCase();
}

export function isUuidLike(v:unknown):boolean{
  return typeof v==='string'&&/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i.test(v.trim());
}

const KEY_LABELS:Record<string,string>={
  receiptRef:'Receipt number',
  closingReference:'Closing reference',
  businessDate:'Business date',
  actualPaidDate:'Paid date',
  recordedAt:'Recorded timestamp',
  createdAt:'Created timestamp',
  updatedAt:'Updated timestamp',
  itemName:'Ingredient / item',
  locationName:'Storage location',
  partyName:'Supplier / customer',
  state:'Status',
  purchaseProgress:'Receiving progress',
  kind:'Type',
  effectKind:'Movement type',
  reason:'Notes / reason',
  version:'Record revision',
  quantity:'Quantity',
  orderedQuantity:'Ordered quantity',
  receivedQuantity:'Received quantity',
  remainingQuantity:'Remaining quantity',
  quantityDelta:'Quantity change',
  reservedDelta:'Reserved change',
  onHand:'Physical on hand',
  reserved:'Reserved',
  allocated:'Allocated',
  available:'Available',
};

const TECHNICAL_ID_KEYS=new Set([
  'saleId','itemId','locationId','partyId','supplierId','customerId','documentId',
  'requestId','orderId','receiptId','allocationId','journalId','movementId','voucherId',
  'sourceId','subjectId','reversalOf','actorId','batchId','shiftId','drawerId',
  'terminalId','revisionId','approvalId','exchangeId','bookingId','resourceId','commitmentId',
]);

export function splitRecordDetails(record:Record<string,unknown>):{
  business:{key:string;label:string;value:string}[];
  audit:{key:string;label:string;value:string}[];
}{
  const business:{key:string;label:string;value:string}[]=[];
  const audit:{key:string;label:string;value:string}[]=[];
  for(const [k,v] of Object.entries(record)){
    if(v!==null&&!['string','number','boolean'].includes(typeof v))continue;
    const rawLabel=KEY_LABELS[k]??k.replace(/Centavos$/,'').replace(/([a-z])([A-Z])/g,'$1 $2').replace(/^./,c=>c.toUpperCase());
    const formatted=k.endsWith('Centavos')
      ?money(v)
      :k==='state'||k==='kind'||k==='purchaseProgress'
        ?humanStatus(v)
        :k==='postingType'
          ?humanPosting(v)
          :typeof v==='boolean'
            ?(v?'Yes':'No')
            :v===null?'—':String(v);
    if(TECHNICAL_ID_KEYS.has(k)||isUuidLike(v)){
      audit.push({key:k,label:rawLabel,value:formatted});
    }else{
      business.push({key:k,label:rawLabel,value:formatted});
    }
  }
  return {business,audit};
}

export function parsePolicyValue(jsonStr:unknown):{kind:'boolean'|'number'|'string';raw:string;boolVal:boolean}{
  if(typeof jsonStr!=='string')return {kind:'string',raw:typeof jsonStr==='number'?String(jsonStr):'',boolVal:false};
  try{
    const parsed:unknown=JSON.parse(jsonStr);
    if(typeof parsed==='boolean')return {kind:'boolean',raw:String(parsed),boolVal:parsed};
    if(typeof parsed==='number')return {kind:'number',raw:String(parsed),boolVal:false};
    if(typeof parsed==='string')return {kind:'string',raw:parsed,boolVal:false};
  }catch{/* fallback to raw text */}
  return {kind:'string',raw:jsonStr,boolVal:false};
}
