import type {Operation,Receipt,Row} from '../qualification-api';
import {money} from '../qualification-api';
import {Dialog} from './Dialog';

export interface OutcomeDetail{
  label:string;
  value:string;
}

export interface FormattedOutcome{
  title:string;
  message:string;
  replayed?:boolean;
  details?:OutcomeDetail[];
  auditRef?:string;
}

export interface TransactionMeta{
  title?:string;
  critical?:boolean;
  confirmTitle?:string;
  confirmBody?:string;
  confirmLabel?:string;
  confirmTone?:'primary'|'danger';
  summary?:(result:Row,replayed:boolean)=>FormattedOutcome;
  onSuccess?:(receipt:Receipt)=>void;
}

const OPERATION_LABELS:Record<string,string>={
  'location':'Save storage location',
  'item':'Save ingredient / item',
  'stock-key':'Prepare stock balance',
  'receive':'Receive stock',
  'direct-purchase':'Record direct purchase',
  'purchase-request':'Create purchase request',
  'approve-purchase':'Approve purchase request',
  'purchase-order':'Issue purchase order',
  'receiving-report':'Receive purchase order delivery',
  'receive-order-variance':'Receive documented delivery',
  'match-invoice':'Match supplier invoice',
  'match-invoice-three-way':'Match invoice to order & receipt',
  'purchase-batch-request':'Create multi-line purchase request',
  'purchase-batch-approve':'Approve purchase batch',
  'purchase-batch-order':'Issue batch purchase order',
  'purchase-batch-receive':'Receive batch delivery',
  'request-stock-operation':'Request stock operation',
  'approve-stock-operation':'Approve stock operation',
  'post-stock-operation':'Post stock operation',
  'popup-stall-create':'Create pop-up stall',
  'popup-stall-update':'Update pop-up stall',
  'popup-stall-load-stock':'Load stock into pop-up stall',
  'popup-stall-return-stock':'Return pop-up stall leftovers',
  'popup-stall-close':'Close pop-up stall',
  'cycle-count-start':'Start cycle count session',
  'cycle-count-line':'Record cycle count',
  'cycle-count-close':'Close cycle count session',
  'stock-lot':'Record stock lot',
  'stock-lot-depletion':'Record lot depletion',
  'replenishment-policy':'Publish replenishment policy',
  'purchasing-unit':'Publish purchasing unit',
  'retire-purchasing-unit':'Retire purchasing unit',
  'party':'Save supplier or customer',
  'allocate':'Record payment allocation',
  'allocate-assisted':'Allocate AP/AR settlement',
  'disbursement-request':'Request supplier disbursement',
  'disbursement-decision':'Review supplier disbursement',
  'disbursement-record':'Record supplier disbursement',
  'request-receivable':'Request customer receivable',
  'approve-receivable':'Approve customer receivable',
  'originate-receivable':'Originate receivable',
  'credit-policy':'Update customer credit policy',
  'party-credit-terms':'Publish party credit terms',
  'balance-adjustment-request':'Request balance adjustment',
  'balance-adjustment-decide':'Review balance adjustment',
  'standard-accounting-provision':'Initialize café bookkeeping',
  'monthly-period-open':'Open accounting month',
  'monthly-period-close':'Close accounting month',
  'merchant-settlement-prepare':'Prepare settlement batch',
  'merchant-settlement-decide':'Review settlement batch',
  'historical-refund-request':'Request historical refund',
  'historical-refund-decide':'Review historical refund',
  'treasury-method':'Save treasury payment method',
  'branch-policy':'Save branch policy',
  'catalog-variant':'Save menu product',
  'menu-label':'Update menu product label',
  'menu-modifiers':'Save product modifiers',
  'variant-strategy':'Update product stock mode',
  'channel-policy':'Save kitchen station & channels',
  'recipe-version':'Publish recipe version',
  'recipe-bindings':'Bind recipe to menu product',
  'price-schedule':'Publish price update',
  'discount-rule':'Publish discount rule',
  'onboarding-import-commit':'Commit CSV import',
  'opening-float-policy':'Save opening cash float policy',
  'closing-disposition-policy':'Save closing cash policy',
  'expense-category':'Publish expense category',
  'expense-allowance':'Save expense allowance',
  'approve-close':'Approve shift variance',
  'evidence-resolve':'Review payment evidence',
  'approve-cash-operation':'Approve cash drawer movement',
  'drawer-operation-cancel':'Cancel drawer movement',
  'approve-mixed-reversal':'Approve full order reversal',
  'cafe-table':'Save dining table',
  'cafe-table-status':'Update table status',
  'cafe-table-transfer':'Transfer table order',
  'cafe-reservation':'Create reservation',
  'cafe-reservation-update':'Update reservation status',
  'open':'Open cashier shift',
  'pause':'Pause cashier shift',
  'resume':'Resume cashier shift',
  'initiate-close':'Start shift closeout',
  'count':'Record blind shift count',
  'request-variance-authorization':'Request supervisor variance authorization',
  'authorize-close':'Authorize variance and close shift',
  'close':'Close cashier shift',
  'confirm-cart':'Confirm counter order',
  'cash-intent':'Begin cash payment',
  'cash-complete':'Complete cash payment',
  'physical-recovery-review':'Record physical recovery evidence',
  'drawer-recovery-review':'Record independent drawer evidence',
  'delivery-custody-review':'Record original delivery custody evidence',
  'electronic-confirm':'Complete electronic payment',
  'evidence-submit':'Submit payment evidence',
  'approve_void':'Approve order cancellation',
  'void-unpaid':'Cancel unpaid order',
  'fulfill':'Complete order handoff',
  'kitchen-ack':'Accept kitchen ticket',
  'prepare':'Start ticket preparation',
  'ready':'Mark ticket ready',
  'register':'Save counter register',
  'printer-config':'Save terminal printer layout',
  'thermal-test-print':'Queue printer test print',
  'customer-receipt-print':'Queue customer receipt print',
  'kitchen-ticket-print':'Queue kitchen ticket print',
};

