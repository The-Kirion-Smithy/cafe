import {GovernanceEditors} from './governance-editors';
import {useEffect,useMemo,useState} from 'react';
import {businessEnabled as qualification} from '../qualification-mode';
import {erp,uid,id,cents,money,type Row} from '../qualification-api';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {InlineGuide} from '../ui/GuideDrawer';
import {ShiftCloseThermalPanel} from '../ui/PrintControls';
import {buildCustomerReceiptInnerHtml,buildShiftCloseInnerHtml,printIsolatedReceiptDocument} from '../ui/ReceiptPrint';
import {humanActionName,humanStatus,parsePolicyValue,shortCode} from '../ui/Humanize';
import {Btn,EmptyState,Freshness,Input,Loading,Panel,Pick,Table,bounded,registerName,str,useRead,type Context} from '../qualification-shared';

const DEFAULT_FOOTER='Internal Non-Fiscal Acknowledgment · Thank you for visiting';

function formatPolicyJson(jsonStr:unknown):string{
 const p=parsePolicyValue(jsonStr);
 if(p.kind==='boolean')return p.boolVal?'Enabled':'Disabled';
 return p.raw;
}

const OPENING_MODE_LABELS:Record<string,string>={
 FixedFloat:'Fixed float',
 PriorShiftTransfer:'Prior shift transfer',
 Hybrid:'Fixed float or prior transfer',
};
const CLOSING_MODE_LABELS:Record<string,string>={
 FullTurnover:'Full turnover',
 RetainedFloat:'Retained float',
 NextShiftTransfer:'Next-shift handover',
 TreasuryDeposit:'Treasury deposit',
};

const OPERATIONAL_POLICIES:{key:string;label:string;unit:string;description:string;kind:'number'|'bool';min?:number;max?:number}[]=[
 {key:'kitchen_prep_warning_minutes',label:'Kitchen prep warning threshold',unit:'minutes',description:'Flags tickets waiting longer than this threshold on the Kitchen Board.',kind:'number',min:1,max:120},
 {key:'booking_default_deposit_percent',label:'Default booking deposit',unit:'%',description:'Suggested advance deposit percentage for new catering or event bookings.',kind:'number',min:0,max:100},
 {key:'lot_expiry_warning_days',label:'Stock lot expiry alert window',unit:'days',description:'Highlights expiring inventory batches ahead of expiry.',kind:'number',min:1,max:365},
 {key:'require_table_for_dine_in_draft',label:'Require table label for dine-in drafts',unit:'true/false',description:'Reminds cashiers to assign a dining table before parking dine-in carts.',kind:'bool'},
];

const DESTS=new Set(['receipts','printers','policies']);

