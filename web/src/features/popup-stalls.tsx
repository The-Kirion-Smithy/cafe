import {useEffect,useMemo,useState} from 'react';
import {cents,erp,id,money,quantity,uid,version,type Row} from '../qualification-api';
import {Dialog} from '../ui/Dialog';
import {InlineGuide} from '../ui/GuideDrawer';
import {humanStatus} from '../ui/Humanize';
import {Btn,EmptyState,Freshness,Input,Loading,MoreRecords,Panel,Pick,StatStrip,Table,bounded,businessDate,rowId,stockAmount,stockCells,str,useErpPages,useRead,baseUnit,type Context} from '../qualification-shared';

const manilaToday=()=>new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(new Date());

const LOAD_REASON_PRESETS=['Initial stall load-out','Mid-event runner restock','Morning market prep'];
const RETURN_REASON_PRESETS=['End-of-event teardown','Evening stall pack-up','Event closed — leftover return'];

export function PopUpStallsPanel(c:Context){
 const hasStockRead=c.grant('erp','stock_read');
 const stalls=useRead<Row[]>(c,'erp','popup-stalls?limit=50&offset=0',hasStockRead?'stock_read':'shift.read',true,hasStockRead?'erp':'sales');
 const items=useErpPages(c,'items','stock_read',rowId('itemId'));
 const locations=useErpPages(c,'locations','stock_read',rowId('locationId'));
 const stock=useErpPages(c,'stock','stock_read',r=>id(r.locationId)+'/'+id(r.itemId),true);
 const catalog=useErpPages(c,'catalog','catalog_read',rowId('variantId'));

 const [selectedStallId,setSelectedStallId]=useState('');
 const hasSummaryAccess=hasStockRead||c.grant('sales','report.read');
 const summary=useRead<Row>(c,'erp',selectedStallId&&hasSummaryAccess?`popup-stalls/${encodeURIComponent(selectedStallId)}/summary`:'',hasStockRead?'stock_read':'report.read',true,hasStockRead?'erp':'sales');

 const [drawer,setDrawer]=useState<''|'create'|'edit'|'load'|'return'|'close'>('');
 const [name,setName]=useState('');
 const [venue,setVenue]=useState('');
 const [startsOn,setStartsOn]=useState(manilaToday);
 const [endsOn,setEndsOn]=useState(manilaToday);
 const [fulfillmentStyle,setFulfillmentStyle]=useState<'DirectCounter'|'KitchenBoard'>('DirectCounter');
 const [openingFloat,setOpeningFloat]=useState('1500.00');
 const [notes,setNotes]=useState('');
 const [useCuratedMenu,setUseCuratedMenu]=useState(false);
 const [pickedVariants,setPickedVariants]=useState<string[]>([]);

 const [sourceLocId,setSourceLocId]=useState('');
 const [loadDay,setLoadDay]=useState(manilaToday);
 const [loadReason,setLoadReason]=useState('Initial stall load-out');
 const [loadSearch,setLoadSearch]=useState('');
 const [loadQtys,setLoadQtys]=useState<Record<string,string>>({});
 const [loadErr,setLoadErr]=useState('');

 const [destLocId,setDestLocId]=useState('');
 const [returnDay,setReturnDay]=useState(manilaToday);
 const [returnReason,setReturnReason]=useState('End-of-event teardown');
 const [returnQtys,setReturnQtys]=useState<Record<string,string>>({});
 const [wasteQtys,setWasteQtys]=useState<Record<string,string>>({});
 const [returnErr,setReturnErr]=useState('');

 const [closeReason,setCloseReason]=useState('Event concluded and stock reconciled');

 const stallRows=stalls.data??[];
 const activeStall=useMemo(()=>stallRows.find(r=>str(r.stallId)===selectedStallId)??null,[stallRows,selectedStallId]);
 const mainLocations=useMemo(
  ()=>(locations.data??[]).filter(l=>l.active===true&&str(l.locationKind)!=='popup_stall'),
  [locations.data],
 );
 const enabledCatalog=useMemo(()=>(catalog.data??[]).filter(v=>v.enabled===true),[catalog.data]);
 const itemMap=useMemo(()=>new Map((items.data??[]).map(x=>[str(x.itemId),x])),[items.data]);
 const itemName=(itemId:unknown)=>str(itemMap.get(str(itemId))?.name??itemId);

 useEffect(()=>{
  if(!selectedStallId&&stallRows.length>0){
   const preferred=stallRows.find(s=>s.status==='Active')??stallRows[0];
   if(preferred)setSelectedStallId(str(preferred.stallId));
  }
 },[stallRows,selectedStallId]);

 useEffect(()=>{
  if(!sourceLocId&&mainLocations.length>0)setSourceLocId(str(mainLocations[0].locationId));
  if(!destLocId&&mainLocations.length>0)setDestLocId(str(mainLocations[0].locationId));
 },[mainLocations,sourceLocId,destLocId]);

 const summaryData=summary.data;
 const summaryStall=(summaryData?.stall as Row|undefined)??activeStall;
 const stallBalances=Array.isArray(summaryData?.stockBalances)?summaryData.stockBalances as Row[]:[];
 const nonZeroStallBalances=stallBalances.filter(b=>typeof b.onHand==='number'&&b.onHand>0);
 const stallTransfers=Array.isArray(summaryData?.transfers)?summaryData.transfers as Row[]:[];

 const stallBalanceByItem=useMemo(()=>new Map(stallBalances.map(b=>[str(b.itemId),b])),[stallBalances]);
 const sourceStocks=useMemo(()=>{
  const q=loadSearch.trim().toLowerCase();
  return (stock.data??[])
   .filter(s=>str(s.locationId)===sourceLocId&&typeof s.available==='number'&&s.available>0)
   .map(s=>{
    const itemId=str(s.itemId);
    const meta=itemMap.get(itemId);
    return{
     ...s,
     itemId,
     available:typeof s.available==='number'?s.available:0,
     itemName:str(meta?.name??itemId),
     itemBrand:typeof meta?.brand==='string'?meta.brand:'',
     itemCategory:typeof meta?.category==='string'?meta.category:'',
     baseUnit:str(meta?.baseUnit??'each'),
     stallOnHand:typeof stallBalanceByItem.get(itemId)?.onHand==='number'?Number(stallBalanceByItem.get(itemId)!.onHand):0,
    };
   })
   .filter(s=>!q||`${s.itemName} ${s.itemBrand} ${s.itemCategory}`.toLowerCase().includes(q))
   .sort((a,b)=>a.itemName.localeCompare(b.itemName));
 },[stock.data,sourceLocId,itemMap,stallBalanceByItem,loadSearch]);

 function openCreate(){
  setName('');setVenue('');setStartsOn(manilaToday());setEndsOn(manilaToday());
  setFulfillmentStyle('DirectCounter');setOpeningFloat('1500.00');setNotes('');
  setUseCuratedMenu(false);setPickedVariants([]);
  setDrawer('create');
 }

 function openEdit(st:Row){
  setName(str(st.name));
  setVenue(str(st.venue));
  setStartsOn(str(st.startsOn)||manilaToday());
  setEndsOn(str(st.endsOn)||manilaToday());
  setFulfillmentStyle(str(st.fulfillmentStyle)==='KitchenBoard'?'KitchenBoard':'DirectCounter');
  setNotes(str(st.notes));
  const mv=Array.isArray(st.menuVariantIds)?(st.menuVariantIds as string[]):[];
  setUseCuratedMenu(mv.length>0);
  setPickedVariants(mv);
  setDrawer('edit');
 }

 function openLoad(){
  setLoadQtys({});setLoadErr('');setLoadSearch('');setLoadDay(manilaToday());
  setLoadReason(stallTransfers.some(t=>t.direction==='load')?'Mid-event runner restock':'Initial stall load-out');
  if(!sourceLocId&&mainLocations[0])setSourceLocId(str(mainLocations[0].locationId));
  setDrawer('load');
 }

 function openReturn(){
  const nextRet:Record<string,string>={};
  const nextWst:Record<string,string>={};
  for(const b of nonZeroStallBalances){
   nextRet[str(b.itemId)]=String(b.onHand);
   nextWst[str(b.itemId)]='0';
  }
  setReturnQtys(nextRet);setWasteQtys(nextWst);setReturnErr('');setReturnDay(manilaToday());setReturnReason('End-of-event teardown');
  if(!destLocId&&mainLocations[0])setDestLocId(str(mainLocations[0].locationId));
  setDrawer('return');
 }

 function toggleVariant(vid:string){
  setPickedVariants(prev=>prev.includes(vid)?prev.filter(x=>x!==vid):[...prev,vid]);
 }

 function submitCreate(){
  const stallId=uid(),locationId=uid(),drawerId=uid(),terminalId=uid();
  void c.run(
   ()=>erp('popup-stall-create',{
    stallId,locationId,drawerId,terminalId,
    name:bounded(name,120),
    venue:venue.trim().slice(0,160),
    startsOn:businessDate(startsOn),
    endsOn:businessDate(endsOn),
    fulfillmentStyle,
    openingFloatCentavos:cents(openingFloat.trim()||'0'),
    menuVariantIds:useCuratedMenu&&pickedVariants.length>0?pickedVariants:null,
    notes:notes.trim().slice(0,500),
   }),
   {
    title:`Pop-up stall created — ${name.trim()}`,
    critical:true,
    confirmTitle:`Create pop-up stall "${name.trim()}"?`,
    confirmBody:`Provisions dedicated sub-inventory "Pop-Up · ${name.trim()}", a Pop-Up Mode cash register (${money(cents(openingFloat.trim()||'0'))} float), and ${fulfillmentStyle==='DirectCounter'?'Solo Pop-Up Bar 1-tap handoff':'2-Person Kitchen Board'} workflow.`,
    confirmLabel:'Create pop-up stall',
    onSuccess:()=>{setSelectedStallId(stallId);setDrawer('');},
   },
  );
 }

 function submitEdit(){
  if(!summaryStall)return;
  void c.run(
   ()=>erp('popup-stall-update',{
    stallId:id(summaryStall.stallId),
    expectedVersion:version(summaryStall.version),
    name:bounded(name,120),
    venue:venue.trim().slice(0,160),
    startsOn:businessDate(startsOn),
    endsOn:businessDate(endsOn),
    fulfillmentStyle,
    menuVariantIds:useCuratedMenu&&pickedVariants.length>0?pickedVariants:null,
    notes:notes.trim().slice(0,500),
   }),
   {title:`Pop-up stall updated — ${name.trim()}`,onSuccess:()=>setDrawer('')},
  );
 }

 function submitLoad(){
  if(!summaryStall)return;
  setLoadErr('');
  try{
   if(!sourceLocId)throw Error('Select the main store location to draw stock from.');
   const lines:{itemId:string;quantity:number}[]=[];
   for(const s of sourceStocks){
    const raw=(loadQtys[str(s.itemId)]??'').trim();
    if(!raw||/^0(?:\.0+)?$/.test(raw))continue;
    const qty=quantity(raw);
    if(typeof s.available==='number'&&qty>s.available)throw Error(`${s.itemName}: cannot load more than available main stock (${s.available} ${s.baseUnit}).`);
    lines.push({itemId:id(s.itemId),quantity:qty});
   }
   if(lines.length===0)throw Error('Enter a quantity for at least one ingredient, cup, or retail item.');
   const srcName=str(mainLocations.find(l=>str(l.locationId)===sourceLocId)?.name??'Main Inventory');
   void c.run(
    ()=>erp('popup-stall-load-stock',{
     transferId:uid(),
     stallId:id(summaryStall.stallId),
     sourceLocationId:id(sourceLocId),
     businessDate:businessDate(loadDay),
     lines,
     reason:bounded(loadReason,500),
    }),
    {
     title:`Loaded ${lines.length} item${lines.length===1?'':'s'} into ${str(summaryStall.name)}`,
     critical:true,
     confirmTitle:`Transfer ${lines.length} item${lines.length===1?'':'s'} from ${srcName} to ${str(summaryStall.name)}?`,
     confirmBody:'Immediately deducts the entered quantities from Main Inventory and credits the Pop-Up Stall sub-inventory at exact weighted average cost.',
     confirmLabel:'Transfer to stall',
     onSuccess:()=>{setLoadQtys({});setDrawer('');},
    },
   );
  }catch(e){
   setLoadErr(e instanceof Error?e.message:'Check entered quantities.');
  }
 }

 function submitReturn(){
  if(!summaryStall)return;
  setReturnErr('');
  try{
   if(!destLocId)throw Error('Select the main store location to receive returned stock.');
   const lines:{itemId:string;returnQuantity:number;wasteQuantity:number}[]=[];
   for(const b of nonZeroStallBalances){
    const iid=str(b.itemId);
    const rRaw=(returnQtys[iid]??'0').trim()||'0';
    const wRaw=(wasteQtys[iid]??'0').trim()||'0';
    const rQty=/^0(?:\.0+)?$/.test(rRaw)?0:quantity(rRaw);
    const wQty=/^0(?:\.0+)?$/.test(wRaw)?0:quantity(wRaw);
    if(rQty===0&&wQty===0)continue;
    if(typeof b.available==='number'&&rQty+wQty>b.available+1e-9)throw Error(`${itemName(iid)}: return + waste exceeds remaining stall stock (${b.available}).`);
    lines.push({itemId:id(iid),returnQuantity:rQty,wasteQuantity:wQty});
   }
   if(lines.length===0)throw Error('Enter at least one return or waste quantity.');
   const dstName=str(mainLocations.find(l=>str(l.locationId)===destLocId)?.name??'Main Inventory');
   void c.run(
    ()=>erp('popup-stall-return-stock',{
     transferId:uid(),
     stallId:id(summaryStall.stallId),
     destinationLocationId:id(destLocId),
     businessDate:businessDate(returnDay),
     lines,
     reason:bounded(returnReason,500),
    }),
    {
     title:`Reconciled ${lines.length} stall stock item${lines.length===1?'':'s'}`,
     critical:true,
     confirmTitle:`Return leftovers to ${dstName} and post waste?`,
     confirmBody:'Transfers unopened leftover quantities back into Main Inventory and books any spoilage/waste quantities to Pop-Up Event P&L.',
     confirmLabel:'Post stall return & waste',
     onSuccess:()=>setDrawer(''),
    },
   );
  }catch(e){
   setReturnErr(e instanceof Error?e.message:'Check entered return and waste quantities.');
  }
 }

 function submitCloseStall(){
  if(!summaryStall)return;
  void c.run(
   ()=>erp('popup-stall-close',{
    stallId:id(summaryStall.stallId),
    expectedVersion:version(summaryStall.version),
    reason:bounded(closeReason,500),
   }),
   {
    title:`Pop-up stall closed — ${str(summaryStall.name)}`,
    critical:true,
    confirmTitle:`Close pop-up stall "${str(summaryStall.name)}"?`,
    confirmBody:'Deactivates the stall register and sub-inventory location while preserving full event sales, stock transfers, and P&L history.',
    confirmLabel:'Close stall',
    confirmTone:'danger',
    onSuccess:()=>setDrawer(''),
   },
  );
 }

 if(!stalls.allowed){
  return <Panel title="Pop-Up Stalls"><p className="muted">Stock read or shift access is required to view pop-up stalls.</p></Panel>;
 }

 const canManageSetup=c.grant('erp','stock_setup')&&c.grant('sales','register.manage')&&c.grant('sales','approve-cash-operation');
 const canManageEdit=c.grant('erp','stock_setup')&&c.grant('sales','register.manage');
 const canManageStock=c.grant('erp','stock_manage');
 const canCloseStall=c.grant('erp','stock_manage')&&c.grant('sales','register.manage');
 const canWriteOffWaste=c.grant('erp','approve_finance');

 return (
  <div className="thermal-stack">
   <InlineGuide
    title="How Pop-Up Stalls work (Store Mode vs Pop-Up Mode)"
    steps={[
     'Create a Pop-Up Stall: auto-creates a dedicated sub-inventory location, Pop-Up cash register, and curated stall menu without duplicating recipes.',
     'Load Stall Stock: pick items from Main Bar Pantry or Back Stockroom — quantities are immediately deducted from Main Inventory and credited to the Stall.',
     'Sell in Pop-Up Mode: open a shift on the Pop-Up register at Point of Sale. Availability and deductions pull strictly from Stall stock.',
     'Teardown & P&L: close the stall shift, return unopened leftovers back to Main Inventory (or write off opened waste), and review net Pop-Up profit.',
    ]}
    nextLinks={[
     {label:'Open Point of Sale',href:'#/pos/sell'},
     {label:'Main Stock Balances',href:'#/erp/balances'},
     {label:'Terminals & Pairing',href:'#/devices/registers'},
    ]}
   />

   <Panel
    title="Pop-Up Stalls & Mobile Nodes"
    subtitle="Isolated sub-inventory stalls for weekend markets, bazaars, pop-ups, and events."
    action={canManageSetup&&<Btn disabled={c.busy} onClick={openCreate}>+ New pop-up stall</Btn>}
   >
    <Freshness q={stalls}/>
    {stalls.data?(
     stallRows.length>0?(
      <Table
       rows={stallRows.map(r=>({
        ...r,
        dates:`${str(r.startsOn)} → ${str(r.endsOn)}`,
        fulfillLabel:r.fulfillmentStyle==='DirectCounter'?'Solo Pop-Up Bar':'2-Person Kitchen Board',
        shiftSummary:`${str(r.openShiftCount)} open · ${str(r.closedShiftCount)} closed`,
        statusLabel:humanStatus(r.status),
       }))}
       cols={[
        ['name','Stall'],
        ['venue','Venue'],
        ['dates','Event dates'],
        ['fulfillLabel','Service mode'],
        ['stockedItemCount','Stocked SKUs'],
        ['stockValueCentavos','Stall stock value',true],
        ['shiftSummary','Shifts'],
        ['statusLabel','Status'],
       ]}
       rowState={r=>r.status==='Active'?'active':'inactive'}
       action={r=>(
        <div className="action-row">
         <button type="button" className={selectedStallId===str(r.stallId)?'primary compact-btn':'secondary compact-btn'} onClick={()=>setSelectedStallId(str(r.stallId))}>
          {selectedStallId===str(r.stallId)?'Selected':'Manage'}
         </button>
        </div>
       )}
      />
     ):(
      <EmptyState
       title="No pop-up stalls created yet"
       message="Create your first pop-up stall to allocate sub-inventory from your main café and sell in Pop-Up Mode at Point of Sale."
       action={canManageSetup?<Btn disabled={c.busy} onClick={openCreate}>+ New pop-up stall</Btn>:undefined}
      />
     )
    ):<Loading q={stalls}/>}
   </Panel>

   {summaryStall&&(
    <Panel
     title={`Pop-Up Node · ${str(summaryStall.name)}`}
     subtitle={`${str(summaryStall.venue)||'Event stall'} · Sub-inventory: ${str(summaryStall.locationName)} · Register: ${str(summaryStall.registerLabel)} (${summaryStall.fulfillmentStyle==='DirectCounter'?'Solo Pop-Up Bar — 1-tap serve':'2-Person Kitchen Board'})`}
     action={
      <div className="action-row">
       {summaryStall.status==='Active'&&canManageStock&&(
        <Btn disabled={c.busy} onClick={openLoad}>+ Load stock from main</Btn>
       )}
       {summaryStall.status==='Active'&&canManageStock&&nonZeroStallBalances.length>0&&(
        <button type="button" className="secondary" disabled={c.busy||Number(summaryStall.openShiftCount)>0} title={Number(summaryStall.openShiftCount)>0?'Close open stall shifts before returning stock':undefined} onClick={openReturn}>
         Return leftovers / teardown
        </button>
       )}
       {summaryStall.status==='Active'&&canManageEdit&&(
        <button type="button" className="secondary" disabled={c.busy} onClick={()=>openEdit(summaryStall)}>Edit stall &amp; menu</button>
       )}
       {summaryStall.status==='Active'&&canCloseStall&&(
        <button type="button" className="secondary" disabled={c.busy||Number(summaryStall.openShiftCount)>0||nonZeroStallBalances.length>0} title={Number(summaryStall.openShiftCount)>0?'Close all stall shifts first':nonZeroStallBalances.length>0?'Return or write off remaining stall stock first':undefined} onClick={()=>setDrawer('close')}>
         Close stall
        </button>
       )}
      </div>
     }
    >
     <Freshness q={summary}/>
     {summaryData&&(
      <>
       <StatStrip
        items={[
         {label:'Stall gross sales',value:money(summaryData.grossSalesCentavos),hint:`${str(summaryData.orderCount)} orders · Cash ${money(summaryData.cashTenderCentavos)} · Digital ${money(summaryData.electronicTenderCentavos)}`},
         {label:'Stall COGS',value:money(summaryData.consumedCostCentavos),hint:'Consumed from stall stock'},
         {label:'Spoilage & waste',value:money(summaryData.spoilageWasteCentavos),tone:Number(summaryData.spoilageWasteCentavos)>0?'warning':'default',hint:'Teardown / stall waste'},
         {label:'Net pop-up profit',value:money(summaryData.netProfitCentavos),tone:Number(summaryData.netProfitCentavos)>=0?'success':'danger',hint:`Remaining stock value ${money(summaryStall.stockValueCentavos)}`},
        ]}
       />

       <div className="notice compact-notice" style={{marginTop:'12px'}}>
        <strong>How to sell from this stall on Point of Sale</strong>
        <span>
         Pair your stall tablet or browser in <a href="#/devices/registers">Terminals &amp; pairing</a> to register <strong>{str(summaryStall.registerLabel)}</strong>, then open a shift in <a href="#/pos">Point of Sale</a> to operate in <strong>Pop-Up Mode</strong>. All sales deduct exclusively from <strong>{str(summaryStall.locationName)}</strong>.
        </span>
       </div>

       <h3 style={{marginTop:'14px'}}>Stall sub-inventory balances ({stallBalances.length})</h3>
       {stallBalances.length>0?(
        <Table
         rows={stallBalances.map(b=>({...b,itemName:itemName(b.itemId)}))}
         displayCell={stockCells(items.data,['onHand','reserved','available'])}
         cols={[['itemName','Item'],['onHand','On hand'],['reserved','Reserved'],['available','Available'],['valueCentavos','Carrying value',true]]}
        />
       ):(
        <EmptyState
         title="No stock loaded into this pop-up stall yet"
         message="Click + Load stock from main above to deduct beans, milk, cups, or retail goods from Main Inventory into this stall."
         action={summaryStall.status==='Active'&&canManageStock?<Btn disabled={c.busy} onClick={openLoad}>+ Load stock from main</Btn>:undefined}
        />
       )}

       <h3 style={{marginTop:'16px'}}>Main ↔ Stall transfer history ({stallTransfers.length})</h3>
       {stallTransfers.length>0?(
        <Table
         rows={stallTransfers.map(t=>({
          ...t,
          dirLabel:t.direction==='load'?'Load-out (Main → Stall)':'Teardown (Stall → Main)',
         }))}
         cols={[
          ['dirLabel','Direction'],
          ['sourceLocationName','From'],
          ['destinationLocationName','To'],
          ['lineCount','Items'],
          ['transferCostCentavos','Transferred value',true],
          ['wasteCostCentavos','Waste value',true],
          ['businessDate','Date'],
          ['reason','Reason'],
         ]}
        />
       ):<p className="muted">No stock transfers recorded for this stall yet.</p>}
      </>
     )}
    </Panel>
   )}

   <Dialog open={drawer==='create'||drawer==='edit'} onClose={()=>setDrawer('')} title={drawer==='create'?'New Pop-Up Stall':'Edit Pop-Up Stall'} subtitle="Dedicated sub-inventory node + Pop-Up Mode POS register" variant="drawer-right" size="lg">
    <div className="form-stack" style={{marginTop:0}}>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <Input label="Stall / event name" value={name} set={setName} placeholder="e.g. BGC Weekend Market"/>
      <Input label="Venue / location note" value={venue} set={setVenue} placeholder="e.g. High Street Amphitheater"/>
     </div>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <Input label="Start date" type="date" value={startsOn} set={setStartsOn}/>
      <Input label="End date" type="date" value={endsOn} set={setEndsOn}/>
     </div>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <label>Stall service workflow
       <select aria-label="Stall service workflow" value={fulfillmentStyle} onChange={e=>setFulfillmentStyle(e.target.value as 'DirectCounter'|'KitchenBoard')}>
        <option value="DirectCounter">Solo Pop-Up Bar (1-tap serve on POS)</option>
        <option value="KitchenBoard">2-Person Stall (separate Kitchen Board tablet)</option>
       </select>
      </label>
      {drawer==='create'&&<Input label="Starting cash float (PHP)" value={openingFloat} set={setOpeningFloat} inputMode="decimal" placeholder="1500.00"/>}
     </div>
     <Input label="Prep notes (optional)" value={notes} set={setNotes} placeholder="e.g. Bring 2 coolers, generator, QR standee"/>

     <div style={{borderTop:'1px solid var(--border)',paddingTop:'10px'}}>
      <label style={{display:'flex',alignItems:'center',gap:'8px',fontWeight:600,cursor:'pointer'}}>
       <input type="checkbox" checked={useCuratedMenu} onChange={e=>setUseCuratedMenu(e.target.checked)}/>
       <span>Curate a specific pop-up menu subset (unchecked = offer all branch menu items)</span>
      </label>
      {useCuratedMenu&&(
       <div className="picker-list" style={{marginTop:'8px',maxHeight:'220px',overflowY:'auto'}}>
        {enabledCatalog.map(v=>{
         const vid=str(v.variantId);
         return (
          <label className="picker-row" key={vid}>
           <input type="checkbox" checked={pickedVariants.includes(vid)} onChange={()=>toggleVariant(vid)}/>
           <span><strong>{str(v.description)}</strong> · {money(v.unitCentavos)}</span>
          </label>
         );
        })}
        {enabledCatalog.length===0&&<p className="muted">No enabled menu products found.</p>}
       </div>
      )}
     </div>

     <div className="action-row">
      <Btn disabled={c.busy||!name.trim()||!startsOn||!endsOn||endsOn<startsOn||(useCuratedMenu&&pickedVariants.length===0)} onClick={drawer==='create'?submitCreate:submitEdit}>
       {drawer==='create'?'Create pop-up stall':'Save stall settings'}
      </Btn>
      <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
     </div>
    </div>
   </Dialog>

   <Dialog open={drawer==='load'} onClose={()=>setDrawer('')} title={`Load stock into ${str(summaryStall?.name)}`} subtitle="Every quantity entered here is immediately deducted from Main Inventory and added to the Pop-Up Stall." variant="drawer-right" size="lg">
    <div className="form-stack" style={{marginTop:0}}>
     <MoreRecords label="Main inventory stock" q={stock} busy={c.busy}/>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <Pick label="Draw from main location" rows={mainLocations} field="locationId" display={r=>str(r.name)} value={sourceLocId} set={v=>{setSourceLocId(v);setLoadQtys({});}}/>
      <Input label="Transfer business date" type="date" value={loadDay} set={setLoadDay}/>
     </div>
     <Input label="Find ingredient, cup, or retail item" value={loadSearch} set={setLoadSearch} placeholder="Search beans, milk, oat, cups, croissant…"/>
     <div>
      <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick reason:</small>
      <div className="action-row" style={{gap:'6px'}}>
       {LOAD_REASON_PRESETS.map(p=><button key={p} type="button" className="secondary compact-btn" onClick={()=>setLoadReason(p)}>{p}</button>)}
      </div>
     </div>
     <Input label="Transfer note" value={loadReason} set={setLoadReason}/>
     {loadErr&&<p role="alert" className="field-error">{loadErr}</p>}
     <div className="popup-stock-list">
      {sourceStocks.length>0?sourceStocks.map(s=>{
       const iid=str(s.itemId);
       const raw=loadQtys[iid]??'';
       const num=raw.trim()&&Number.isFinite(Number(raw))&&Number(raw)>0?Number(raw):0;
       const avail=typeof s.available==='number'?s.available:0;
       const over=num>avail;
       return (
        <div key={iid} className={'popup-stock-row'+(num>0?' active':'')}>
         <div className="popup-stock-info">
          <strong>{s.itemName}</strong>
          <small className="muted">
           Main: {stockAmount(avail,s.baseUnit)}{num>0?` → ${stockAmount(Math.max(0,avail-num),s.baseUnit)}`:''} · Stall: {stockAmount(s.stallOnHand,s.baseUnit)}{num>0?` → ${stockAmount(s.stallOnHand+num,s.baseUnit)}`:''}
          </small>
          {over&&<small className="field-error">Exceeds main available stock</small>}
         </div>
         <div className="popup-stock-input">
          <input
           aria-label={`Load quantity for ${s.itemName} (${s.baseUnit})`}
           type="number"
           min={0}
           max={avail}
           step="any"
           placeholder={`0 ${s.baseUnit}`}
           value={raw}
           onChange={e=>setLoadQtys(prev=>({...prev,[iid]:e.target.value}))}
          />
          <span className="muted" style={{fontSize:'12px'}}>{s.baseUnit}</span>
         </div>
        </div>
       );
      }):<p className="muted">No available stock in the selected main location.</p>}
     </div>
     <div className="action-row">
      <Btn disabled={c.busy||!sourceLocId||!loadReason.trim()} onClick={submitLoad}>Transfer selected stock to stall</Btn>
      <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
     </div>
    </div>
   </Dialog>

   <Dialog open={drawer==='return'} onClose={()=>setDrawer('')} title={`Return leftovers & teardown · ${str(summaryStall?.name)}`} subtitle="Move unopened stock back to Main Inventory and write off opened/spoiled waste." variant="drawer-right" size="lg">
    <div className="form-stack" style={{marginTop:0}}>
     <div className="form-stack form-grid-2" style={{marginTop:0}}>
      <Pick label="Return to main location" rows={mainLocations} field="locationId" display={r=>str(r.name)} value={destLocId} set={setDestLocId}/>
      <Input label="Teardown business date" type="date" value={returnDay} set={setReturnDay}/>
     </div>
     <div>
      <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick reason:</small>
      <div className="action-row" style={{gap:'6px'}}>
       {RETURN_REASON_PRESETS.map(p=><button key={p} type="button" className="secondary compact-btn" onClick={()=>setReturnReason(p)}>{p}</button>)}
      </div>
     </div>
     <Input label="Teardown note" value={returnReason} set={setReturnReason}/>
     {returnErr&&<p role="alert" className="field-error">{returnErr}</p>}
     <div className="popup-stock-list">
      {nonZeroStallBalances.map(b=>{
       const iid=str(b.itemId);
       const unit=baseUnit(items.data,iid)??'each';
       const avail=typeof b.available==='number'?b.available:0;
       return (
        <div key={iid} className="popup-stock-row">
         <div className="popup-stock-info">
          <strong>{itemName(iid)}</strong>
          <small className="muted">Remaining at stall: {stockAmount(avail,unit)}</small>
         </div>
         <div className="action-row" style={{gap:'8px'}}>
          <label style={{minWidth:'110px'}}>Return ({unit})
           <input aria-label={`Return ${itemName(iid)}`} type="number" min={0} max={avail} step="any" value={returnQtys[iid]??'0'} onChange={e=>setReturnQtys(prev=>({...prev,[iid]:e.target.value}))}/>
          </label>
          <label style={{minWidth:'110px'}}>Waste ({unit})
           <input aria-label={`Waste ${itemName(iid)}`} type="number" min={0} max={avail} step="any" disabled={!canWriteOffWaste} title={!canWriteOffWaste?'Finance approval (approve_finance) is required to write off spoilage waste':undefined} value={canWriteOffWaste?(wasteQtys[iid]??'0'):'0'} onChange={e=>setWasteQtys(prev=>({...prev,[iid]:e.target.value}))}/>
          </label>
         </div>
        </div>
       );
      })}
     </div>
     <div className="action-row">
      <Btn disabled={c.busy||!destLocId||!returnReason.trim()||nonZeroStallBalances.length===0} onClick={submitReturn}>Post return &amp; waste</Btn>
      <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
     </div>
    </div>
   </Dialog>

   <Dialog open={drawer==='close'} onClose={()=>setDrawer('')} title={`Close Pop-Up Stall · ${str(summaryStall?.name)}`} subtitle="Deactivates the stall register and sub-inventory once shifts and stock are reconciled." variant="drawer-right">
    <div className="form-stack" style={{marginTop:0}}>
     <Input label="Closeout note" value={closeReason} set={setCloseReason}/>
     <div className="action-row">
      <Btn className="danger" disabled={c.busy||!closeReason.trim()} onClick={submitCloseStall}>Close pop-up stall</Btn>
      <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
     </div>
    </div>
   </Dialog>
  </div>
 );
}
