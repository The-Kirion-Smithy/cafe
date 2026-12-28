import {useState} from 'react';
import {cents,erp,id,money,uid,type Row} from '../qualification-api';
import {bounded,businessDate,Input,Pick,str,Btn,type Context} from '../qualification-shared';
import {Dialog} from '../ui/Dialog';
import {shortCode} from '../ui/Humanize';

// Exact-cost matching only. Exception approvals have no discoverable read contract.
// The existing transaction runner owns confirmation, idempotency and uncertain replay.
export function InvoiceMatch({c,open,onClose,receipts,orders,parties,current}:{
 c:Context;open:boolean;onClose:()=>void;receipts:Row[];orders:Row[];parties:Row[];current:boolean;
}){
 const [selected,setSelected]=useState(''),[reference,setReference]=useState(''),[amount,setAmount]=useState(''),[day,setDay]=useState(''),[why,setWhy]=useState('');
 const [unconfirmed,setUnconfirmed]=useState(false);
 const receipt=receipts.find(r=>r.receiptId===selected),order=orders.find(r=>r.orderId===receipt?.orderId);
 let parsed:number|null=null;try{parsed=cents(amount);}catch{/* Keep incomplete input editable. */}
 const supplier=(r:Row)=>str(parties.find(p=>p.partyId===r.supplierId)?.name??('Supplier '+shortCode(r.supplierId,'#')));
 const blocked=!c.grant('erp','ap_invoice')||!c.grant('erp','procurement_read')?'Invoice matching and purchasing read access are required.':
  !current?'Refresh purchasing data before matching.':!receipt||!order?'Select a receiving report with its purchase order loaded.':
  order.supplierId!==receipt.supplierId?'Supplier records differ. Refresh and ask a manager to review.':
  parsed===null||parsed<=0?'Enter a positive invoice amount in PHP.':
  !Number.isSafeInteger(receipt.costCentavos)||parsed!==receipt.costCentavos?'This flow requires the invoice amount to equal the receipt cost. Ask an accountant to review any difference.':
  !reference.trim()||reference.trim().normalize('NFKC').toUpperCase().length>128?'Enter the supplier invoice reference (up to 128 characters).':
  !/^\d{4}-\d{2}-\d{2}$/.test(day)?'Select the invoice business date.':
  !why.trim()||why.trim().length>500?'Enter a matching reason (up to 500 characters).':'';
 return <Dialog open={open} onClose={onClose} title="Match invoice to order & receipt" variant="drawer-right">
  <div className="form-stack">
   <p>Record an exact-cost supplier bill against its purchase order and receiving report. The server checks original receipt accounting, duplicate invoices and current purchasing rules before posting.</p>
   <Pick label="Receipt to match" rows={receipts} field="receiptId" display={r=>supplier(r)+' · '+shortCode(r.receiptId,'RC-')+' · '+money(r.costCentavos)+' · '+str(r.businessDate)} value={selected} set={v=>{setSelected(v);setReference('');setAmount('');setWhy('');}}/>
   {!receipts.length&&<p role="status">No receiving reports loaded. Receive a purchase order first, or load more receiving reports from the purchasing workspace.</p>}
   {receipt&&<dl className="report-detail"><div><dt>Supplier</dt><dd>{supplier(receipt)}</dd></div><div><dt>Purchase order</dt><dd>{shortCode(receipt.orderId,'PO-')}</dd></div><div><dt>Order total (PHP)</dt><dd>{money(order?.totalCentavos)}</dd></div><div><dt>Received quantity</dt><dd>{str(receipt.quantity)} base units</dd></div><div><dt>Receipt cost (PHP)</dt><dd>{money(receipt.costCentavos)}</dd></div></dl>}
   <Input label="Invoice reference" value={reference} set={setReference}/>
   <Input label="Invoice total (PHP)" value={amount} set={setAmount} inputMode="decimal"/>
   <Input label="Invoice business date" value={day} set={setDay} type="date"/>
   <Input label="Matching reason" value={why} set={setWhy}/>
   {blocked&&<p role="status">{blocked}</p>}
   {c.busy&&<p role="status">Finish the pending request before matching another invoice. Close this drawer to review request status or recheck the saved request.</p>}
   {unconfirmed&&<p role="status">No bill was confirmed in this view. Close this drawer to review request status before trying again. Your inputs are preserved.</p>}
   <Btn disabled={c.busy||!!blocked} onClick={async()=>{setUnconfirmed(false);const result=await c.run(()=>{
    if(blocked||!receipt||!order)throw Error(blocked||'Refresh the selected receiving report.');
    return erp('match-invoice-three-way',{invoiceId:uid(),receiptId:id(receipt.receiptId),supplierId:id(receipt.supplierId),supplierReference:bounded(reference,128),amountCentavos:cents(amount),businessDate:businessDate(day),varianceAccountId:null,exceptionApprovalId:null,reason:bounded(why,500)});
   },{title:'Match invoice to order & receipt',critical:true,confirmTitle:'Post this matched supplier bill?',confirmBody:`${reference.trim()} · ${money(parsed)} · ${supplier(receipt!)}. Creates a payable; record supplier payment separately.`,confirmLabel:'Post matched bill',onSuccess:()=>{setSelected('');setReference('');setAmount('');setDay('');setWhy('');onClose();}});if(!result)setUnconfirmed(true);}}>Review matched bill</Btn>
   <p className="muted">Differences requiring a variance account or independent exception approval are outside this exact-cost flow. No payment is made here.</p>
  </div>
 </Dialog>;
}