export function describeOperation(op:Operation):string{
  const pathKey=op.path.startsWith('registers/')?'register':op.path.startsWith('recipe-bindings/')?'recipe-bindings':op.path;
  return OPERATION_LABELS[pathKey]??'Branch transaction';
}

export function translateFailure(raw:string):{headline:string;guidance:string;technical?:string}{
  const clean=raw.trim();
  if(/Missing or ambiguous ERP resource/i.test(clean)){
    return {
      headline:'Prerequisite setup required before completing this action',
      guidance:'Verify that café bookkeeping is initialized, the selected business date falls inside an open accounting month, and all selected ingredients, locations, and accounts are active.',
      technical:clean,
    };
  }
  if(/ERP version or state conflict|Conflict\b|version/i.test(clean)){
    return {
      headline:'Record changed since it was opened',
      guidance:'Refresh the view so you have the latest version, verify the current figures, and try again. Your inputs have been preserved.',
      technical:clean,
    };
  }
  if(/Connection lost|uncertain|network/i.test(clean)){
    return {
      headline:'Connection lost — outcome uncertain',
      guidance:'Do not repeat cash collection or re-submit under a new request. Use "Recheck exact request" to verify whether the server saved your submission.',
      technical:clean,
    };
  }
  if(/Session expired/i.test(clean)){
    return {
      headline:'Session expired',
      guidance:'Sign in again to resume.',
      technical:clean,
    };
  }
  if(/Access denied|permission/i.test(clean)){
    return {
      headline:'Action not permitted for your account',
      guidance:'Ask a branch owner or administrator to grant access if you need to perform this step.',
      technical:clean,
    };
  }
  return {
    headline:'Action could not be completed',
    guidance:clean||'Unexpected response. Review your inputs and try again.',
  };
}

function extractAuditRef(result:Row):string|undefined{
  const refs:string[]=[];
  if(typeof result.journalId==='string'&&result.journalId)refs.push('Journal '+result.journalId.slice(0,8).toUpperCase());
  if(typeof result.movementId==='string'&&result.movementId)refs.push('Movement '+result.movementId.slice(0,8).toUpperCase());
  if(typeof result.saleId==='string'&&result.saleId)refs.push('Order #'+result.saleId.slice(0,6).toUpperCase());
  if(typeof result.receiptId==='string'&&result.receiptId)refs.push('Receipt '+result.receiptId.slice(0,8).toUpperCase());
  return refs.length?refs.join(' · '):undefined;
}

