import {type Row,money} from '../qualification-api';
import {useRead,Freshness,Loading,EmptyState,str,manilaDate,type Context} from '../qualification-shared';
import {shortCode} from '../ui/Humanize';

// Discovery is evidence of an existing authorization, never a payment or a new grant.
export function CreditPreparationEvidence(c:Context&{saleId?:string;branchReview?:boolean}){
 const permission=c.grant('sales','approve-cash-operation')?'approve-cash-operation':'shift.read';
 const path=c.saleId?'credit-prep-entitlements?saleId='+encodeURIComponent(c.saleId):c.branchReview?'credit-prep-entitlements':'';
 const q=useRead<Row[]>(c,'erp',path,permission,true,'sales');
 if(!path||!q.allowed)return null;
 return <details className="details-disclosure" style={{minWidth:0,maxWidth:'100%',overflowWrap:'anywhere'}}><summary>Recorded credit preparation authorizations</summary><section aria-label="Recorded credit preparation authorizations"><p>These are server-recorded credit authorizations, not cash payments. The server rechecks the order and outstanding credit before preparation. A missing or unreadable record does not authorize unpaid preparation.</p><Freshness q={q}/>
  {q.current&&!q.error&&q.data?(q.data.length?q.data.map(r=><article key={str(r.entitlementId)}><dl className="report-detail"><div><dt>Order</dt><dd>{shortCode(r.saleId,'#')}</dd></div><div><dt>Authorized credit (PHP)</dt><dd>{money(r.authorizedAmountCentavos)}</dd></div><div><dt>Recorded</dt><dd>{manilaDate(r.createdAt)}</dd></div><div><dt>Authorization reason</dt><dd>{str(r.reason)}</dd></div></dl><details className="audit-disclosure" style={{overflowWrap:'anywhere'}}><summary>Technical audit details</summary><p>Authorization {str(r.entitlementId)} · Order {str(r.saleId)} · Customer {str(r.customerId)} · Policy {str(r.policyRevisionId)} · Receivable {str(r.arDocumentId)} · Journal {str(r.arJournalId)} · Requester {str(r.requestedBy)} · Approver {str(r.approvedBy)}</p></details></article>):<EmptyState title="No recorded credit preparation authorization" message="Continue with confirmed payment or ask an independent manager to review the supported credit process."/>):<Loading q={q}/>}
 </section></details>;
}