export function SettingsWorkspace(c:Context){
 const activeDest=DESTS.has(c.subRoute??'')?(c.subRoute as 'receipts'|'printers'|'policies'):'receipts';

 const policies=useRead<Row[]>(c,'erp',qualification&&c.grant('erp','stock_read')?'branch-policies':'','stock_read',true);
 const policyHistory=useRead<Row[]>(c,'erp',qualification&&c.grant('erp','stock_read')?'branch-policy-history?limit=25&offset=0':'','stock_read',true);
 const stockAdjPolicies=useRead<Row[]>(c,'erp',qualification&&activeDest==='policies'&&c.grant('erp','stock_read')?'stock-adjustment-policies':'','stock_read',false);
 const creditPrepPolicies=useRead<Row[]>(c,'erp',qualification&&activeDest==='policies'?'credit-prep-policies':'','shift.read',false,'sales');
 const openingFloatPolicies=useRead<Row[]>(c,'erp',qualification&&activeDest==='policies'?'opening-float-policies':'','approve-cash-operation',false,'sales');
 const closingDispPolicies=useRead<Row[]>(c,'erp',qualification&&activeDest==='policies'?'closing-disposition-policies':'','approve-cash-operation',false,'sales');
 const openingRegisters=useRead<Row[]>(c,'erp',qualification&&activeDest==='policies'?'opening-registers':'','approve-cash-operation',false,'sales');
 const printerConfigs=useRead<Row[]>(c,'erp','printer-configs','shift.read',false,'sales');
 const registerAdmin=useRead<{registers:Row[]}>(c,'sales',c.grant('sales','register.manage')?'register-admin':'','register.manage');
 const ownRegisters=useRead<Row[]>(c,'sales',c.grant('sales','register.manage')?'':'registers','shift.read',false);
 const registers={data:c.grant('sales','register.manage')?registerAdmin.data?.registers:ownRegisters.data};

 const activeFooterRow=useMemo(
  ()=>(policies.data??[]).find(r=>r.policyKey==='receipt_footer_note'),
  [policies.data],
 );
 const savedFooter=useMemo(()=>{
  if(!activeFooterRow)return '';
  return parsePolicyValue(activeFooterRow.effectiveValueJson).raw;
 },[activeFooterRow]);

 const [footerDraft,setFooterDraft]=useState('');
 const [footerReason,setFooterReason]=useState('Update branch receipt footer');
 const [previewTemplate,setPreviewTemplate]=useState<'customer'|'shift'>('customer');
 const [sandboxSubtitle,setSandboxSubtitle]=useState('');
 const [sandboxShowSplit,setSandboxShowSplit]=useState(true);

 const [selectedTerminalId,setSelectedTerminalId]=useState('');
 const [widthDraft,setWidthDraft]=useState<'58'|'80'>('58');

 const [policyKey,setPolicyKey]=useState(OPERATIONAL_POLICIES[0].key);
 const [policyVal,setPolicyVal]=useState('15');
 const [policyEnabled,setPolicyEnabled]=useState(true);
 const [policyReason,setPolicyReason]=useState('Branch operational adjustment');

 // Cash & Shift Float Policy editors (canonical Settings home, with snapshotted expectedRevisionId)
 const [floatDrawer,setFloatDrawer]=useState('');
 const [floatExpectedRev,setFloatExpectedRev]=useState<string|null>(null);
 const [floatMode,setFloatMode]=useState('FixedFloat');
 const [floatAmount,setFloatAmount]=useState('2000.00');
 const [floatExtra,setFloatExtra]=useState(false);
 const [floatEnabled,setFloatEnabled]=useState(true);
 const [floatReason,setFloatReason]=useState('Update register opening float policy');

 const [closeDrawer,setCloseDrawer]=useState('');
 const [closeExpectedRev,setCloseExpectedRev]=useState<string|null>(null);
 const [closeMode,setCloseMode]=useState('FullTurnover');
 const [closeRetained,setCloseRetained]=useState('0.00');
 const [closeEnabled,setCloseEnabled]=useState(true);
 const [closeReason,setCloseReason]=useState('Update register closing cash policy');

 const floatReadReady=openingFloatPolicies.current&&!openingFloatPolicies.error&&openingRegisters.current&&!openingRegisters.error;
 const closeReadReady=closingDispPolicies.current&&!closingDispPolicies.error&&openingRegisters.current&&!openingRegisters.error;
 const liveFloatRev=floatDrawer?((openingFloatPolicies.data??[]).find(x=>x.drawerId===floatDrawer)?.revisionId as string|undefined)??null:null;
 const liveCloseRev=closeDrawer?((closingDispPolicies.data??[]).find(x=>x.drawerId===closeDrawer)?.revisionId as string|undefined)??null:null;
 const floatStale=!!floatDrawer&&floatReadReady&&liveFloatRev!==floatExpectedRev;
 const closeStale=!!closeDrawer&&closeReadReady&&liveCloseRev!==closeExpectedRev;

 useEffect(()=>{
  setFooterDraft(savedFooter);
 },[savedFooter]);

 const regTerminals=useMemo(()=>{
  const map=new Map<string,{terminalId:string;label:string;config?:Row}>();
  for(const r of registers.data??[]){
   const tid=str(r.terminalId);
   if(!tid)continue;
   map.set(tid,{terminalId:tid,label:registerName(r)});
  }
  for(const cfg of printerConfigs.data??[]){
   const tid=str(cfg.terminalId);
   if(!tid)continue;
   const prev=map.get(tid);
   map.set(tid,{terminalId:tid,label:(prev?.label??str(cfg.deviceName))||shortCode(tid,'POS-'),config:cfg});
  }
  return [...map.values()];
 },[registers.data,printerConfigs.data]);

 useEffect(()=>{
  if(!selectedTerminalId&&regTerminals.length>0){
   setSelectedTerminalId(regTerminals[0].terminalId);
  }
 },[selectedTerminalId,regTerminals]);

 const selectedPrinter=regTerminals.find(t=>t.terminalId===selectedTerminalId)?.config;
 useEffect(()=>{
  if(selectedPrinter){
   setWidthDraft(Number(selectedPrinter.paperWidthMm)===80?'80':'58');
  }
 },[selectedPrinter?.terminalId,selectedPrinter?.paperWidthMm]);

 const canEditPolicies=c.grant('erp','stock_setup');
 const canManagePrinter=c.grant('sales','register.manage');

 const navCategories:SubnavCategory[]=[
  {id:'receipts',label:'Receipts & layout',items:[{id:'receipts',label:'Receipts & layout'}]},
  {id:'printers',label:'Printers & queue',items:[{id:'printers',label:'Terminal printers & queue'}]},
  {id:'policies',label:'Branch policies',items:[{id:'policies',label:'Branch operational policies'}]},
 ];

 const selectDest=(dest:string)=>{
  const target=`#/settings/${dest}`;
  if(window.location.hash!==target)window.location.hash=target;
 };

 function saveFooter(nextFooter:string,reasonText:string){
  if(!canEditPolicies)return;
  c.run(()=>erp('branch-policy',{
   revisionId:uid(),
   expectedRevisionId:typeof activeFooterRow?.revisionId==='string'?id(activeFooterRow.revisionId):null,
   policyKey:'receipt_footer_note',
   valueJson:JSON.stringify(nextFooter.trim()),
   reason:reasonText.trim()||'Update receipt footer',
  }),{title:'Receipt footer update'});
 }

 function savePaperWidth(nextMm:'58'|'80'){
  if(!selectedTerminalId||!canManagePrinter)return;
  const existing=selectedPrinter;
  const is80=nextMm==='80';
  const deviceAddress=typeof existing?.deviceAddress==='string'&&existing.deviceAddress.trim()?existing.deviceAddress.trim():null;
  const rawTransport=typeof existing?.transportKind==='string'?existing.transportKind.trim():'';
  const transportKind=deviceAddress?(['WindowsQueue','BluetoothClassic'].includes(rawTransport)?rawTransport:'WindowsQueue'):'None';
  const rawEncoding=typeof existing?.encoding==='string'?existing.encoding.trim():'';
  const encoding=['CP437','CP858','UTF8'].includes(rawEncoding)?rawEncoding:'UTF8';
  const deviceName=transportKind==='None'?null:(typeof existing?.deviceName==='string'&&existing.deviceName.trim()?existing.deviceName.trim():'Front Counter Printer');
  c.run(()=>erp('printer-config',{
   revisionId:uid(),
   expectedRevisionId:typeof existing?.revisionId==='string'?id(existing.revisionId):null,
   terminalId:id(selectedTerminalId),
   transportKind,
   deviceName,
   deviceAddress,
   paperWidthMm:is80?80:58,
   dotWidth:is80?576:384,
   charsPerLine:is80?48:32,
   encoding,
   autoPrintShiftClose:typeof existing?.autoPrintShiftClose==='boolean'?existing.autoPrintShiftClose:true,
  }),{title:`Printer width set to ${nextMm}mm`});
 }

 const activeFooterDisplay=(footerDraft||savedFooter||DEFAULT_FOOTER).trim();
 const footerRows=(policyHistory.data??[]).filter(r=>r.policyKey==='receipt_footer_note');
 const opPolicies=(policies.data??[]).filter(r=>r.policyKey!=='receipt_footer_note');
 const currentPolicyDef=OPERATIONAL_POLICIES.find(p=>p.key===policyKey)??OPERATIONAL_POLICIES[0];
 const currentPolicyRow=opPolicies.find(r=>r.policyKey===policyKey);
 const footerLocked=activeFooterRow?.centrallyLocked===true;

 return (
  <div className="thermal-stack">
   <Subnav categories={navCategories} activeId={activeDest} baseRoute="settings" onSelect={selectDest} ariaLabel="Settings sections"/>

   {activeDest==='receipts'&&(
    <div className="thermal-stack">
     <Panel title="Receipt customization & live sample preview" subtitle="Configure authoritative receipt settings that appear across POS checkouts, reprints, and thermal printouts.">
      <div className="settings-preview-layout">
       <div className="form-stack" style={{marginTop:0}}>
        <div className="pill-tabs" role="tablist" aria-label="Sample receipt template">
         <button type="button" role="tab" aria-selected={previewTemplate==='customer'} className={previewTemplate==='customer'?'active':''} onClick={()=>setPreviewTemplate('customer')}>Customer receipt (RCP)</button>
         <button type="button" role="tab" aria-selected={previewTemplate==='shift'} className={previewTemplate==='shift'?'active':''} onClick={()=>setPreviewTemplate('shift')}>Shift-closing summary (SC)</button>
        </div>

        {qualification?(
         <div className="panel" style={{padding:'16px',margin:0}}>
          <div className="panel-head" style={{marginBottom:'8px'}}>
           <div>
            <h3 style={{margin:0}}>Branch receipt footer message</h3>
            <small className="muted">Persisted server-side for all POS customer receipts &amp; shift summaries in {c.branchName||'this branch'}.</small>
           </div>
           <Freshness q={policies}/>
          </div>
          {!canEditPolicies&&(
           <div className="notice compact-notice" style={{marginBottom:'10px'}}>
            <strong>Read-only access</strong>
            <span>Ask a branch owner or user with branch policy permission to modify saved footer text.</span>
           </div>
          )}
          <div className="form-stack">
           <label>Footer text shown at bottom of receipts
            <textarea
             aria-label="Receipt footer text"
             rows={2}
             maxLength={240}
             disabled={!canEditPolicies||c.busy}
             value={footerDraft}
             onChange={e=>setFooterDraft(e.target.value)}
             placeholder={DEFAULT_FOOTER}
            />
           </label>
           <Input label="Change reason (audit note)" value={footerReason} set={setFooterReason} placeholder="e.g. Update closing greeting & wifi note"/>
           {footerLocked&&<p className="muted" style={{margin:0}}>Locked at company level; branch overrides disabled.</p>}
           <div className="action-row">
            <Btn className="primary" disabled={c.busy||!canEditPolicies||footerLocked||!footerReason.trim()} onClick={()=>saveFooter(footerDraft,footerReason)}>Save footer text</Btn>
            <button type="button" className="secondary" disabled={c.busy||!canEditPolicies||footerLocked} onClick={()=>{setFooterDraft(DEFAULT_FOOTER);saveFooter(DEFAULT_FOOTER,'Reset receipt footer to standard non-fiscal default');}}>Reset to default</button>
           </div>
          </div>
         </div>
        ):(
         <div className="notice compact-notice" style={{marginBottom:0}}>
          <strong>Branch footer customization requires operational workspace</strong>
          <span>Receipt footer policy endpoints run in operational / qualification ERP mode.</span>
         </div>
        )}

        <div className="panel" style={{padding:'16px',margin:0}}>
         <div className="panel-head" style={{marginBottom:'8px'}}>
          <div>
           <h3 style={{margin:0}}>Terminal thermal paper width</h3>
           <small className="muted">Persisted per counter terminal in printer hardware settings (affects POS receipt preview &amp; ESC/POS formatting).</small>
          </div>
          <Freshness q={printerConfigs}/>
         </div>
         {regTerminals.length>0?(
          <div className="form-stack">
           <label>Counter terminal
            <select aria-label="Counter terminal for paper width" value={selectedTerminalId} onChange={e=>setSelectedTerminalId(e.target.value)}>
             {regTerminals.map(t=><option key={t.terminalId} value={t.terminalId}>{t.label}{t.config?` · ${str(t.config.paperWidthMm)}mm`:' · Not configured'}</option>)}
            </select>
           </label>
           <div className="tender-mode-tabs" role="group" aria-label="Paper width">
            <button type="button" className={widthDraft==='58'?'active':''} onClick={()=>setWidthDraft('58')}>58mm roll (32 cols)</button>
            <button type="button" className={widthDraft==='80'?'active':''} onClick={()=>setWidthDraft('80')}>80mm roll (48 cols)</button>
           </div>
           <div className="action-row">
            <Btn className="primary" disabled={c.busy||!canManagePrinter||!selectedTerminalId} onClick={()=>savePaperWidth(widthDraft)}>Save {widthDraft}mm width to terminal</Btn>
            <Btn className="secondary" disabled={c.busy||!selectedTerminalId||!c.grant('sales','register.manage')} onClick={()=>c.run(()=>erp('thermal-test-print',{jobId:uid(),terminalId:id(selectedTerminalId),reason:'Settings layout test print'}),{title:'Test print queued'})}>Queue test print</Btn>
           </div>
          </div>
         ):<EmptyState title="No terminals found yet" message="Create a counter register in Terminals & pairing → Counter registers to bind thermal paper widths. You can still preview 58mm and 80mm layouts on the right."/>}
        </div>

        <details className="audit-disclosure">
         <summary>Additional header &amp; display options (Preview only · Pending backend support)</summary>
         <div className="form-stack" style={{marginTop:'10px'}}>
          <div className="notice compact-notice" style={{marginBottom:0}}>
           <strong>Preview sandbox only — not saved to server</strong>
           <span>Custom header subtitles, logos, contact lines, and per-field receipt toggles require a future backend contract extension and reset when leaving this page.</span>
          </div>
          <Input label="Preview subtitle / branch tagline (preview only)" value={sandboxSubtitle} set={setSandboxSubtitle} placeholder="e.g. Fresh Roast · Specialty Coffee"/>
          <label className={'verify-checkbox-card'+(sandboxShowSplit?' checked':'')}>
           <input type="checkbox" checked={sandboxShowSplit} onChange={e=>setSandboxShowSplit(e.target.checked)}/>
           <span>Show tender breakdown lines on customer sample preview</span>
          </label>
         </div>
        </details>
       </div>

       <div className="form-stack" style={{marginTop:0,alignItems:'center'}}>
        <div className="panel-head" style={{width:'100%',marginBottom:0,gap:'8px',flexWrap:'wrap'}}>
         <strong>Live {widthDraft}mm sample preview</strong>
         <div className="action-row">
          <div className="segmented-switch" role="group" aria-label="Preview roll width" style={{width:'auto'}}>
           <button type="button" aria-pressed={widthDraft==='58'} className={widthDraft==='58'?'active':''} onClick={()=>setWidthDraft('58')}>58mm</button>
           <button type="button" aria-pressed={widthDraft==='80'} className={widthDraft==='80'?'active':''} onClick={()=>setWidthDraft('80')}>80mm</button>
          </div>
          <button
           type="button"
           className="secondary compact-btn"
           onClick={()=>{
           const branchTitle=c.branchName||'Café Branch';
           const html=previewTemplate==='customer'
            ? buildCustomerReceiptInnerHtml({
               mode:'receipt',
               widthMm:widthDraft,
               branchName:branchTitle,
               receiptRef:'RCP-000142',
               orderRef:'A4F812',
               orderState:'Paid',
               lines:[
                {description:'Spanish Latte (12oz)',quantity:2,unitCentavos:16500,lineTotalCentavos:33000},
                {description:'Butter Croissant',quantity:1,unitCentavos:11000,lineTotalCentavos:11000},
               ],
               totalCentavos:44000,
               paidCentavos:44000,
               tenders:sandboxShowSplit?[
                {label:'GCash',reference:'GCASH-99812',amountCentavos:20000},
                {label:'Cash',amountCentavos:24000},
               ]:[{label:'Cash',amountCentavos:44000}],
               totalReceivedCentavos:50000,
               changeCentavos:6000,
               footerNote:activeFooterDisplay,
               isSample:true,
              })
            : buildShiftCloseInnerHtml({
               widthMm:widthDraft,
               branchName:branchTitle,
               closingReference:'SC-000019',
               businessDate:'Sample Preview',
               cashierName:'Sample Cashier',
               registerLabel:'Front Counter',
               openedAt:'07:00 AM',
               closedAt:'04:00 PM',
               openingFloatCentavos:200000,
               grossSalesCentavos:1027000,
               refundsCentavos:0,
               netSalesCentavos:1027000,
               tenderBreakdown:[
                {label:'Cash',count:28,netCentavos:645000},
                {label:'Electronic',count:14,netCentavos:382000},
               ],
               voidedPaidCount:0,
               unpaidVoidCount:0,
               cashInCentavos:0,
               cashOutCentavos:0,
               cashDropCentavos:0,
               cashExpensesCentavos:0,
               expectedClosingCashCentavos:845000,
               actualCountedCashCentavos:845000,
               signedVarianceCentavos:0,
               reconciliationStatus:'Balanced',
               closeReason:'Sample balanced closing',
               footerNote:activeFooterDisplay,
               isSample:true,
              });
           printIsolatedReceiptDocument(html,widthDraft,`Sample-${previewTemplate}-Receipt (${widthDraft}mm)`);
          }}
         >
          Print / Save PDF
         </button>
         </div>
        </div>
        <div className={`receipt-paper w${widthDraft}`} aria-label="Sample receipt preview">
         <header className="rp-header">
          <strong>{(c.branchName||'Café Branch').toUpperCase()}</strong>
          {sandboxSubtitle.trim()&&<span>{sandboxSubtitle.trim()}</span>}
          <span>INTERNAL NON-FISCAL ACKNOWLEDGMENT</span>
          {previewTemplate==='customer'?(
           <>
            <span>Receipt Ref: <strong>RCP-000142</strong> (Sample)</span>
            <span>Order #A4F812 · Paid</span>
           </>
          ):(
           <>
            <span>Shift Summary: <strong>SC-000019</strong> (Sample)</span>
            <span>Register: Front Counter · Closed (Balanced)</span>
           </>
          )}
          <span className="muted">Sample Preview · {widthDraft}mm ({widthDraft==='58'?'32':'48'} chars/line)</span>
         </header>
         <hr/>
         {previewTemplate==='customer'?(
          <>
           <table className="rp-lines" aria-label="Sample receipt items">
            <tbody>
             <tr><td><strong>Spanish Latte (12oz)</strong><br/><small>2 × ₱165.00</small></td><td className="mono-num">₱330.00</td></tr>
             <tr><td><strong>Butter Croissant</strong><br/><small>1 × ₱110.00</small></td><td className="mono-num">₱110.00</td></tr>
            </tbody>
           </table>
           <hr/>
           <div className="rp-totals">
            <div><strong>TOTAL</strong><strong className="mono-num">₱440.00</strong></div>
            {sandboxShowSplit&&(
             <>
              <div><span>GCASH (GCASH-99812)</span><span className="mono-num">₱200.00</span></div>
              <div><span>Cash Tender</span><span className="mono-num">₱300.00</span></div>
             </>
            )}
            <div><span>Amount Received</span><span className="mono-num">₱500.00</span></div>
            <div><strong>Change Due</strong><strong className="mono-num">₱60.00</strong></div>
           </div>
          </>
         ):(
          <>
           <div className="rp-totals">
            <div><span>Opening Float</span><span className="mono-num">₱2,000.00</span></div>
            <div><span>Cash Sales</span><span className="mono-num">₱6,450.00</span></div>
            <div><span>Electronic Sales</span><span className="mono-num">₱3,820.00</span></div>
            <div><span>Expected Cash</span><span className="mono-num">₱8,450.00</span></div>
            <div><span>Counted Cash</span><span className="mono-num">₱8,450.00</span></div>
            <div><strong>Variance</strong><strong className="mono-num">₱0.00 (Balanced)</strong></div>
           </div>
           <hr/>
           <div className="rp-meta">
            <div><span>Cashier Sign-Off: __________________</span></div>
            <div><span>Manager Review: __________________</span></div>
           </div>
          </>
         )}
         <hr/>
         <footer className="rp-footer">
          <p>{activeFooterDisplay}</p>
          <p className="muted">Non-fiscal preview · Not a BIR official receipt</p>
         </footer>
        </div>
       </div>
      </div>
     </Panel>

     {qualification&&footerRows.length>0&&(
      <Panel title="Receipt footer revision history">
       <Table
        rows={footerRows.map(r=>({...r,valText:formatPolicyJson(r.valueJson),revCode:shortCode(r.revisionId)}))}
        cols={[['revCode','Revision'],['valText','Footer text'],['reason','Change reason'],['createdAt','Updated']]}
       />
      </Panel>
     )}
    </div>
   )}

   {activeDest==='printers'&&(
    <ShiftCloseThermalPanel
     branch={c.branch}
     effective={c.effective}
     view="all"
     footerNote={savedFooter}
     registers={registers.data}
     rev={c.rev}
     last={c.last}
     busy={c.busy}
     run={c.run}
     onError={c.onError}
    />
   )}

   {activeDest==='policies'&&(
    <div className="thermal-stack">
     <InlineGuide
      title="How branch policies work"
      steps={[
       'Operational policies control day-to-day reminders like kitchen prep warnings, dining tables, and stock expiry alerts.',
       'Cash & shift policies control each register’s required opening float and how cash is turned over at shift close.',
       'Governance policies below control discount limits, shift variance thresholds, stock tolerances, and credit caps.',
      ]}
      nextLinks={[
       {label:'Manage registers & pairing',href:'#/devices/registers'},
       {label:'Cashier expense categories',href:'#/owner/expenses'},
      ]}
     />
     <Panel title="Branch operational policies" subtitle="Manage kitchen prep warnings, inventory expiry windows, dining draft rules, and default booking deposits.">
     <Freshness q={policies}/>
     {!qualification?(
      <EmptyState title="Policies require operational mode" message="Branch policies are active in qualification and operational workspaces."/>
     ):(
      <div className="form-stack">
       <div className="panel" style={{padding:'16px',margin:0}}>
        <div className="action-row" style={{justifyContent:'space-between',alignItems:'center',marginBottom:'10px'}}>
         <div>
          <h3 style={{margin:0}}>Configure operational policy</h3>
          <small className="muted">Changes supersede previous revisions with full manager attribution.</small>
         </div>
         <button type="button" className="secondary compact-btn" onClick={()=>selectDest('receipts')}>Edit receipt footer →</button>
        </div>
        <div className="form-stack">
         <label>Operational policy
          <select value={policyKey} onChange={e=>{
           const k=e.target.value;setPolicyKey(k);
           const existing=opPolicies.find(r=>r.policyKey===k);
           const parsed=parsePolicyValue(existing?.effectiveValueJson);
           setPolicyVal(existing?parsed.raw:(k==='require_table_for_dine_in_draft'?'true':'15'));
           setPolicyEnabled(parsed.boolVal);
          }}>
           {OPERATIONAL_POLICIES.map(p=><option key={p.key} value={p.key}>{p.label}</option>)}
          </select>
         </label>
         <p className="muted" style={{margin:0}}>{currentPolicyDef.description}</p>
         {currentPolicyDef.kind==='bool'?(
          <label className={'verify-checkbox-card'+(policyEnabled?' checked':'')}>
           <input type="checkbox" checked={policyEnabled} onChange={e=>{setPolicyEnabled(e.target.checked);setPolicyVal(String(e.target.checked));}}/>
           <span>Require dine-in table label before parking a draft</span>
          </label>
         ):(
          <Input label={`Value (${currentPolicyDef.unit})`} value={policyVal} set={setPolicyVal} inputMode="numeric"/>
         )}
         <Input label="Change reason" value={policyReason} set={setPolicyReason}/>
         <Btn className="primary" disabled={c.busy||!canEditPolicies||currentPolicyRow?.centrallyLocked===true||!policyReason.trim()||(currentPolicyDef.kind==='number'&&!policyVal.trim())} onClick={()=>{
          const encoded=currentPolicyDef.kind==='bool'?JSON.stringify(policyEnabled):JSON.stringify(Number(policyVal.trim()));
          c.run(()=>erp('branch-policy',{
           revisionId:uid(),
           expectedRevisionId:typeof currentPolicyRow?.revisionId==='string'?id(currentPolicyRow.revisionId):null,
           policyKey,
           valueJson:encoded,
           reason:policyReason.trim(),
          }),{title:'Operational policy saved'});
         }}>Save policy revision</Btn>
        </div>
       </div>

       {policies.data?(
        opPolicies.length>0?(
         <Table
          rows={opPolicies.map(r=>({
           ...r,
           policyLabel:str(r.label)||OPERATIONAL_POLICIES.find(p=>p.key===r.policyKey)?.label||humanActionName(r.policyKey),
           displayValue:formatPolicyJson(r.effectiveValueJson),
           inheritedLabel:r.inherited===true?'Inherited':'Branch override',
           lockLabel:r.centrallyLocked===true?'Locked':'Editable',
          }))}
          cols={[['policyLabel','Policy'],['displayValue','Current value'],['inheritedLabel','Source'],['lockLabel','Governance']]}
         />
        ):<EmptyState title="No custom operational policies set yet" message="Branch defaults remain active until an override revision is saved above."/>
       ):<Loading q={policies}/>}
       {stockAdjPolicies.allowed&&stockAdjPolicies.data&&stockAdjPolicies.data.length>0&&(
        <>
         <h3>Inventory self-adjustment thresholds</h3>
         <Table
          rows={stockAdjPolicies.data.map(r=>({...r,statusLabel:r.enabled===true?'Active':'Disabled'}))}
          cols={[['maxSelfAdjustQty','Self-adjust qty'],['maxSelfAdjustCentavos','Self-adjust value',true],['investigationQty','Investigation qty'],['investigationCentavos','Investigation value',true],['statusLabel','Status'],['reason','Policy reason']]}
         />
        </>
       )}
       {creditPrepPolicies.allowed&&creditPrepPolicies.data&&creditPrepPolicies.data.length>0&&(
        <>
         <h3>Credit-prep order limits</h3>
         <Table
          rows={creditPrepPolicies.data.map(r=>({...r,statusLabel:r.enabled===true?'Active':'Disabled'}))}
          cols={[['maxOrderCreditCentavos','Max credit per order',true],['statusLabel','Status'],['reason','Policy reason']]}
         />
        </>
       )}
      </div>
     )}
    </Panel>

     {qualification&&c.grant('sales','approve-cash-operation')&&(
      <Panel title="Cash & shift policies" subtitle="Configure each register’s required opening float and closing cash handover rules.">
       <Freshness q={openingRegisters}/>
       <Freshness q={openingFloatPolicies}/>
       <Freshness q={closingDispPolicies}/>
       <div className="operational-grid">
        <div className="form-stack">
         <h3>Opening cash float</h3>
         <Pick
          label="Register (opening float)"
          rows={(openingRegisters.data??[]).filter(r=>r.enabled===true)}
          field="drawerId"
          display={registerName}
          value={floatDrawer}
          set={v=>{
           setFloatDrawer(v);
           const prior=openingFloatPolicies.data?.find(x=>x.drawerId===v);
           setFloatExpectedRev(typeof prior?.revisionId==='string'?prior.revisionId:null);
           setFloatMode(str(prior?.fundingMode??'FixedFloat'));
           setFloatAmount(typeof prior?.amountCentavos==='number'?(prior.amountCentavos/100).toFixed(2):'2000.00');
           setFloatExtra(prior?.allowAdditionalFunding===true);
           setFloatEnabled(prior?prior.enabled===true:true);
          }}
         />
         {floatStale&&<div className="notice" role="alert"><strong>Policy changed on server</strong><span>Another manager updated this register’s opening float while you were editing. Re-select the register above to review current values before saving.</span></div>}
         <label>Opening funding mode
          <select value={floatMode} onChange={e=>setFloatMode(e.target.value)}>
           <option value="FixedFloat">Fixed float</option>
           <option value="PriorShiftTransfer">Prior shift transfer</option>
           <option value="Hybrid">Fixed float or prior transfer</option>
          </select>
         </label>
         <Input label="Fixed opening float (PHP)" value={floatAmount} set={setFloatAmount} inputMode="decimal"/>
         <label className="check-card compact"><input type="checkbox" checked={floatExtra} onChange={e=>setFloatExtra(e.target.checked)}/><span>Allow approved mid-shift top-up</span></label>
         <label className="check-card compact"><input type="checkbox" checked={floatEnabled} onChange={e=>setFloatEnabled(e.target.checked)}/><span>Policy enabled</span></label>
         <Input label="Opening float note" value={floatReason} set={setFloatReason}/>
         <Btn
          disabled={c.busy||!floatReadReady||floatStale||!floatDrawer||!floatAmount.trim()||!floatReason.trim()}
          onClick={()=>{
           void c.run(()=>erp('opening-float-policy',{
            revisionId:uid(),
            drawerId:id(floatDrawer),
            expectedRevisionId:floatExpectedRev,
            amountCentavos:cents(floatAmount.trim()),
            fundingMode:floatMode,
            allowAdditionalFunding:floatExtra,
            enabled:floatEnabled,
            reason:bounded(floatReason,160),
           }),{title:'Opening cash float policy saved',onSuccess:()=>{setFloatDrawer('');setFloatExpectedRev(null);}});
          }}
         >
          Save opening float policy
         </Btn>
        </div>

        <div className="form-stack">
         <h3>Closing cash handover</h3>
         <Pick
          label="Register (closing rule)"
          rows={(openingRegisters.data??[]).filter(r=>r.enabled===true)}
          field="drawerId"
          display={registerName}
          value={closeDrawer}
          set={v=>{
           setCloseDrawer(v);
           const prior=closingDispPolicies.data?.find(x=>x.drawerId===v);
           setCloseExpectedRev(typeof prior?.revisionId==='string'?prior.revisionId:null);
           setCloseMode(str(prior?.mode??'FullTurnover'));
           setCloseRetained(typeof prior?.retainedFloatCentavos==='number'?(prior.retainedFloatCentavos/100).toFixed(2):'0.00');
           setCloseEnabled(prior?prior.enabled===true:true);
          }}
         />
         {closeStale&&<div className="notice" role="alert"><strong>Policy changed on server</strong><span>Another manager updated this register’s closing policy while you were editing. Re-select the register above to review current values before saving.</span></div>}
         <label>Closing cash mode
          <select value={closeMode} onChange={e=>setCloseMode(e.target.value)}>
           <option value="FullTurnover">Full turnover (empty drawer)</option>
           <option value="RetainedFloat">Retained float (keep float for next shift)</option>
           <option value="NextShiftTransfer">Verified next-shift handover</option>
           <option value="TreasuryDeposit">Treasury / bank deposit</option>
          </select>
         </label>
         {closeMode==='RetainedFloat'&&<Input label="Retained float (PHP)" value={closeRetained} set={setCloseRetained} inputMode="decimal"/>}
         <label className="check-card compact"><input type="checkbox" checked={closeEnabled} onChange={e=>setCloseEnabled(e.target.checked)}/><span>Policy enabled</span></label>
         <Input label="Closing policy note" value={closeReason} set={setCloseReason}/>
         <Btn
          disabled={c.busy||!closeReadReady||closeStale||!closeDrawer||!closeReason.trim()||(closeMode==='RetainedFloat'&&!closeRetained.trim())}
          onClick={()=>{
           void c.run(()=>erp('closing-disposition-policy',{
            revisionId:uid(),
            drawerId:id(closeDrawer),
            expectedRevisionId:closeExpectedRev,
            mode:closeMode,
            retainedFloatCentavos:closeMode==='RetainedFloat'?cents(closeRetained.trim()):0,
            enabled:closeEnabled,
            reason:bounded(closeReason,160),
           }),{title:'Closing cash policy saved',onSuccess:()=>{setCloseDrawer('');setCloseExpectedRev(null);}});
          }}
         >
          Save closing cash policy
         </Btn>
        </div>
       </div>
       {((openingFloatPolicies.data?.length??0)>0||(closingDispPolicies.data?.length??0)>0)&&(
        <div className="operational-grid" style={{marginTop:'12px'}}>
         {(openingFloatPolicies.data?.length??0)>0&&(
          <div>
           <h3>Active opening float policies</h3>
           <Table
            rows={(openingFloatPolicies.data??[]).map(r=>({...r,reg:registerName((openingRegisters.data??[]).find(x=>x.drawerId===r.drawerId)??{drawerId:r.drawerId}),modeLabel:OPENING_MODE_LABELS[str(r.fundingMode)]??humanActionName(r.fundingMode)}))}
            cols={[['reg','Register'],['modeLabel','Mode'],['amountCentavos','Float',true],['enabled','Active']]}
           />
          </div>
         )}
         {(closingDispPolicies.data?.length??0)>0&&(
          <div>
           <h3>Active closing cash policies</h3>
           <Table
            rows={(closingDispPolicies.data??[]).map(r=>({...r,reg:registerName((openingRegisters.data??[]).find(x=>x.drawerId===r.drawerId)??{drawerId:r.drawerId}),modeLabel:CLOSING_MODE_LABELS[str(r.mode)]??humanActionName(r.mode)}))}
            cols={[['reg','Register'],['modeLabel','Mode'],['retainedFloatCentavos','Retained',true],['enabled','Active']]}
           />
          </div>
         )}
        </div>
       )}
      </Panel>
     )}
     <GovernanceEditors {...c}/>
    </div>
   )}
  </div>
 );
}
