import {useEffect,useMemo,useState,type ChangeEvent} from 'react';
import {businessEnabled as qualification,operational} from '../qualification-mode';
import {execute,erp,register,uid,id,version,cents,quantity,type Row} from '../qualification-api';
import {Btn,Freshness,Input,Loading,MoreRecords,Panel,Pick,Table,useRead,useErpPages,rowId,str,baseUnit,stockAmount,businessDate,registerName} from '../qualification-shared';
import type {Context} from '../qualification-shared';
import {iam,reason,withSessionLock} from '../iam';
import {ConfirmDialog} from '../ui/Dialog';
import {InlineGuide} from '../ui/GuideDrawer';
import {AddProductWizard} from './menu';

const SAMPLE_CSV: Record<'Locations'|'Items'|'Parties', string> = {
  Locations: 'name,active\nMain Bar,true\nDry Pantry,true\nCold Storage,true',
  Items: 'name,base_unit,active\nBenguet Arabica Beans,g,true\nFresh Whole Milk,ml,true\nCondensed Milk Syrup,ml,true\n16oz Cold Cup,each,true',
  Parties: 'name,supplier,customer,active\nCordillera Coffee Roasters,true,false,true\nHighland Corporate Account,false,true,true',
};

const MODULE_INFO: Record<string,{title:string;detail:string}> = {
  sales: {title:'Point of Sale & Kitchen',detail:'Counter orders, cash shifts, kitchen board, delivery & bookings'},
  erp: {title:'Inventory & Accounting',detail:'Menu catalog, recipes, stock balances, purchasing & financial reports'},
  people: {title:'Staff & Attendance',detail:'Employee records, time clock & attendance approvals'},
  documents: {title:'Internal Documents',detail:'Issued receipts, reprints & internal document log'},
  platform: {title:'Terminal Pairing & Platform',detail:'Browser terminal pairing, device custody & audit log'},
  iam: {title:'Users & Roles',detail:'Named staff accounts & branch access control (always on)'},
};

const stockRowId=(r:Row)=>id(r.locationId)+'/'+id(r.itemId);

/**
 * Progressive First-Run Café Onboarding Wizard.
 * Driven strictly by live server-persisted readiness & domain reads; plain café language throughout.
 */
