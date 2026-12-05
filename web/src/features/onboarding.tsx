import {useEffect,useMemo,useState,type ChangeEvent} from 'react';
import {businessEnabled as qualification} from '../qualification-mode';
import {execute,erp,register,uid,id,version,cents,quantity,money,type Row} from '../qualification-api';
import {Btn,Freshness,Input,Loading,Panel,Pick,Table,useRead,useErpPages,rowId,str,baseUnit,stockAmount,businessDate,registerName} from '../qualification-shared';
import type {Context} from '../qualification-shared';
import {reason} from '../iam';
import {AddProductWizard} from './menu';

const SAMPLE_CSV: Record<'Locations'|'Items'|'Parties', string> = {
  Locations: 'name,active\nMain Bar,true\nDry Pantry,true\nCold Storage,true',
  Items: 'name,base_unit,active\nBenguet Arabica Beans,g,true\nFresh Whole Milk,ml,true\nCondensed Milk Syrup,ml,true\n16oz Cold Cup,each,true',
  Parties: 'name,supplier,customer,active\nCordillera Coffee Roasters,true,false,true\nHighland Corporate Account,false,true,true',
};

const stockRowId=(r:Row)=>id(r.locationId)+'/'+id(r.itemId);

/**
 * F04 — Resumable Step-by-Step First-Run Café Onboarding Wizard.
 * Driven strictly by live server-persisted readiness & domain reads; zero raw JSON or UUID-only forms.
 */