export function formatTransactionOutcome(op:Operation,receipt:Receipt,meta?:TransactionMeta):FormattedOutcome{
  const r=receipt.result??{};
  if(meta?.summary){
    const custom=meta.summary(r,receipt.replayed);
    return {...custom,replayed:receipt.replayed,auditRef:custom.auditRef??extractAuditRef(r)};
  }

  const label=meta?.title??describeOperation(op);
  const pathKey=op.path.startsWith('registers/')?'register':op.path.startsWith('recipe-bindings/')?'recipe-bindings':op.path;
  const cmd=(op.body&&typeof op.body==='object'&&'command'in op.body)?(op.body as Row).command as Row|undefined:undefined;
  const auditRef=extractAuditRef(r);
  const replayNote=receipt.replayed?' (already recorded earlier — no duplicate change was made)':'';

  if(pathKey==='standard-accounting-provision'){
    const accts=typeof r.activeAccountCount==='number'?r.activeAccountCount:undefined;
    const maps=typeof r.approvedPostingMapCount==='number'?r.approvedPostingMapCount:undefined;
    return {
      title:'Café bookkeeping initialized',
      message:`Standard chart of accounts and posting rules are active${accts!==undefined?` (${accts} accounts${maps!==undefined?`, ${maps} posting rules`:''})`:''}${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='monthly-period-open'){
    const yr=cmd?.year,mo=cmd?.month;
    const monthLabel=(typeof yr==='number'&&typeof mo==='number'&&mo>=1&&mo<=12)
      ?new Intl.DateTimeFormat('en-PH',{month:'long',year:'numeric'}).format(new Date(yr,mo-1,1))
      :'Selected accounting period';
    return {
      title:`${monthLabel} accounting month opened`,
      message:`${monthLabel} is now open for inventory receipts, sales, and daily shift postings${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='monthly-period-close'){
    return {
      title:'Accounting month closed',
      message:`Selected accounting month has been locked cleanly${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='receive'){
    const qty=cmd?.quantity;
    const cost=cmd?.costCentavos;
    return {
      title:'Stock received successfully',
      message:`Recorded ${typeof qty==='number'?qty:'stock'} units${typeof cost==='number'?` (${money(cost)})`:''}${replayNote}. Updated balances are shown below.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='stock-key'){
    return {
      title:'Stock balance prepared',
      message:`Ingredient linked to storage location and ready for stock tracking${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='direct-purchase'){
    const cost=cmd?.costCentavos;
    return {
      title:'Direct purchase recorded',
      message:`Recorded purchase${typeof cost==='number'?` (${money(cost)})`:''} with inventory and payable entries updated${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='approve-close'){
    return {
      title:'Shift close approved',
      message:`Cashier shift count and variance have been reconciled and closed${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='confirm-cart'){
    return {
      title:'Order confirmed',
      message:`Order is ready for payment collection below${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='cash-intent'){
    const rec=typeof r.receivedCentavos==='number'?money(r.receivedCentavos):undefined;
    const chg=typeof r.changeCentavos==='number'?money(r.changeCentavos):undefined;
    const app=typeof r.appliedCentavos==='number'?money(r.appliedCentavos):undefined;
    return {
      title:'Cash exchange started',
      message:`Received ${rec??'cash'}${chg&&r.changeCentavos!==0?` · change due ${chg}`:''}${app?` · applied ${app}`:''}. Tap "Confirm cash received" to complete payment and send the kitchen ticket${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='cash-complete'){
    return {
      title:'Payment completed',
      message:`Cash payment posted to the branch ledger and order sent to the Kitchen Board${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='electronic-confirm'){
    const full=r.fullyPaid===true;
    return {
      title:full?'Payment completed':'Electronic tender recorded',
      message:full
        ?`Electronic payment confirmed cleanly and order sent to the Kitchen Board${replayNote}.`
        :`Recorded electronic tender; ${typeof r.remainingCentavos==='number'?money(r.remainingCentavos):'remaining balance'} due${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='void-unpaid'){
    return {
      title:'Order cancelled',
      message:`Unpaid order cancelled cleanly and any reserved stock released${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='approve_void'){
    return {
      title:'Cancellation approved',
      message:`Manager authorization recorded. Keep this manager session signed in on your device while the cashier clicks Confirm cancel unpaid order in Point of Sale${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='approve-mixed-reversal'){
    return {
      title:'Full order reversal authorized (Step 1 of 2)',
      message:`Manager approval recorded. Keep this manager session signed in while the cashier completes the reversal under Point of Sale → More → Expenses & Reversals${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='approve-stock-operation'){
    return {
      title:'Stock adjustment approved (Step 1 of 2)',
      message:`Manager approval recorded. Keep this manager session signed in while the requester clicks Post approved in Inventory → Waste, transfers & returns${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='expense-decision'){
    const approved=r.state==='Approved';
    return {
      title:approved?'Petty cash approved (Step 1 of 2)':'Petty cash decision recorded',
      message:approved
        ?`Manager approval recorded. Keep this manager session signed in while the cashier takes cash from drawer under Point of Sale → More → Expenses & Reversals${replayNote}.`
        :`Petty cash request decision recorded${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='evidence-submit'){
    return {
      title:'Electronic tender submitted for review',
      message:`Waiting for a manager or owner to confirm payment evidence in Approvals before applying to the balance${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='fulfill'){
    return {
      title:'Order handed off',
      message:`Order marked Fulfilled${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }
  if(pathKey==='onboarding-import-commit'){
    return {
      title:'CSV import completed',
      message:`Validated records imported cleanly into this branch${replayNote}.`,
      replayed:receipt.replayed,
      auditRef,
    };
  }

  return {
    title:receipt.replayed?`${label} — already recorded`:`${label} completed`,
    message:`Confirmed cleanly and records refreshed${replayNote}.`,
    replayed:receipt.replayed,
    auditRef,
  };
}

export function ConfirmMutationDialog({pendingConfirm,busy,onCancel,onConfirm}:{pendingConfirm:{meta:TransactionMeta}|null;busy:boolean;onCancel:()=>void;onConfirm:()=>void}){
  const m=pendingConfirm?.meta;
  return (
    <Dialog
      open={!!m}
      onClose={()=>{if(!busy)onCancel();}}
      title={m?.confirmTitle??'Confirm action'}
      variant="modal"
      size="sm"
      lightDismiss={false}
      footer={
        <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
          <button type="button" className="secondary" disabled={busy} onClick={onCancel}>Cancel</button>
          <button type="button" className={m?.confirmTone==='danger'?'danger':'primary'} disabled={busy} onClick={onConfirm}>
            {busy?'Submitting…':(m?.confirmLabel??'Confirm & submit')}
          </button>
        </div>
      }
    >
      <p style={{margin:0,lineHeight:1.5}}>{m?.confirmBody??'Review the selected details before confirming.'}</p>
    </Dialog>
  );
}

export function OutcomeModal({outcome,onClose}:{outcome:FormattedOutcome|null;onClose:()=>void}){
  return (
    <Dialog
      open={!!outcome}
      onClose={onClose}
      title={outcome?.title??'Confirmed'}
      subtitle={outcome?.replayed?'Existing confirmed transaction':undefined}
      variant="modal"
      size="sm"
      footer={
        <div className="action-row" style={{justifyContent:'flex-end',width:'100%'}}>
          <button type="button" className="primary" onClick={onClose}>Done</button>
        </div>
      }
    >
      <div className="form-stack" role="status" aria-live="polite" style={{marginTop:0}}>
        <p style={{margin:0,lineHeight:1.5}}>{outcome?.message}</p>
        {outcome?.details&&outcome.details.length>0&&(
          <dl className="report-detail" style={{marginTop:'6px'}}>
            {outcome.details.map(d=>(
              <div key={d.label}><dt>{d.label}</dt><dd>{d.value}</dd></div>
            ))}
          </dl>
        )}
        {outcome?.auditRef&&(
          <details className="details-disclosure" style={{marginTop:'4px'}}>
            <summary>Audit reference</summary>
            <p className="muted" style={{margin:'4px 0 0',fontSize:'12.5px'}}>{outcome.auditRef}</p>
          </details>
        )}
      </div>
    </Dialog>
  );
}

export function OutcomeBanner({outcome,onDismiss}:{outcome:FormattedOutcome|null;onDismiss:()=>void}){
  if(!outcome)return null;
  return (
    <div className="notice outcome-banner" role="status" aria-live="polite" style={{display:'flex',justifyContent:'space-between',alignItems:'flex-start',gap:'12px'}}>
      <div>
        <strong>{outcome.title}</strong>
        <span>{outcome.message}</span>
        {outcome.auditRef&&(
          <details className="details-disclosure" style={{marginTop:'4px'}}>
            <summary style={{fontSize:'12px'}}>Audit reference</summary>
            <span className="muted" style={{fontSize:'12px'}}>{outcome.auditRef}</span>
          </details>
        )}
      </div>
      <button type="button" className="secondary compact-btn" aria-label="Dismiss notification" onClick={onDismiss}>Dismiss</button>
    </div>
  );
}