export function OnboardingWorkspace(c:Context){
  const isAdmin=c.grant('iam','admin');
  const salesEnabled=c.effective.features.some(f=>f.feature==='sales'&&f.enabled&&f.available);
  const erpEnabled=c.effective.features.some(f=>f.feature==='erp'&&f.enabled&&f.available);

  const readiness=useRead<Row>(c,'erp',erpEnabled?'setup-readiness':'','stock_read',true);
  const stdAcc=useRead<Row>(c,'erp',erpEnabled?'standard-accounting-profile':'','finance_read',false);
  const locations=useErpPages(c,erpEnabled?'locations':'','stock_read',rowId('locationId'));
  const items=useErpPages(c,erpEnabled?'items':'','stock_read',rowId('itemId'));
  const stock=useErpPages(c,erpEnabled?'stock':'','stock_read',stockRowId);
  const catalog=useErpPages(c,erpEnabled?'catalog':'','catalog_read',rowId('variantId'));
  const recipes=useErpPages(c,erpEnabled?'recipes':'','catalog_read',rowId('versionId'));
  const regAdmin=useRead<{qualificationTerminalId:string|null;registers:Row[]}>(c,'sales',salesEnabled?'register-admin':'','register.manage');
  const floatPolicies=useRead<Row[]>(c,'erp',erpEnabled?'opening-float-policies':'','approve-cash-operation',false,'sales');
  const [staffCount,setStaffCount]=useState<number|null>(null);

  useEffect(()=>{
    if(!isAdmin){setStaffCount(null);return;}
    let live=true;
    iam.admin(c.branch).then(data=>{if(live)setStaffCount(data.members.length);}).catch(()=>{if(live)setStaffCount(null);});
    return()=>{live=false;};
  },[isAdmin,c.branch,c.rev]);

  const now=new Date();
  const manilaToday=new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(now);
  const [mYear,setMYear]=useState(manilaToday.slice(0,4));
  const [mMonth,setMMonth]=useState(String(Number(manilaToday.slice(5,7))));

  // Step 1: Module activation
  const [modBusy,setModBusy]=useState(false);
  const [modMsg,setModMsg]=useState('');
  const [modErr,setModErr]=useState('');
  const [pendingModuleToggle,setPendingModuleToggle]=useState<{feature:string;title:string;enable:boolean}|null>(null);

  // Step 3: Register & fixed opening float
  const [regLabel,setRegLabel]=useState('Front Counter 01');
  const [floatDrawer,setFloatDrawer]=useState('');
  const [floatPhp,setFloatPhp]=useState('2000.00');
  const [floatReason,setFloatReason]=useState('Standard daily counter float');

  // Step 4: Quick add location / ingredient + Guided CSV Import
  const [locName,setLocName]=useState('');
  const [itemName,setItemName]=useState('');
  const [itemUnit,setItemUnit]=useState('g');
  const [entityKind,setEntityKind]=useState<'Locations'|'Items'|'Parties'>('Items');
  const [csvText,setCsvText]=useState(SAMPLE_CSV.Items);
  const [dupStrategy,setDupStrategy]=useState<'Skip'|'Update'|'Reject'>('Skip');
  const [commitReason,setCommitReason]=useState('Initial branch onboarding import');
  const [preview,setPreview]=useState<Row|null>(null);
  const [previewErr,setPreviewErr]=useState('');
  const [previewBusy,setPreviewBusy]=useState(false);

  // Step 6: Unified 1-step opening stock intake (routed through c.run for durable recovery & idempotency)
  const [recvLoc,setRecvLoc]=useState('');
  const [recvItem,setRecvItem]=useState('');
  const [recvQty,setRecvQty]=useState('');
  const [recvCost,setRecvCost]=useState('');
  const [recvDay,setRecvDay]=useState(manilaToday);
  const [preparedKey,setPreparedKey]=useState<{locId:string;itemId:string;version:number}|null>(null);
  const [recvErr,setRecvErr]=useState('');
  const [recvMsg,setRecvMsg]=useState('');

  const parsedHashStep=(()=>{
    const m=/^step-([1-7])$/.exec(c.subRoute??'');
    return m?Number(m[1]):null;
  })();
  const [activeStep,setActiveStepState]=useState<number|null>(parsedHashStep);
  useEffect(()=>{
    setActiveStepState(parsedHashStep);
  },[parsedHashStep]);
  function setActiveStep(step:number){
    setActiveStepState(step);
    const target=`#/setup/step-${step}`;
    if(window.location.hash!==target)window.location.hash=target;
  }

  const checks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
  const findCheck=(key:string)=>checks.find(x=>str(x.key)===key||str(x.label).toLowerCase().includes(key.toLowerCase()));

  const itemLabel=(v:unknown)=>str(items.data?.find(x=>x.itemId===v)?.name??v);
  const locLabel=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
  const activeLocations=(locations.data??[]).filter(l=>l.active===true);
  const activeItems=(items.data??[]).filter(i=>i.active===true);
  const activeLocationIds=new Set(activeLocations.map(l=>str(l.locationId)));
  const activeItemIds=new Set(activeItems.map(i=>str(i.itemId)));
  const allStocks:Row[]=(stock.data??[]).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId),itemName:itemLabel(r.itemId),locationName:locLabel(r.locationId)}));
  const activeStocks=allStocks.filter(s=>activeLocationIds.has(str(s.locationId))&&activeItemIds.has(str(s.itemId)));
  const coaReady=findCheck('chart of accounts')?.ready===true;
  const mapsReady=findCheck('posting maps')?.ready===true;
  const periodReady=findCheck('accounting period')?.ready===true;
  const accountingReady=coaReady&&mapsReady&&periodReady;

  const stepStatus=useMemo(()=>{
    const modulesReady=salesEnabled&&erpEnabled;
    const staffReady=(staffCount!==null&&staffCount>1)||findCheck('employees')?.ready===true;
    const regReady=(regAdmin.data?.registers??[]).some(r=>r.enabled===true)||(findCheck('registers')?.ready===true);
    const floatReady=(floatPolicies.data??[]).some(p=>p.enabled===true);
    const locsReady=activeLocations.length>0||(findCheck('storage locations')?.ready===true);
    const itemsReady=activeItems.length>0||(findCheck('inventory items')?.ready===true);
    const stockReady=(stock.data??[]).some(s=>typeof s.onHand==='number'&&s.onHand>0);
    const menuReady=(catalog.data??[]).some(v=>v.enabled===true)||(findCheck('sellable menu')?.ready===true);
    const coreReady=readiness.data?.configurationReady===true;
    return [
      {id:1,title:'Café modules',done:modulesReady,detail:modulesReady?'POS & Inventory active':'Enable core modules'},
      {id:2,title:'Staff & roles',done:staffReady,detail:staffCount!==null&&staffCount>1?`${staffCount} named staff accounts`:staffReady?'Named staff configured':'Add Cashier & Kitchen accounts'},
      {id:3,title:'Register & float',done:regReady&&floatReady,detail:`Register ${regReady?'✓':'pending'} · Opening float ${floatReady?'✓':'pending'}`},
      {id:4,title:'Bookkeeping & month',done:accountingReady,detail:accountingReady?'Bookkeeping & month open':'Turn on bookkeeping & month'},
      {id:5,title:'Storage & items',done:locsReady&&itemsReady,detail:`${activeLocations.length} ${activeLocations.length===1?'area':'areas'} · ${activeItems.length} ${activeItems.length===1?'ingredient':'ingredients'}`},
      {id:6,title:'Opening stock',done:stockReady,detail:`${(stock.data??[]).filter(s=>typeof s.onHand==='number'&&s.onHand>0).length} stocked balances`},
      {id:7,title:'Menu & launch',done:menuReady&&coreReady,detail:coreReady?'Ready for first sale':'Publish items & launch'},
    ];
  },[salesEnabled,erpEnabled,staffCount,checks,regAdmin.data,floatPolicies.data,activeLocations.length,activeItems.length,accountingReady,stock.data,catalog.data,readiness.data]);

  const completedCount=stepStatus.filter(s=>s.done).length;
  const firstIncomplete=stepStatus.find(s=>!s.done)?.id??7;
  const currentStep=activeStep??firstIncomplete;

  useEffect(()=>{
    const regs=(regAdmin.data?.registers??[]).filter(r=>r.enabled===true);
    if(!floatDrawer&&regs.length===1)setFloatDrawer(str(regs[0].drawerId));
  },[floatDrawer,regAdmin.data]);

  useEffect(()=>{
    if(!recvLoc&&activeLocations.length===1)setRecvLoc(str(activeLocations[0].locationId));
  },[recvLoc,activeLocations]);

  if(!qualification)return null;

  const canImport=entityKind==='Parties'?c.grant('erp','party_write'):c.grant('erp','stock_setup');
  const previewRows=Array.isArray(preview?.rows)?preview.rows as Row[]:[];
  const stockFullyLoaded=stock.current&&!stock.error&&!stock.more;
  const chosenStockBalance=recvLoc&&recvItem?allStocks.find(s=>s.locationId===recvLoc&&s.itemId===recvItem):undefined;
  const matchingPrepared=preparedKey&&preparedKey.locId===recvLoc&&preparedKey.itemId===recvItem?preparedKey:null;
  const enabledRegisters=(regAdmin.data?.registers??[]).filter(r=>r.enabled===true);
  const canCreateRegister=c.grant('sales','register.manage')&&(operational||!!regAdmin.data?.qualificationTerminalId);

  async function receiveOpeningStockUnified(){
    if(!recvLoc||!recvItem||!recvQty.trim()||!recvCost.trim()||!recvDay||c.busy||!stockFullyLoaded)return;
    setRecvErr('');setRecvMsg('');
    let qtyNum:number,costCent:number,dayVal:string,locId:string,itemId:string;
    try{
      qtyNum=quantity(recvQty.trim());
      costCent=cents(recvCost.trim());
      dayVal=businessDate(recvDay);
      locId=id(recvLoc);
      itemId=id(recvItem);
    }catch(e){
      setRecvErr(e instanceof Error?e.message:reason(e));
      return;
    }
    const iName=itemLabel(itemId),lName=locLabel(locId),unitStr=baseUnit(items.data,itemId)??'units';
    let expectedVer:number;
    if(chosenStockBalance){
      expectedVer=version(chosenStockBalance.version);
    }else if(matchingPrepared){
      expectedVer=matchingPrepared.version;
    }else{
      const prep=await c.run(
        ()=>erp('stock-key',{key:{locationId:locId,itemId}}),
        {title:`Link ${iName} to ${lName}`}
      );
      if(!prep)return;
      expectedVer=typeof prep.result?.version==='number'?prep.result.version:0;
      setPreparedKey({locId,itemId,version:expectedVer});
    }
    const rec=await c.run(
      ()=>erp('receive',{
        key:{locationId:locId,itemId},
        quantity:qtyNum,
        costCentavos:costCent,
        expectedVersion:expectedVer,
        businessDate:dayVal,
      }),
      {
        title:`Opening stock received — ${iName}`,
        onSuccess:()=>{
          setRecvMsg(`Received ${qtyNum} ${unitStr} of ${iName} into ${lName}.`);
          setRecvQty('');setRecvCost('');setPreparedKey(null);
        },
      }
    );
    if(!rec)return;
  }

  async function toggleModule(feature:string,enabled:boolean){
    if(modBusy||!isAdmin)return;
    setModBusy(true);setModErr('');setModMsg('');
    try{
      await withSessionLock(async()=>{
        if(operational&&(await iam.session()).actorId!==c.actor)throw Error('Named operator changed. Sign in again.');
        await iam.feature(c.branch,feature,enabled);
      });
      setModMsg(`${MODULE_INFO[feature]?.title??feature} ${enabled?'enabled':'disabled'}. Refreshing workspace access…`);
      c.onRefreshAccess?.();
    }catch(e){
      setModErr(reason(e));
      c.onError(e);
    }finally{
      setModBusy(false);
    }
  }

  async function onFileUpload(e:ChangeEvent<HTMLInputElement>){
    const file=e.target.files?.[0];
    if(!file)return;
    const text=await file.text();
    setCsvText(text);
    setPreview(null);
    setPreviewErr('');
  }

  async function runDryRun(){
    setPreviewBusy(true);setPreviewErr('');
    try{
      const r=await execute(c.branch,erp('onboarding-import-dry-run',{entityKind,csvText}));
      setPreview(r.result);
    }catch(e){setPreviewErr(reason(e));setPreview(null);}
    finally{setPreviewBusy(false);}
  }

  return (
    <div className="thermal-stack">
      <section className="wizard-progress-bar" aria-label="Branch setup checklist">
        <div className="panel-head" style={{marginBottom:0}}>
          <div>
            <span className="eyebrow">GUIDED CAFÉ SETUP</span>
            <h2>Get your café ready for service</h2>
          </div>
          <span className={'pill '+(completedCount===7?'status-delivered':'status-pending')}>
            {completedCount} of 7 steps ready
          </span>
        </div>
        <div className="wizard-track" role="progressbar" aria-valuenow={completedCount} aria-valuemin={0} aria-valuemax={7}>
          <div className="wizard-track-fill" style={{width:`${Math.round((completedCount/7)*100)}%`}}/>
        </div>
        <div className="wizard-steps-rail" role="tablist" aria-label="Onboarding steps">
          {stepStatus.map(st=>(
            <button
              key={st.id}
              type="button"
              role="tab"
              aria-selected={currentStep===st.id}
              className={'wizard-step-btn'+(currentStep===st.id?' active':'')+(st.done?' done':'')}
              onClick={()=>setActiveStep(st.id)}
            >
              <span className="wizard-step-num">{st.done?`✓ Step ${st.id}`:`Step ${st.id}`}</span>
              <span className="wizard-step-title">{st.title}</span>
              <small className="muted">{st.detail}</small>
            </button>
          ))}
        </div>
      </section>

      {currentStep===1&&(
        <Panel title="Step 1 · Activate your café modules">
          <p className="muted">Turn on the modules your branch needs. Each enabled module unlocks its workspace in the sidebar for authorized staff.</p>
          {modErr&&<div className="notice" role="alert">{modErr}</div>}
          {modMsg&&<div className="notice" role="status">{modMsg}</div>}
          <div className="rows">
            {c.effective.features.filter(f=>f.available).map(f=>{
              const info=MODULE_INFO[f.feature]??{title:f.feature,detail:'Branch module'};
              const canToggle=isAdmin&&f.available&&f.feature!=='iam'&&(f.feature==='platform'||(qualification&&(f.feature==='sales'||f.feature==='erp'))||(operational&&['sales','erp','people','documents'].includes(f.feature)));
              return (
                <div key={f.feature}>
                  <div>
                    <strong>{info.title}</strong>
                    <small className="muted">{info.detail}</small>
                  </div>
                  <div className="action-row">
                    <span className={'pill '+(f.enabled?'status-delivered':'status-pending')}>
                      {f.enabled?'Active':'Disabled'}
                    </span>
                    {canToggle&&(
                      <button
                        type="button"
                        className={f.enabled?'secondary compact-btn':'primary compact-btn'}
                        disabled={modBusy}
                        onClick={()=>{
                          if(!f.enabled){void toggleModule(f.feature,true);}
                          else{setPendingModuleToggle({feature:f.feature,title:info.title,enable:false});}
                        }}
                      >
                        {f.enabled?'Disable':'Enable'}
                      </button>
                    )}
                  </div>
                </div>
              );
            })}
          </div>
          <div className="action-row" style={{marginTop:'14px'}}>
            <button type="button" className="primary" onClick={()=>setActiveStep(2)}>Continue to Step 2 (Staff &amp; roles) →</button>
          </div>
          <ConfirmDialog
            open={!!pendingModuleToggle}
            onClose={()=>setPendingModuleToggle(null)}
            title={pendingModuleToggle?`${pendingModuleToggle.enable?'Enable':'Disable'} ${pendingModuleToggle.title}?`:''}
            subtitle="Step 1 · Branch modules"
            body={pendingModuleToggle?.enable
              ?`Enabling ${pendingModuleToggle.title} makes its workspace visible to staff whose role includes access.`
              :`Disabling ${pendingModuleToggle?.title??'this module'} hides its workspace from branch operators while keeping saved records intact.`}
            confirmLabel={pendingModuleToggle?.enable?'Enable module':'Disable module'}
            tone={pendingModuleToggle?.enable?'primary':'danger'}
            busy={modBusy}
            onConfirm={()=>{
              const next=pendingModuleToggle;
              setPendingModuleToggle(null);
              if(next)void toggleModule(next.feature,next.enable);
            }}
          />
        </Panel>
      )}

      {currentStep===2&&(
        <Panel title="Step 2 · Named staff accounts & branch roles">
          <p className="muted">Create an individual account for each team member. Everyone signs in at this same website with their own username and password, and automatically opens their role-specific workspace.</p>
          <div className="rows">
            <div>
              <div><strong>Cashier</strong><small className="muted">Opens Point of Sale — takes orders, collects cash/GCash, opens and closes shifts.</small></div>
              <span className="pill">Point of Sale</span>
            </div>
            <div>
              <div><strong>Barista / Kitchen</strong><small className="muted">Opens Kitchen Board — sees drink/food tickets by station and marks orders ready.</small></div>
              <span className="pill">Kitchen Board</span>
            </div>
            <div>
              <div><strong>Manager / Owner</strong><small className="muted">Opens Dashboard &amp; Approvals — reviews shift counts, confirms payments, manages menu &amp; stock.</small></div>
              <span className="pill">Oversight</span>
            </div>
          </div>
          {staffCount!==null&&(
            <div className="notice" role="status" style={{background:'var(--surface-subtle)',borderColor:'var(--border)',color:'var(--ink)'}}>
              <strong>{staffCount>1?`${staffCount} named staff accounts configured`:'Only your owner account exists so far'}</strong>
              <span>{staffCount>1?'Your team can sign in individually with their own username and password.':'Click Manage staff & roles below to apply role presets (Cashier, Barista, Manager, Buyer, Driver, Accountant) and add staff.'}</span>
            </div>
          )}
          <div className="action-row" style={{marginTop:'14px'}}>
            {isAdmin?<a className="primary-link-btn" href="#/admin/staff" onClick={()=>{try{sessionStorage.setItem('cafe.fromSetup','1');}catch{}}}>Manage staff &amp; roles →</a>:<span className="muted">Ask your branch owner to add staff accounts.</span>}
            <button type="button" className="secondary" onClick={()=>setActiveStep(3)}>Continue to Step 3 (Register &amp; float) →</button>
          </div>
        </Panel>
      )}

      {currentStep===3&&(
        <Panel title="Step 3 · Counter register, opening float & terminal pairing">
          <p className="muted">Create your counter register, set the fixed opening cash float cashiers count when starting a shift, then pair the counter browser to that register.</p>
          {!salesEnabled?(
            <div className="notice" role="alert">
              <strong>Point of Sale module is disabled</strong>
              <span>Enable Point of Sale &amp; Kitchen in Step 1 first to create registers and opening float policies.</span>
            </div>
          ):(
            <>
              <Freshness q={regAdmin}/>
              <div className="operational-grid">
                <div className="form-stack">
                  <h3>1. Counter cash register</h3>
                  {enabledRegisters.length>0?(
                    <Table rows={enabledRegisters} cols={[['label','Register label'],['enabled','Active']]}/>
                  ):(
                    <p className="muted">No counter register created yet. Add your first register below (for example, &ldquo;Front Counter 01&rdquo;).</p>
                  )}
                  {canCreateRegister?(
                    <>
                      <Input label="New register name" value={regLabel} set={setRegLabel} placeholder="Front Counter 01"/>
                      <Btn
                        disabled={c.busy||!regLabel.trim()}
                        onClick={()=>{
                          const nextNum=enabledRegisters.length+2;
                          void c.run(
                            ()=>register(uid(),operational?uid():id(regAdmin.data!.qualificationTerminalId),true,regLabel.trim()),
                            {
                              title:`Counter register added — ${regLabel.trim()}`,
                              onSuccess:()=>setRegLabel(`Front Counter ${String(nextNum).padStart(2,'0')}`),
                            }
                          );
                        }}
                      >
                        Create counter register
                      </Btn>
                    </>
                  ):<p className="muted">Requires register management permission (<code>sales:register.manage</code>).</p>}
                </div>

                <div className="form-stack">
                  <h3>2. Approved opening cash float</h3>
                  {(floatPolicies.data??[]).length>0&&(
                    <Table rows={(floatPolicies.data??[]).map(p=>({...p,registerLabel:registerName(enabledRegisters.find(r=>r.drawerId===p.drawerId)??{drawerId:p.drawerId})}))} cols={[['registerLabel','Register'],['amountCentavos','Fixed float',true],['enabled','Active']]}/>
                  )}
                  {c.grant('sales','approve-cash-operation')?(
                    enabledRegisters.length>0?(
                      <>
                        <Pick label="Register for float policy" rows={enabledRegisters} field="drawerId" display={registerName} value={floatDrawer} set={setFloatDrawer}/>
                        <Input label="Fixed opening float (PHP)" value={floatPhp} set={setFloatPhp} inputMode="decimal" placeholder="2000.00"/>
                        <Input label="Policy note" value={floatReason} set={setFloatReason}/>
                        <Btn
                          disabled={c.busy||!floatDrawer||!floatPhp.trim()||!floatReason.trim()}
                          onClick={()=>{
                            const prior=(floatPolicies.data??[]).find(p=>p.drawerId===floatDrawer);
                            c.run(()=>erp('opening-float-policy',{
                              revisionId:uid(),
                              drawerId:id(floatDrawer),
                              expectedRevisionId:prior?id(prior.revisionId):null,
                              amountCentavos:cents(floatPhp.trim()),
                              enabled:true,
                              reason:floatReason.trim(),
                              fundingMode:'FixedFloat',
                              allowAdditionalFunding:false,
                            }));
                          }}
                        >
                          Save opening float
                        </Btn>
                      </>
                    ):<p className="muted">Create a counter register on the left first, then set its opening cash float.</p>
                  ):<p className="muted">Requires cash approval permission to set opening float.</p>}
                </div>
              </div>
              <div className="notice" style={{marginTop:'14px'}}>
                <strong>Next: Pair your counter browser</strong>
                <span>This server hosts your café data; each counter tablet or browser is a client. Open Terminals &amp; pairing to issue a one-time pairing code for a cashier on this register. Owners viewing reports do not need to pair.</span>
              </div>
            </>
          )}
          <div className="action-row" style={{marginTop:'14px'}}>
            <a className="primary-link-btn" href="#/devices/issue" onClick={()=>{try{sessionStorage.setItem('cafe.fromSetup','1');}catch{}}}>Open Terminals &amp; pairing →</a>
            <button type="button" className="secondary" onClick={()=>setActiveStep(4)}>Continue to Step 4 (Bookkeeping &amp; month) →</button>
          </div>
        </Panel>
      )}

      {currentStep===4&&(
        <Panel title="Step 4 · Bookkeeping defaults & open accounting month">
          <p className="muted">Initialize your café accounts and open the current month first so opening stock receipts, sales, and shift closes post cleanly.</p>
          {stdAcc.data&&(
            <div className="notice" style={{background:'var(--surface-subtle)',borderColor:'var(--border)',color:'var(--ink)'}}>
              <strong>{Number(stdAcc.data.activeAccountCount)>0?'Bookkeeping template active':'Bookkeeping not initialized yet'}</strong>
              <span>{Number(stdAcc.data.activeAccountCount)>0?`${str(stdAcc.data.activeAccountCount)} active accounts · ${str(stdAcc.data.approvedPostingMapCount)} posting rules configured`:'Click "1. Initialize café bookkeeping" below before adding monetary opening stock.'}</span>
            </div>
          )}
          <div className="notice" style={{background:'var(--surface-subtle)',borderColor:'var(--border)',color:'var(--ink)'}}>
            <strong>Accounting readiness</strong>
            <span>Chart of accounts: {coaReady?'✓ Ready':'Pending'} · Posting rules: {mapsReady?'✓ Ready':'Pending'} · Open accounting month: {periodReady?'✓ Open':'Pending'}</span>
          </div>
          <div className="form-stack">
            {c.grant('erp','approve_finance')?(
              <>
                <div className="action-row">
                  <Btn
                    disabled={c.busy}
                    onClick={()=>void c.run(
                      ()=>erp('standard-accounting-provision',{setupId:uid(),reason:'Initial cafe standard CoA and posting rules'}),
                      {title:'Café bookkeeping turned on'}
                    )}
                  >
                    1. Turn on café bookkeeping
                  </Btn>
                </div>
                <div className="form-stack form-grid-2">
                  <Input label="Year" value={mYear} set={setMYear} inputMode="numeric"/>
                  <Input label="Month (1–12)" value={mMonth} set={setMMonth} inputMode="numeric"/>
                </div>
                <div className="action-row">
                  <Btn
                    disabled={c.busy}
                    onClick={()=>{
                      const yr=Number(mYear),mo=Number(mMonth);
                      const monthLabel=(Number.isInteger(yr)&&Number.isInteger(mo)&&mo>=1&&mo<=12)
                        ?new Intl.DateTimeFormat('en-PH',{month:'long',year:'numeric'}).format(new Date(yr,mo-1,1))
                        :`${mYear}-${mMonth}`;
                      void c.run(
                        ()=>erp('monthly-period-open',{periodId:uid(),year:yr,month:mo,reason:'Initial open accounting month'}),
                        {title:`${monthLabel} accounting month opened`}
                      );
                    }}
                  >
                    2. Open accounting month
                  </Btn>
                </div>
              </>
            ):(
              <p role="alert" className="muted">Requires finance approval permission to initialize bookkeeping.</p>
            )}
            <details className="details-disclosure">
              <summary>Accounting template details</summary>
              <p className="muted" style={{marginTop:'6px',fontSize:'13px'}}>Uses the internal café chart of accounts with pre-configured sales, cost of goods, cash drawer, and supplier payable accounts.</p>
            </details>
          </div>
          <div className="action-row" style={{marginTop:'14px'}}>
            <button type="button" className="primary" onClick={()=>setActiveStep(5)}>Continue to Step 5 (Storage &amp; items) →</button>
          </div>
        </Panel>
      )}

      {currentStep===5&&(
        <div className="thermal-stack">
          <Panel title="Step 5 · Storage areas & ingredients">
            <p className="muted">Add where you store stock (for example, Main Bar or Pantry) and the active ingredients or packaged items you track in grams (<code>g</code>), milliliters (<code>ml</code>), or pieces (<code>each</code>).</p>
            <div className="operational-grid">
              <div className="form-stack">
                <h3>1. Add storage area</h3>
                <Input label="Storage area name" value={locName} set={setLocName} placeholder="Main Bar"/>
                <Btn
                  disabled={c.busy||!locName.trim()||!c.grant('erp','stock_setup')}
                  onClick={()=>{
                    const name=locName.trim();
                    void c.run(
                      ()=>erp('location',{locationId:uid(),name,active:true,expectedVersion:null}),
                      {
                        title:`Storage area added — ${name}`,
                        onSuccess:()=>setLocName(''),
                      }
                    );
                  }}
                >
                  Add storage area
                </Btn>
              </div>
              <div className="form-stack">
                <h3>2. Add ingredient or item</h3>
                <div className="form-stack form-grid-2" style={{marginTop:0}}>
                  <Input label="Ingredient / item name" value={itemName} set={setItemName} placeholder="Benguet Arabica Beans"/>
                  <label>Base unit
                    <select aria-label="Base unit" value={itemUnit} onChange={e=>setItemUnit(e.target.value)}>
                      <option value="g">g (grams)</option>
                      <option value="ml">ml (milliliters)</option>
                      <option value="each">each (cups / pieces)</option>
                    </select>
                  </label>
                </div>
                <Btn
                  disabled={c.busy||!itemName.trim()||!c.grant('erp','stock_setup')}
                  onClick={()=>{
                    const name=itemName.trim(),u=itemUnit;
                    void c.run(
                      ()=>erp('item',{itemId:uid(),name,baseUnit:u,active:true,expectedVersion:null}),
                      {
                        title:`Ingredient added — ${name} (${u})`,
                        onSuccess:()=>setItemName(''),
                      }
                    );
                  }}
                >
                  Add ingredient / item
                </Btn>
              </div>
            </div>
            {(activeLocations.length>0||activeItems.length>0)&&(
              <div className="operational-grid" style={{marginTop:'14px'}}>
                <div>
                  <h3 style={{margin:'0 0 6px'}}>Storage areas ({activeLocations.length})</h3>
                  {activeLocations.length>0?<Table rows={activeLocations} cols={[['name','Area'],['active','Active']]}/>:<p className="muted">None added yet.</p>}
                </div>
                <div>
                  <h3 style={{margin:'0 0 6px'}}>Ingredients &amp; items ({activeItems.length})</h3>
                  {activeItems.length>0?<Table rows={activeItems} cols={[['name','Item'],['baseUnit','Unit']]}/>:<p className="muted">None added yet.</p>}
                </div>
              </div>
            )}
            <details style={{marginTop:'16px'}}>
              <summary style={{cursor:'pointer',fontWeight:600}}>Bulk import from CSV (optional)</summary>
              <div className="form-stack" style={{marginTop:'12px'}}>
                <p className="muted">Validate Locations, Stock Items, or Suppliers/Customers before committing.</p>
                <div className="form-stack form-grid-2" style={{marginTop:0}}>
                  <label>Import target
                    <select aria-label="Import target" value={entityKind} onChange={e=>{const k=e.target.value as 'Locations'|'Items'|'Parties';setEntityKind(k);setCsvText(SAMPLE_CSV[k]);setPreview(null);setPreviewErr('');}}>
                      <option value="Locations">Storage Areas (name, active)</option>
                      <option value="Items">Ingredients &amp; Items (name, base_unit, active)</option>
                      <option value="Parties">Suppliers &amp; Customers (name, supplier, customer, active)</option>
                    </select>
                  </label>
                  <label>Duplicate handling
                    <select aria-label="Duplicate resolution" value={dupStrategy} onChange={e=>setDupStrategy(e.target.value as 'Skip'|'Update'|'Reject')}>
                      <option value="Skip">Skip existing duplicates</option>
                      <option value="Update">Update existing records safely</option>
                      <option value="Reject">Reject batch on any duplicate</option>
                    </select>
                  </label>
                </div>
                <div className="action-row">
                  <label>Upload CSV file<input type="file" accept=".csv,text/csv" onChange={e=>void onFileUpload(e)}/></label>
                  <button type="button" className="secondary compact-btn" onClick={()=>{setCsvText(SAMPLE_CSV[entityKind]);setPreview(null);setPreviewErr('');}}>Load sample CSV</button>
                </div>
                <label>CSV data (max 500 rows)
                  <textarea aria-label="CSV data" rows={5} value={csvText} onChange={e=>{setCsvText(e.target.value);setPreview(null);}}/>
                </label>
                <Input label="Import note" value={commitReason} set={setCommitReason}/>
                <div className="action-row">
                  <Btn disabled={c.busy||previewBusy||!csvText.trim()} onClick={()=>void runDryRun()}>
                    {previewBusy?'Validating…':'1. Validate CSV'}
                  </Btn>
                  <Btn disabled={c.busy||!canImport||!preview||Number(preview.errorRows)>0||!commitReason.trim()} onClick={()=>{c.run(()=>erp('onboarding-import-commit',{batchId:uid(),entityKind,csvText,duplicateStrategy:dupStrategy,reason:commitReason.trim()}));}}>
                    2. Commit validated import
                  </Btn>
                </div>
                {previewErr&&<p role="alert" className="notice">{previewErr}</p>}
                {preview&&(
                  <div className="form-stack">
                    <div className="notice" role="status">
                      <strong>Validation summary ({str(preview.entityKind)})</strong>
                      <span>Total: {str(preview.totalRows)} · New: {str(preview.newRows)} · Duplicates: {str(preview.duplicateRows)} · Errors: {str(preview.errorRows)}</span>
                    </div>
                    <Table rows={previewRows} cols={[['rowNumber','Row'],['key','Key'],['status','Status'],['message','Validation message']]}/>
                  </div>
                )}
              </div>
            </details>
            <div className="action-row" style={{marginTop:'14px'}}>
              <button type="button" className="primary" onClick={()=>setActiveStep(6)}>Continue to Step 6 (Opening stock) →</button>
            </div>
          </Panel>
        </div>
      )}

      {currentStep===6&&(
        <Panel title="Step 6 · Opening stock balances">
          <p className="muted">Pick where the stock sits, choose the ingredient, and enter your starting quantity and total cost. If the storage balance does not exist yet, it is linked automatically in one step.</p>
          <InlineGuide
            title="Tips for entering opening stock"
            steps={[
              'Enter quantities in the ingredient’s base unit (for example, 1000 g for a 1 kg coffee bag, or 1000 ml for 1 L of milk).',
              'Enter the total PHP cost you paid for that starting batch so drink margins calculate accurately.',
            ]}
          />
          {!accountingReady&&(
            <div className="notice" role="alert">
              <div>
                <strong>Bookkeeping and open accounting month required before receiving opening stock</strong>
                <span>Turn on café bookkeeping and open the current month in Step 4 so starting stock posts cleanly.</span>
              </div>
              <button type="button" className="primary compact-btn" onClick={()=>setActiveStep(4)}>Go to Step 4 · Bookkeeping →</button>
            </div>
          )}
          <Freshness q={stock}/>
          <MoreRecords label="Stock balances" q={stock} busy={c.busy}/>
          {recvErr&&<div className="notice" role="alert"><strong>Could not receive opening stock</strong><span>{recvErr}</span></div>}
          {recvMsg&&<div className="notice" role="status" style={{background:'var(--ok-bg)',color:'var(--ok-ink)',borderColor:'#93bda6'}}>{recvMsg}</div>}
          {matchingPrepared&&!chosenStockBalance&&(
            <div className="notice" role="status">
              <strong>Storage link ready</strong>
              <span>{itemLabel(matchingPrepared.itemId)} is linked to {locLabel(matchingPrepared.locId)}. Submit below to finish receiving the starting quantity.</span>
            </div>
          )}
          <div className="form-stack">
            <div className="form-stack form-grid-2" style={{marginTop:0}}>
              <Pick label="Active storage area" rows={activeLocations} field="locationId" display={r=>str(r.name)} value={recvLoc} set={v=>{setRecvLoc(v);setPreparedKey(null);setRecvErr('');}}/>
              <Pick label="Active ingredient / item" rows={activeItems} field="itemId" display={r=>`${str(r.name)} (${str(r.baseUnit)})`} value={recvItem} set={v=>{setRecvItem(v);setPreparedKey(null);setRecvErr('');}}/>
            </div>
            {chosenStockBalance&&(
              <p className="muted" style={{margin:0}}>
                Current balance at {locLabel(recvLoc)}: <strong>{stockAmount(chosenStockBalance.onHand,baseUnit(items.data,recvItem))}</strong> on hand. Submitting adds to this balance.
              </p>
            )}
            <div className="form-stack form-grid-2" style={{marginTop:0}}>
              <Input label={`Quantity (${baseUnit(items.data,recvItem)??'base unit'})`} value={recvQty} set={setRecvQty} inputMode="decimal" placeholder="1000"/>
              <Input label="Total acquisition cost (PHP)" value={recvCost} set={setRecvCost} inputMode="decimal" placeholder="950.00"/>
            </div>
            <Input label="Business date" type="date" value={recvDay} set={setRecvDay}/>
            <div className="action-row">
              <Btn
                className="primary"
                disabled={c.busy||!stockFullyLoaded||!accountingReady||!recvLoc||!recvItem||!recvQty.trim()||!recvCost.trim()||!recvDay||!c.grant('erp','execute')||(!chosenStockBalance&&!matchingPrepared&&!c.grant('erp','stock_setup'))}
                onClick={()=>void receiveOpeningStockUnified()}
              >
                {c.submitting?'Receiving stock…':'Receive opening stock'}
              </Btn>
            </div>
          </div>
          {allStocks.length>0&&(
            <Table rows={allStocks} cols={[['itemName','Ingredient'],['locationName','Storage area'],['onHand','On hand'],['available','Available'],['valueCentavos','Value',true]]} displayCell={(r,k)=>k==='onHand'||k==='available'?stockAmount(r[k],baseUnit(items.data,r.itemId)):undefined}/>
          )}
          <div className="action-row" style={{marginTop:'14px'}}>
            <button type="button" className="primary" onClick={()=>setActiveStep(7)}>Continue to Step 7 (Menu &amp; launch) →</button>
          </div>
        </Panel>
      )}

      {currentStep===7&&(
        <div className="thermal-stack">
          <AddProductWizard c={c} stocks={activeStocks} recipes={recipes.data??[]} items={activeItems} locations={activeLocations}/>
          <Panel title="Step 7 · Published menu items & launch checklist">
            <p className="muted">Your sellable drinks, pastries, and packaged items appear at Point of Sale once published. Live branch readiness checks confirm when you are ready for your first sale.</p>
            <Table
              rows={(catalog.data??[]).map(r=>({...r,locationName:locLabel(r.locationId),trackingLabel:r.stockStrategy==='recipe_driven'||r.stockStrategy==='RecipeBom'?'Made-to-order recipe':r.stockStrategy==='packaged_tracked'||r.stockStrategy==='DirectItem'?'Packaged inventory':r.stockStrategy==='non_stock_service'?'Non-stock / service':str(r.stockStrategy),liveLabel:r.enabled===true?'Published':'Hidden'}))}
              cols={[['description','Product'],['unitCentavos','Price',true],['trackingLabel','Tracking'],['locationName','Location'],['liveLabel','Status']]}
            />
            <div className="action-row" style={{marginTop:'12px'}}>
              <a href="#/pos" className="primary-link-btn">Open Point of Sale →</a>
              <a href="#/settings/receipts" className="secondary-link-btn">Customize receipts &amp; policies →</a>
            </div>
            <Freshness q={readiness}/>
            {readiness.data?(
              <>
                <p role={readiness.data.configurationReady?'status':'alert'} style={{marginTop:'12px'}}>
                  <strong>Ready for service:</strong> {readiness.data.configurationReady?'Yes — core branch setup is complete':'Not yet — finish the pending items below'}
                </p>
                <Table rows={checks} cols={[['label','Check'],['ready','Ready'],['actualCount','Count'],['detail','Detail']]}/>
                <div className="action-row" style={{marginTop:'12px'}}>
                  <a className="primary-link-btn" href="#/pos">Open Point of Sale →</a>
                  <a className="secondary-link-btn" href="#/kitchen">Open Kitchen Board →</a>
                  <a className="secondary-link-btn" href="#/menu">Open Menu &amp; products →</a>
                  <a className="secondary-link-btn" href="#/devices">Terminals &amp; pairing →</a>
                </div>
              </>
            ):<Loading q={readiness}/>}
          </Panel>
        </div>
      )}
    </div>
  );
}