export function OnboardingWorkspace(c:Context){
  const readiness=useRead<Row>(c,'erp','setup-readiness','stock_read',true);
  const stdAcc=useRead<Row>(c,'erp','standard-accounting-profile','finance_read',false);
  const locations=useErpPages(c,'locations','stock_read',rowId('locationId'));
  const items=useErpPages(c,'items','stock_read',rowId('itemId'));
  const stock=useErpPages(c,'stock','stock_read',stockRowId);
  const catalog=useErpPages(c,'catalog','catalog_read',rowId('variantId'));
  const recipes=useErpPages(c,'recipes','catalog_read',rowId('versionId'));
  const regAdmin=useRead<{qualificationTerminalId:string|null;registers:Row[]}>(c,'sales','register-admin','register.manage');
  const floatPolicies=useRead<Row[]>(c,'erp','opening-float-policies','approve-cash-operation',false,'sales');

  const now=new Date();
  const manilaToday=new Intl.DateTimeFormat('en-CA',{timeZone:'Asia/Manila'}).format(now);
  const [mYear,setMYear]=useState(manilaToday.slice(0,4));
  const [mMonth,setMMonth]=useState(String(Number(manilaToday.slice(5,7))));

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

  // Step 5: Prepare stock balance & receive opening stock
  const [prepLoc,setPrepLoc]=useState('');
  const [prepItem,setPrepItem]=useState('');
  const [recvStockSel,setRecvStockSel]=useState('');
  const [recvQty,setRecvQty]=useState('');
  const [recvCost,setRecvCost]=useState('');
  const [recvDay,setRecvDay]=useState(manilaToday);

  const [activeStep,setActiveStep]=useState<number|null>(null);

  const checks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
  const findCheck=(key:string)=>checks.find(x=>str(x.key)===key||str(x.label).toLowerCase().includes(key.toLowerCase()));

  const stepStatus=useMemo(()=>{
    const coaReady=findCheck('chart of accounts')?.ready===true;
    const mapsReady=findCheck('posting maps')?.ready===true;
    const periodReady=findCheck('accounting period')?.ready===true;
    const regReady=(regAdmin.data?.registers??[]).some(r=>r.enabled===true)||(findCheck('registers')?.ready===true);
    const floatReady=(floatPolicies.data??[]).some(p=>p.enabled===true);
    const locsReady=(locations.data??[]).some(l=>l.active===true)||(findCheck('storage locations')?.ready===true);
    const itemsReady=(items.data??[]).some(i=>i.active===true)||(findCheck('inventory items')?.ready===true);
    const stockReady=(stock.data??[]).some(s=>typeof s.onHand==='number'&&s.onHand>0);
    const menuReady=(catalog.data??[]).some(v=>v.enabled===true)||(findCheck('sellable menu')?.ready===true);
    const coreReady=readiness.data?.configurationReady===true;
    return [
      {id:1,title:'Accounting & month',done:coaReady&&mapsReady&&periodReady,detail:`CoA ${coaReady?'✓':'pending'} · Posting rules ${mapsReady?'✓':'pending'} · Open month ${periodReady?'✓':'pending'}`},
      {id:2,title:'Staff & roles',done:findCheck('employees')?.ready===true||c.grant('iam','admin'),detail:'Named Cashier, Kitchen & Manager accounts'},
      {id:3,title:'Register & float',done:regReady&&floatReady,detail:`Register ${regReady?'✓':'pending'} · Opening float ${floatReady?'✓':'pending'}`},
      {id:4,title:'Locations & items',done:locsReady&&itemsReady,detail:`${(locations.data??[]).length} locations · ${(items.data??[]).length} items`},
      {id:5,title:'Opening stock',done:stockReady,detail:`${(stock.data??[]).filter(s=>typeof s.onHand==='number'&&s.onHand>0).length} stocked balances`},
      {id:6,title:'Menu & recipes',done:menuReady,detail:`${(catalog.data??[]).filter(v=>v.enabled===true).length} live products · ${(recipes.data??[]).length} recipes`},
      {id:7,title:'Ready for first sale',done:coreReady&&stockReady&&floatReady,detail:coreReady?'Core branch checks passed':'Finish remaining prerequisites'},
    ];
  },[checks,regAdmin.data,floatPolicies.data,locations.data,items.data,stock.data,catalog.data,recipes.data,readiness.data,c]);

  const completedCount=stepStatus.filter(s=>s.done).length;
  const firstIncomplete=stepStatus.find(s=>!s.done)?.id??7;
  const currentStep=activeStep??firstIncomplete;

  useEffect(()=>{
    const regs=(regAdmin.data?.registers??[]).filter(r=>r.enabled===true);
    if(!floatDrawer&&regs.length===1)setFloatDrawer(str(regs[0].drawerId));
  },[floatDrawer,regAdmin.data]);

  if(!qualification)return null;

  const canImport=entityKind==='Parties'?c.grant('erp','party_write'):c.grant('erp','stock_setup');
  const previewRows=Array.isArray(preview?.rows)?preview.rows as Row[]:[];
  const itemLabel=(v:unknown)=>str(items.data?.find(x=>x.itemId===v)?.name??v);
  const locLabel=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
  const stocks:Row[]=(stock.data??[]).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId),itemName:itemLabel(r.itemId),locationName:locLabel(r.locationId)}));
  const selectedRecvStock=stocks.find(s=>s.selection===recvStockSel);
  const enabledRegisters=(regAdmin.data?.registers??[]).filter(r=>r.enabled===true);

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
            <span className="eyebrow">GUIDED FIRST-RUN CAFÉ SETUP</span>
            <h2>Branch setup checklist</h2>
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
        <Panel title="Step 1 · Standard café accounting & open month">
          <p className="muted">Provision the standard Philippine café chart of accounts (<code>CAFE-PH-STD-V1</code>), approved posting maps (receipt, COGS, cash tender, clearing), and open the current Manila accounting period. Internal management accounting only (<code>cpa_validated=false</code>, <code>StatutoryInvoicingEnabled=false</code>).</p>
          <Freshness q={readiness}/>
          {stdAcc.data&&(
            <div className="notice" style={{background:'var(--surface-subtle)',borderColor:'var(--border)',color:'var(--ink)'}}>
              <strong>Current accounting profile ({str(stdAcc.data.templateVersion)})</strong>
              <span>Active accounts: {str(stdAcc.data.activeAccountCount)} · Approved posting rules: {str(stdAcc.data.approvedPostingMapCount)} · CPA validated: {str(stdAcc.data.cpaValidated)}</span>
            </div>
          )}
          <div className="form-stack">
            {c.grant('erp','approve_finance')?(
              <>
                <div className="action-row">
                  <Btn disabled={c.busy} onClick={()=>c.run(()=>erp('standard-accounting-provision',{setupId:uid(),reason:'Initial cafe standard CoA and posting rules'}))}>
                    1. Provision standard café CoA &amp; posting rules
                  </Btn>
                </div>
                <div className="form-stack form-grid-2">
                  <Input label="Accounting year" value={mYear} set={setMYear} inputMode="numeric"/>
                  <Input label="Accounting month (1–12)" value={mMonth} set={setMMonth} inputMode="numeric"/>
                </div>
                <div className="action-row">
                  <Btn disabled={c.busy} onClick={()=>c.run(()=>erp('monthly-period-open',{periodId:uid(),year:Number(mYear),month:Number(mMonth),reason:'Initial open accounting month'}))}>
                    2. Open accounting month
                  </Btn>
                  <button type="button" className="secondary" onClick={()=>setActiveStep(2)}>Continue to Step 2 →</button>
                </div>
              </>
            ):(
              <p role="alert" className="muted">Requires finance approval grant (<code>erp:approve_finance</code>) to provision accounting.</p>
            )}
          </div>
        </Panel>
      )}

      {currentStep===2&&(
        <Panel title="Step 2 · Named staff accounts & branch roles">
          <p className="muted">Create individual named accounts for your Cashier, Barista / Kitchen staff, and Shift Manager. Shared logins and PIN switching are disabled so cash custody and independent approvals remain auditable.</p>
          <div className="rows">
            <div>
              <div><strong>Cashier role</strong><small className="muted">POS sales, shift open/blind count/close, device pairing</small></div>
              <span className="pill">Counter service</span>
            </div>
            <div>
              <div><strong>Barista / Kitchen role</strong><small className="muted">Station-filtered Kitchen Display (BAR / HOT_KITCHEN / PASTRY), accept/prepare/ready</small></div>
              <span className="pill">Preparation</span>
            </div>
            <div>
              <div><strong>Manager / Owner role</strong><small className="muted">Independent shift variance review, GCash clearing confirmation, expenses, menu &amp; inventory</small></div>
              <span className="pill">Independent review</span>
            </div>
          </div>
          <div className="action-row" style={{marginTop:'12px'}}>
            {c.grant('iam','admin')?<a className="primary" href="#/admin">Open Users &amp; roles →</a>:<span className="muted">Requires IAM admin grant.</span>}
            <button type="button" className="secondary" onClick={()=>setActiveStep(3)}>Continue to Step 3 →</button>
          </div>
        </Panel>
      )}

      {currentStep===3&&(
        <Panel title="Step 3 · Counter register, opening float & terminal pairing">
          <p className="muted">Register your counter cash drawer, set the fixed opening float policy cashiers must count when opening a shift, and pair each counter browser device.</p>
          <Freshness q={regAdmin}/>
          <div className="operational-grid">
            <div className="form-stack">
              <h3>1. Counter cash register</h3>
              {enabledRegisters.length>0&&(
                <Table rows={enabledRegisters} cols={[['label','Register label'],['enabled','Enabled']]}/>
              )}
              {c.grant('sales','register.manage')&&regAdmin.data?.qualificationTerminalId?(
                <>
                  <Input label="New register label" value={regLabel} set={setRegLabel} placeholder="Front Counter 01"/>
                  <Btn disabled={c.busy||!regLabel.trim()} onClick={()=>c.run(()=>register(uid(),id(regAdmin.data?.qualificationTerminalId),true,regLabel.trim()))}>
                    Add counter register
                  </Btn>
                </>
              ):<p className="muted">Requires <code>sales:register.manage</code> and an active branch terminal.</p>}
            </div>

            <div className="form-stack">
              <h3>2. Approved fixed opening float</h3>
              {(floatPolicies.data??[]).length>0&&(
                <Table rows={(floatPolicies.data??[]).map(p=>({...p,registerLabel:registerName(enabledRegisters.find(r=>r.drawerId===p.drawerId)??{drawerId:p.drawerId})}))} cols={[['registerLabel','Register'],['amountCentavos','Fixed float',true],['enabled','Enabled']]}/>
              )}
              {c.grant('sales','approve-cash-operation')?(
                <>
                  <Pick label="Register for float policy" rows={enabledRegisters} field="drawerId" display={registerName} value={floatDrawer} set={setFloatDrawer}/>
                  <Input label="Fixed opening float (PHP)" value={floatPhp} set={setFloatPhp} inputMode="decimal" placeholder="2000.00"/>
                  <Input label="Policy reason" value={floatReason} set={setFloatReason}/>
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
                    Save opening float policy
                  </Btn>
                </>
              ):<p className="muted">Requires <code>sales:approve-cash-operation</code> grant.</p>}
            </div>
          </div>
          <div className="action-row" style={{marginTop:'14px'}}>
            <a className="secondary" href="#/devices">Open Terminal custody (pair cashier device) →</a>
            <button type="button" className="secondary" onClick={()=>setActiveStep(4)}>Continue to Step 4 →</button>
          </div>
        </Panel>
      )}

      {currentStep===4&&(
        <div className="thermal-stack">
          <div className="operational-grid">
            <Panel title="Step 4A · Quick add storage location & ingredients">
              <p className="muted">Add storage areas (e.g. Main Bar) and raw ingredients in authoritative base units (<code>g</code>, <code>ml</code>, <code>each</code>).</p>
              <div className="form-stack">
                <Input label="Storage location name" value={locName} set={setLocName} placeholder="Main Bar"/>
                <Btn disabled={c.busy||!locName.trim()||!c.grant('erp','stock_setup')} onClick={()=>{c.run(()=>erp('location',{locationId:uid(),name:locName.trim(),active:true,expectedVersion:null}));setLocName('');}}>
                  Add storage location
                </Btn>
                <hr style={{border:0,borderTop:'1px solid var(--border)',width:'100%'}}/>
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
                <Btn disabled={c.busy||!itemName.trim()||!c.grant('erp','stock_setup')} onClick={()=>{c.run(()=>erp('item',{itemId:uid(),name:itemName.trim(),baseUnit:itemUnit,active:true,expectedVersion:null}));setItemName('');}}>
                  Add ingredient / item
                </Btn>
              </div>
            </Panel>

            <Panel title="Step 4B · Bulk CSV import with dry-run validation">
              <p className="muted">Validate Locations, Stock Items (<code>g</code>, <code>ml</code>, <code>each</code>), or Suppliers/Customers before committing. Zero balances are invented.</p>
              <div className="form-stack">
                <div className="form-stack form-grid-2" style={{marginTop:0}}>
                  <label>Import target
                    <select aria-label="Import target" value={entityKind} onChange={e=>{const k=e.target.value as 'Locations'|'Items'|'Parties';setEntityKind(k);setCsvText(SAMPLE_CSV[k]);setPreview(null);setPreviewErr('');}}>
                      <option value="Locations">Storage Locations (name, active)</option>
                      <option value="Items">Stock Items &amp; Ingredients (name, base_unit, active)</option>
                      <option value="Parties">Suppliers &amp; Customers (name, supplier, customer, active)</option>
                    </select>
                  </label>
                  <label>Duplicate resolution
                    <select aria-label="Duplicate resolution" value={dupStrategy} onChange={e=>setDupStrategy(e.target.value as 'Skip'|'Update'|'Reject')}>
                      <option value="Skip">Skip existing duplicates</option>
                      <option value="Update">Update existing records safely</option>
                      <option value="Reject">Reject entire batch on any duplicate</option>
                    </select>
                  </label>
                </div>
                <div className="action-row">
                  <label>Upload CSV file<input type="file" accept=".csv,text/csv" onChange={e=>void onFileUpload(e)}/></label>
                  <button type="button" className="secondary compact-btn" onClick={()=>{setCsvText(SAMPLE_CSV[entityKind]);setPreview(null);setPreviewErr('');}}>Load sample CSV</button>
                </div>
                <label>CSV data (RFC-4180, max 500 rows)
                  <textarea aria-label="CSV data" rows={5} value={csvText} onChange={e=>{setCsvText(e.target.value);setPreview(null);}}/>
                </label>
                <Input label="Import audit reason" value={commitReason} set={setCommitReason}/>
                <div className="action-row">
                  <Btn disabled={c.busy||previewBusy||!csvText.trim()} onClick={()=>void runDryRun()}>
                    {previewBusy?'Validating…':'1. Run dry-run validation'}
                  </Btn>
                  <Btn disabled={c.busy||!canImport||!preview||Number(preview.errorRows)>0||!commitReason.trim()} onClick={()=>{c.run(()=>erp('onboarding-import-commit',{batchId:uid(),entityKind,csvText,duplicateStrategy:dupStrategy,reason:commitReason.trim()}));}}>
                    2. Commit validated import
                  </Btn>
                </div>
                {previewErr&&<p role="alert" className="notice">{previewErr}</p>}
                {preview&&(
                  <div className="form-stack">
                    <div className="notice" role="status">
                      <strong>Dry-run summary ({str(preview.entityKind)})</strong>
                      <span>Total: {str(preview.totalRows)} · New: {str(preview.newRows)} · Duplicates: {str(preview.duplicateRows)} · Errors: {str(preview.errorRows)}</span>
                    </div>
                    <Table rows={previewRows} cols={[['rowNumber','Row'],['key','Key'],['status','Status'],['message','Validation message']]}/>
                  </div>
                )}
              </div>
            </Panel>
          </div>
          <div className="action-row">
            <button type="button" className="secondary" onClick={()=>setActiveStep(5)}>Continue to Step 5 (Opening stock) →</button>
          </div>
        </div>
      )}

      {currentStep===5&&(
        <Panel title="Step 5 · Opening stock balances & receipt">
          <p className="muted">Prepare each ingredient at its storage location, then record actual opening stock quantities and costs. Moving-weighted-average cost and balanced GL entries are posted automatically.</p>
          <div className="operational-grid">
            <div className="form-stack">
              <h3>1. Prepare stock balance at location</h3>
              <Pick label="Storage location" rows={(locations.data??[]).filter(l=>l.active===true)} field="locationId" display={r=>str(r.name)} value={prepLoc} set={setPrepLoc}/>
              <Pick label="Ingredient / item" rows={(items.data??[]).filter(i=>i.active===true)} field="itemId" display={r=>`${str(r.name)} (${str(r.baseUnit)})`} value={prepItem} set={setPrepItem}/>
              <Btn disabled={c.busy||!prepLoc||!prepItem||stocks.some(s=>s.locationId===prepLoc&&s.itemId===prepItem)||!c.grant('erp','stock_setup')} onClick={()=>c.run(()=>erp('stock-key',{key:{locationId:id(prepLoc),itemId:id(prepItem)}}))}>
                Prepare stock balance
              </Btn>
            </div>
            <div className="form-stack">
              <h3>2. Receive opening stock</h3>
              <Pick label="Stock balance to receive" rows={stocks} field="selection" display={r=>`${str(r.itemName)} · ${str(r.locationName)} (${stockAmount(r.available,baseUnit(items.data,r.itemId))} avail)`} value={recvStockSel} set={setRecvStockSel}/>
              <div className="form-stack form-grid-2" style={{marginTop:0}}>
                <Input label={`Quantity (${baseUnit(items.data,selectedRecvStock?.itemId)??'base unit'})`} value={recvQty} set={setRecvQty} inputMode="decimal" placeholder="1000"/>
                <Input label="Total cost (PHP)" value={recvCost} set={setRecvCost} inputMode="decimal" placeholder="950.00"/>
              </div>
              <Input label="Business date" type="date" value={recvDay} set={setRecvDay}/>
              <Btn
                disabled={c.busy||!selectedRecvStock||!recvQty.trim()||!recvCost.trim()||!recvDay||!c.grant('erp','execute')}
                onClick={()=>{
                  if(!selectedRecvStock)return;
                  c.run(()=>erp('receive',{
                    key:{locationId:id(selectedRecvStock.locationId),itemId:id(selectedRecvStock.itemId)},
                    quantity:quantity(recvQty.trim()),
                    costCentavos:cents(recvCost.trim()),
                    expectedVersion:version(selectedRecvStock.version),
                    businessDate:businessDate(recvDay),
                  }));
                  setRecvQty('');setRecvCost('');
                }}
              >
                Receive opening stock
              </Btn>
            </div>
          </div>
          {stocks.length>0&&(
            <Table rows={stocks} cols={[['itemName','Ingredient'],['locationName','Location'],['onHand','On hand'],['available','Available'],['valueCentavos','Value',true]]} displayCell={(r,k)=>k==='onHand'||k==='available'?stockAmount(r[k],baseUnit(items.data,r.itemId)):undefined}/>
          )}
          <div className="action-row" style={{marginTop:'12px'}}>
            <button type="button" className="secondary" onClick={()=>setActiveStep(6)}>Continue to Step 6 (Menu &amp; recipes) →</button>
          </div>
        </Panel>
      )}

      {currentStep===6&&(
        <div className="thermal-stack">
          <AddProductWizard c={c} stocks={stocks} recipes={recipes.data??[]} items={items.data??[]} locations={locations.data??[]}/>
          <Panel title="Step 6 · Menu products & recipes">
            <p className="muted">Publish packaged products, recipe-driven drinks (deducting real ingredients), or non-stock services with kitchen station routing.</p>
            <Table
              rows={(catalog.data??[]).map(r=>({...r,locationName:locLabel(r.locationId)}))}
              cols={[['description','Product'],['unitCentavos','Price',true],['stockStrategy','Strategy'],['locationName','Location'],['enabled','Live']]}
            />
            <div className="action-row" style={{marginTop:'12px'}}>
              <a className="secondary" href="#/menu">Open full Menu &amp; products workspace →</a>
              <button type="button" className="secondary" onClick={()=>setActiveStep(7)}>Continue to Step 7 (Verify readiness) →</button>
            </div>
          </Panel>
        </div>
      )}

      {currentStep===7&&(
        <Panel title="Step 7 · Server-verified branch readiness">
          <p className="muted">Live persisted configuration checks for this branch. No readiness is assumed until confirmed by the server.</p>
          <Freshness q={readiness}/>
          {readiness.data?(
            <>
              <p role={readiness.data.configurationReady?'status':'alert'}>
                <strong>Core configuration ready:</strong> {readiness.data.configurationReady?'Yes — ready for test sale':'Not yet — complete pending checks below'}
              </p>
              <Table rows={checks} cols={[['label','Check'],['ready','Ready'],['actualCount','Count'],['detail','Detail']]}/>
              {typeof readiness.data.limitation==='string'&&<p className="muted">{readiness.data.limitation}</p>}
              <div className="action-row" style={{marginTop:'12px'}}>
                <a className="primary" href="#/pos">Open Point of Sale →</a>
                <a className="secondary" href="#/kitchen">Open Kitchen Display →</a>
                <a className="secondary" href="#/menu">Open Menu &amp; Products →</a>
              </div>
            </>
          ):<Loading q={readiness}/>}
        </Panel>
      )}
    </div>
  );
}
