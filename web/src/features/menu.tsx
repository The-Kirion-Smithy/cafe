import {businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useMemo,useState} from 'react';
import {reason} from '../iam';
import {execute,erp,read,uid,id,cents,quantity,money,type Row} from '../qualification-api';
import {WorkspaceTabs} from '../ui/Tabs';
import {Dialog} from '../ui/Dialog';
import {useRead,useErpPages,rowId,Panel,Freshness,MoreRecords,Input,Pick,Btn,Loading,Table,str,baseUnit,stockAmount,projectionLabel} from '../qualification-shared';
import type {Context} from '../qualification-shared';

const CATEGORIES=['Espresso & Coffee','Non-Coffee & Tea','Pastries & Bakery','Food & Sandwiches','Beans & Merchandise','Services'];
const STATIONS=[
  {id:'BAR',label:'BAR (Espresso / Cold Bar)'},
  {id:'HOT_KITCHEN',label:'HOT_KITCHEN (Hot Food)'},
  {id:'PASTRY',label:'PASTRY (Bakery & Cold)'},
  {id:'EXPO',label:'EXPO (Counter / Pack)'},
] as const;

type StockStrategyMode='recipe_driven'|'packaged_tracked'|'non_stock_service';

type DraftProgress={
  variantId:string;
  currentRevisionId:string|null;
  recipeVersionId:string|null;
  draftCreated:boolean;
  labelDone:boolean;
  channelDone:boolean;
  recipeBound:boolean;
  strategyDone:boolean;
  enabledDone:boolean;
  failedStep?:string;
};

const stockRowId=(r:Row)=>id(r.locationId)+'/'+id(r.itemId);
const keyOf=(r:Row)=>({locationId:id(r.locationId),itemId:id(r.itemId)});
const strategyLabel=(value:unknown)=>value==='recipe_driven'?'Recipe-driven':value==='packaged_tracked'?'Packaged stock':value==='non_stock_service'?'Non-stock service':'Packaged stock';

export type DraftResumeTarget={
  seq:number;
  variantId:string;
  revisionId:string;
  description:string;
  unitCentavos:number;
  locationId:string;
  itemId:string;
  unitsPerItem:number;
  recipeVersionId:string|null;
  strategy:StockStrategyMode;
  existingRecipeVersionId:string;
  label:Row|null;
  policy:Row|null;
  hasExplicitStrategy:boolean;
};

export function AddProductWizard({
  c,
  stocks,
  recipes,
  items,
  locations,
  defaultOpen=false,
  resumeTarget=null,
  onClearResume,
}:{
  c:Context;
  stocks:Row[];
  recipes:Row[];
  items:Row[];
  locations:Row[];
  defaultOpen?:boolean;
  resumeTarget?:DraftResumeTarget|null;
  onClearResume?:()=>void;
}){
  const [open,setOpen]=useState(defaultOpen);
  const [busy,setBusy]=useState(false);
  const [err,setErr]=useState('');
  const [statusMsg,setStatusMsg]=useState('');

  // Core product details
  const [strategy,setStrategy]=useState<StockStrategyMode>('recipe_driven');
  const [prodName,setProdName]=useState('');
  const [category,setCategory]=useState('Espresso & Coffee');
  const [size,setSize]=useState('16oz Iced');
  const [pricePhp,setPricePhp]=useState('165.00');
  const [sku,setSku]=useState('');
  const [barcode,setBarcode]=useState('');
  const [station,setStation]=useState('BAR');
  const [chCounter,setChCounter]=useState(true);
  const [chDineIn,setChDineIn]=useState(true);
  const [chTakeout,setChTakeout]=useState(true);
  const [chDelivery,setChDelivery]=useState(true);

  // Packaged mode
  const [stockSel,setStockSel]=useState('');
  const [unitsPer,setUnitsPer]=useState('1');

  // Recipe-driven mode
  const [sellLocation,setSellLocation]=useState('');
  const [recipeMode,setRecipeMode]=useState<'existing'|'inline'>('inline');
  const [existingRecipeVer,setExistingRecipeVer]=useState('');
  const [inlineRecipeName,setInlineRecipeName]=useState('');
  const [inlineYield,setInlineYield]=useState('1');
  const [inlineInc,setInlineInc]=useState('1');
  const [ingPick,setIngPick]=useState('');
  const [ingQty,setIngQty]=useState('');
  const [inlineLines,setInlineLines]=useState<{itemId:string;quantity:number}[]>([]);

  // Resumable publish state (prevents duplicate variants or sellable incomplete orphans!)
  const [progress,setProgress]=useState<DraftProgress|null>(null);

  useEffect(()=>{
    if(!resumeTarget)return;
    const lbl=resumeTarget.label;
    const pol=resumeTarget.policy;
    const m=/^(.*)\s+\(([^)]+)\)$/.exec(resumeTarget.description);
    setStrategy(resumeTarget.strategy);
    setProdName(lbl?str(lbl.productName):(m?m[1]:resumeTarget.description));
    setCategory(lbl?str(lbl.category):'Espresso & Coffee');
    setSize(lbl?str(lbl.size):(m?m[2]:'Regular'));
    setPricePhp((resumeTarget.unitCentavos/100).toFixed(2));
    setSku(lbl&&lbl.sku?str(lbl.sku):'');
    setBarcode(lbl&&lbl.barcode?str(lbl.barcode):'');
    setStation(pol?str(pol.kitchenStation):'BAR');
    setChCounter(pol?pol.counterEnabled!==false:true);
    setChDineIn(pol?pol.dineInEnabled!==false:true);
    setChTakeout(pol?pol.takeoutEnabled!==false:true);
    setChDelivery(pol?pol.deliveryEnabled!==false:true);
    setSellLocation(resumeTarget.locationId);
    setStockSel(`${resumeTarget.locationId}/${resumeTarget.itemId}`);
    setUnitsPer(String(resumeTarget.unitsPerItem||1));
    setRecipeMode(resumeTarget.existingRecipeVersionId?'existing':'inline');
    setExistingRecipeVer(resumeTarget.existingRecipeVersionId);
    setErr('');
    setStatusMsg(`Resumed persisted disabled draft ${resumeTarget.variantId} (no duplicate recipe or variant will be created).`);
    setProgress({
      variantId:resumeTarget.variantId,
      currentRevisionId:resumeTarget.revisionId,
      recipeVersionId:resumeTarget.recipeVersionId,
      draftCreated:true,
      labelDone:!!lbl,
      channelDone:!!pol,
      recipeBound:!!resumeTarget.recipeVersionId,
      strategyDone:resumeTarget.hasExplicitStrategy,
      enabledDone:false,
    });
    setOpen(true);
  },[resumeTarget]);

  if(!qualification||!c.grant('erp','catalog_write'))return null;

  const activeLocations=locations.filter(l=>l.active===true);
  const activeItems=items.filter(i=>i.active===true);
  const chosenLocationId=sellLocation||(activeLocations.length===1?str(activeLocations[0].locationId):'');
  const canBindRecipe=c.grant('sales','recipe.manage');

  const selectedExistingRecipe=recipes.find(r=>str(r.versionId)===existingRecipeVer);
  const recipeIngredientIds=useMemo(()=>{
    if(strategy!=='recipe_driven')return [] as string[];
    if(recipeMode==='existing'){
      const ings=Array.isArray(selectedExistingRecipe?.ingredients)?selectedExistingRecipe.ingredients as Row[]:[];
      return ings.map(x=>str(x.itemId)).filter(Boolean);
    }
    return inlineLines.map(x=>x.itemId);
  },[strategy,recipeMode,selectedExistingRecipe,inlineLines]);

  const missingBalances=useMemo(()=>{
    if(!chosenLocationId||!recipeIngredientIds.length)return [] as string[];
    return recipeIngredientIds.filter(iid=>!stocks.some(s=>str(s.locationId)===chosenLocationId&&str(s.itemId)===iid));
  },[chosenLocationId,recipeIngredientIds,stocks]);

  const itemLabel=(itemId:string)=>{
    const found=items.find(x=>str(x.itemId)===itemId);
    return found?`${str(found.name)} (${str(found.baseUnit)})`:itemId;
  };

  function resetDraft(){
    setProgress(null);
    setErr('');
    setStatusMsg('');
    onClearResume?.();
  }

  function addInlineIngredient(){
    setErr('');
    try{
      if(!ingPick)throw Error('Select an active ingredient first.');
      const q=quantity(ingQty.trim());
      if(inlineLines.some(l=>l.itemId===ingPick)){
        setInlineLines(prev=>prev.map(l=>l.itemId===ingPick?{...l,quantity:q}:l));
      }else{
        setInlineLines(prev=>[...prev,{itemId:id(ingPick),quantity:q}]);
      }
      setIngPick('');
      setIngQty('');
    }catch(e){setErr(e instanceof Error?e.message:'Invalid ingredient quantity');}
  }

  async function prepareMissingBalances(){
    if(!chosenLocationId||!missingBalances.length)return;
    setBusy(true);setErr('');setStatusMsg('');
    try{
      for(const iid of missingBalances){
        await execute(c.branch,erp('stock-key',{key:{locationId:id(chosenLocationId),itemId:id(iid)}}));
      }
      setStatusMsg(`Prepared ${missingBalances.length} missing ingredient stock balance(s).`);
      c.refresh();
    }catch(e){setErr(reason(e));}
    finally{setBusy(false);}
  }

  async function submit(){
    setErr('');setStatusMsg('');
    // Strict upfront validation BEFORE any server mutation
    try{
      if(!prodName.trim())throw Error('Product name is required.');
      const priceCentavos=cents(pricePhp.trim());
      if(priceCentavos<=0)throw Error('Selling price must be greater than PHP 0.00.');
      if(!chCounter&&!chDineIn&&!chTakeout&&!chDelivery)throw Error('Enable at least one sales channel.');

      let anchorKey:{locationId:string;itemId:string};
      let unitsPerItem=1;

      if(strategy==='recipe_driven'){
        // NEVER silently skip recipe binding on missing grant!
        if(!canBindRecipe)throw Error('Recipe-driven products require the owner sales:recipe.manage grant. No catalog item was created.');
        if(!chosenLocationId)throw Error('Select the selling location where recipe ingredients are stocked.');
        if(recipeMode==='existing'&&!existingRecipeVer)throw Error('Select an existing published recipe or switch to Build recipe inline.');
        if(recipeMode==='inline'&&inlineLines.length===0)throw Error('Add at least one ingredient to the recipe before publishing.');
        if(missingBalances.length>0)throw Error('Prepare stock balances for all recipe ingredients at the selected selling location before publishing.');
        const firstIngId=recipeIngredientIds[0];
        const anchorRow=stocks.find(s=>str(s.locationId)===chosenLocationId&&str(s.itemId)===firstIngId);
        if(!anchorRow)throw Error('Selected location is missing a stock balance for the primary recipe ingredient.');
        anchorKey=keyOf(anchorRow);
      }else if(strategy==='packaged_tracked'){
        const selStock=stocks.find(s=>s.selection===stockSel);
        if(!selStock)throw Error('Select a backing stock balance for this packaged product.');
        anchorKey=keyOf(selStock);
        unitsPerItem=quantity(unitsPer.trim()||'1');
      }else{
        // non_stock_service: server skips all stock reservation/deduction, but platform menu join needs an active location stock anchor
        const locStocks=chosenLocationId?stocks.filter(s=>str(s.locationId)===chosenLocationId):stocks;
        if(locStocks.length===0)throw Error('Prepare at least one active location stock record before publishing a non-stock service.');
        anchorKey=keyOf(locStocks[0]);
      }

      setBusy(true);
      const description=`${prodName.trim()} (${size.trim()||'Regular'})`;
      const state:DraftProgress=progress?{
        ...progress,
        recipeVersionId:progress.recipeVersionId??(strategy==='recipe_driven'&&recipeMode==='existing'?id(existingRecipeVer):null),
        recipeBound:strategy!=='recipe_driven'||progress.recipeBound,
        strategyDone:strategy==='packaged_tracked'||progress.strategyDone,
      }:{
        variantId:uid(),
        currentRevisionId:null,
        recipeVersionId:strategy==='recipe_driven'&&recipeMode==='existing'?id(existingRecipeVer):null,
        draftCreated:false,
        labelDone:false,
        channelDone:false,
        recipeBound:strategy!=='recipe_driven',
        strategyDone:strategy==='packaged_tracked',
        enabledDone:false,
      };
      setProgress({...state});

      // Step 1: Publish inline recipe if needed
      if(strategy==='recipe_driven'&&recipeMode==='inline'&&!state.recipeVersionId){
        try{
          const rVer=uid();
          await execute(c.branch,erp('recipe-version',{
            recipeId:uid(),
            versionId:rVer,
            description:(inlineRecipeName.trim()||`${prodName.trim()} ${size.trim()} Recipe`).trim(),
            minimumSaleIncrement:quantity(inlineInc.trim()||'1'),
            yield:quantity(inlineYield.trim()||'1'),
            ingredients:inlineLines,
          }));
          state.recipeVersionId=rVer;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 1 (Publish recipe): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 2: Create DISABLED draft variant first (never leaves an incomplete sellable orphan!)
      if(!state.draftCreated){
        try{
          const rev1=uid();
          await execute(c.branch,erp('catalog-variant',{
            variantId:state.variantId,
            expectedRevisionId:null,
            revisionId:rev1,
            description,
            unitCentavos:priceCentavos,
            key:anchorKey,
            unitsPerItem,
            enabled:false,
          }));
          state.currentRevisionId=rev1;
          state.draftCreated=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 2 (Create draft variant): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 3: Publish menu label (product name, category, size, optional SKU/barcode)
      if(!state.labelDone){
        try{
          await execute(c.branch,erp('menu-label',{
            revisionId:uid(),
            variantId:state.variantId,
            expectedRevisionId:null,
            productName:prodName.trim(),
            category:category.trim()||'Espresso & Coffee',
            size:size.trim()||'Regular',
            sku:sku.trim()||null,
            barcode:barcode.trim()||null,
          }));
          state.labelDone=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 3 (Menu label): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 4: Publish channel policy & authoritative kitchen station (FIXES F03!)
      if(!state.channelDone){
        try{
          await execute(c.branch,erp('channel-policy',{
            revisionId:uid(),
            variantId:state.variantId,
            expectedRevisionId:null,
            counterEnabled:chCounter,
            dineInEnabled:chDineIn,
            takeoutEnabled:chTakeout,
            deliveryEnabled:chDelivery,
            kitchenStation:station,
          }));
          state.channelDone=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 4 (Kitchen station & channels): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 5: Bind published recipe to draft variant (owner sales:recipe.manage enforced by server)
      if(strategy==='recipe_driven'&&!state.recipeBound){
        try{
          const bindRev=uid();
          await execute(c.branch,{
            module:'sales',
            path:'recipe-bindings/'+id(state.variantId),
            method:'PUT',
            body:{
              key:uid(),
              sourceId:bindRev,
              expectedRevisionId:id(state.currentRevisionId),
              revisionId:bindRev,
              recipeVersionId:id(state.recipeVersionId),
            },
          });
          state.currentRevisionId=bindRev;
          state.recipeBound=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 5 (Bind recipe): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 6: Publish explicit stock strategy when recipe_driven or non_stock_service
      if(strategy!=='packaged_tracked'&&!state.strategyDone){
        try{
          await execute(c.branch,erp('variant-strategy',{
            revisionId:uid(),
            variantId:state.variantId,
            expectedRevisionId:null,
            strategy,
            reason:`Guided menu publish (${strategy})`,
          }));
          state.strategyDone=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 6 (Stock strategy): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Step 7: Final Atomic Enable — only now does the product appear on POS!
      if(!state.enabledDone){
        try{
          const enableRev=uid();
          await execute(c.branch,erp('catalog-variant',{
            variantId:state.variantId,
            expectedRevisionId:id(state.currentRevisionId),
            revisionId:enableRev,
            description,
            unitCentavos:priceCentavos,
            key:anchorKey,
            unitsPerItem,
            enabled:true,
          }));
          state.currentRevisionId=enableRev;
          state.enabledDone=true;
          state.failedStep=undefined;
          setProgress({...state});
        }catch(e){
          state.failedStep='Step 7 (Enable for POS): '+reason(e);
          setProgress({...state});
          throw e;
        }
      }

      // Success: clear draft state and refresh live data
      setProgress(null);
      onClearResume?.();
      setProdName('');
      setSku('');
      setBarcode('');
      setInlineLines([]);
      setInlineRecipeName('');
      setOpen(false);
      c.refresh();
    }catch(e){
      setErr(e instanceof Error?e.message:reason(e));
    }finally{
      setBusy(false);
    }
  }

  return <>
    <div className="panel compact-notice">
      <div className="panel-head" style={{marginBottom:0}}>
        <div>
          <strong>Guided product publishing</strong>
          <span className="muted"> — Create packaged, recipe-driven, or non-stock menu products with kitchen station routing and atomic enablement.</span>
        </div>
        <Btn disabled={c.busy} onClick={()=>{resetDraft();setOpen(true);}}>+ Add menu product</Btn>
      </div>
    </div>

    <Dialog
      open={open}
      onClose={()=>{if(!busy)setOpen(false);}}
      title="Add sellable menu product"
      subtitle="Creates a disabled draft first, binds label, kitchen station & recipe, then enables atomically on POS"
      variant="drawer-right"
      size="lg"
    >
      <div className="form-stack" style={{marginTop:0}}>
        {err&&<div role="alert" className="notice" style={{marginBottom:0}}><strong>Unable to complete publish</strong><span>{err}</span></div>}
        {statusMsg&&<div role="status" className="notice" style={{marginBottom:0,background:'var(--ok-bg)',color:'var(--ok-ink)',borderColor:'#93bda6'}}>{statusMsg}</div>}

        <div role="group" aria-label="Product stock strategy" className="action-row">
          {([
            ['recipe_driven','Recipe-driven drink / dish'],
            ['packaged_tracked','Packaged / direct stock'],
            ['non_stock_service','Non-stock service'],
          ] as [StockStrategyMode,string][]).map(([val,lbl])=>(
            <button
              key={val}
              type="button"
              disabled={busy||!!progress?.recipeBound||!!progress?.strategyDone}
              className={strategy===val?'primary compact-btn':'secondary compact-btn'}
              aria-pressed={strategy===val}
              onClick={()=>{setStrategy(val);setErr('');}}
            >
              {lbl}
            </button>
          ))}
        </div>

        {strategy==='recipe_driven'&&!canBindRecipe&&(
          <div role="alert" className="notice" style={{marginBottom:0}}>
            <strong>Owner recipe-binding grant required</strong>
            <span>Publishing a recipe-driven product requires <code>sales:recipe.manage</code>. Recipe binding is never skipped silently.</span>
          </div>
        )}

        <Input label="Product name (e.g. Spanish Latte)" value={prodName} set={setProdName} placeholder="Spanish Latte"/>

        <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <label>Category
            <select aria-label="Category" value={category} onChange={e=>setCategory(e.target.value)}>
              {CATEGORIES.map(cat=><option key={cat} value={cat}>{cat}</option>)}
            </select>
          </label>
          <Input label="Variant / size (e.g. 16oz Iced)" value={size} set={setSize} placeholder="16oz Iced"/>
        </div>

        <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <Input label="Selling price (PHP)" value={pricePhp} set={setPricePhp} inputMode="decimal" placeholder="165.00"/>
          <label>Kitchen station
            <select aria-label="Kitchen station" value={station} onChange={e=>setStation(e.target.value)}>
              {STATIONS.map(st=><option key={st.id} value={st.id}>{st.label}</option>)}
            </select>
          </label>
        </div>

        <div className="form-stack form-grid-2" style={{marginTop:0}}>
          <Input label="SKU (optional)" value={sku} set={setSku} placeholder="SL-16OZ"/>
          <Input label="Barcode (optional)" value={barcode} set={setBarcode} placeholder="4800016501"/>
        </div>

        <div className="action-row" role="group" aria-label="Allowed order channels">
          <label><input type="checkbox" checked={chCounter} onChange={e=>setChCounter(e.target.checked)}/> Counter</label>
          <label><input type="checkbox" checked={chDineIn} onChange={e=>setChDineIn(e.target.checked)}/> Dine-in</label>
          <label><input type="checkbox" checked={chTakeout} onChange={e=>setChTakeout(e.target.checked)}/> Takeout</label>
          <label><input type="checkbox" checked={chDelivery} onChange={e=>setChDelivery(e.target.checked)}/> Delivery</label>
        </div>

        {strategy==='recipe_driven'&&(
          <div className="review-confirm-box" style={{marginTop:'4px'}}>
            <h3>Recipe &amp; ingredient consumption</h3>
            <p className="muted" style={{margin:'0 0 8px'}}>No fake packaged stock item is needed. Checkout deducts each listed ingredient at the selling location.</p>
            <div className="form-stack" style={{marginTop:0}}>
              <Pick
                label="Selling stock location"
                rows={activeLocations}
                field="locationId"
                display={r=>str(r.name)}
                value={chosenLocationId}
                set={setSellLocation}
              />
              <div className="action-row">
                <button type="button" className={recipeMode==='inline'?'primary compact-btn':'secondary compact-btn'} disabled={busy||!!progress?.recipeVersionId} onClick={()=>setRecipeMode('inline')}>Build recipe inline</button>
                <button type="button" className={recipeMode==='existing'?'primary compact-btn':'secondary compact-btn'} disabled={busy||!!progress?.recipeVersionId} onClick={()=>setRecipeMode('existing')}>Use existing recipe ({recipes.length})</button>
              </div>

              {recipeMode==='existing'?(
                <label>Published recipe
                  <select aria-label="Published recipe" value={existingRecipeVer} disabled={busy||!!progress?.recipeVersionId} onChange={e=>setExistingRecipeVer(e.target.value)}>
                    <option value="">Select published recipe…</option>
                    {recipes.map(r=><option key={str(r.versionId)} value={str(r.versionId)}>{str(r.description)} (yield {str(r.yield)})</option>)}
                  </select>
                </label>
              ):(
                <div className="form-stack" style={{marginTop:0}}>
                  <Input label="Recipe name (optional)" value={inlineRecipeName} set={setInlineRecipeName} placeholder="Spanish Latte 16oz Recipe"/>
                  <div className="form-stack form-grid-2" style={{marginTop:0}}>
                    <Input label="Recipe yield" value={inlineYield} set={setInlineYield} inputMode="decimal"/>
                    <Input label="Min sale increment" value={inlineInc} set={setInlineInc} inputMode="decimal"/>
                  </div>
                  <div className="form-stack form-grid-2" style={{marginTop:0}}>
                    <Pick label="Add ingredient" rows={activeItems} field="itemId" display={r=>`${str(r.name)} (${str(r.baseUnit)})`} value={ingPick} set={setIngPick}/>
                    <Input label={`Qty (${baseUnit(items,ingPick)??'base unit'})`} value={ingQty} set={setIngQty} inputMode="decimal" placeholder="18"/>
                  </div>
                  <button type="button" className="secondary compact-btn" disabled={busy||!ingPick||!ingQty.trim()} onClick={addInlineIngredient}>+ Add ingredient to recipe</button>
                  {inlineLines.length>0&&(
                    <div className="picker-list">
                      {inlineLines.map(line=>(
                        <div className="picker-row" key={line.itemId} style={{justifyContent:'space-between'}}>
                          <span><strong>{itemLabel(line.itemId)}</strong> — {stockAmount(line.quantity,baseUnit(items,line.itemId))}</span>
                          <button type="button" className="secondary compact-btn" disabled={busy||!!progress?.recipeVersionId} onClick={()=>setInlineLines(prev=>prev.filter(x=>x.itemId!==line.itemId))}>Remove</button>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}

              {missingBalances.length>0&&(
                <div className="notice" style={{marginBottom:0}}>
                  <strong>Missing stock balances at selected location</strong>
                  <span>{missingBalances.map(itemLabel).join(', ')}</span>
                  {c.grant('erp','stock_setup')&&(
                    <Btn className="secondary compact-btn" disabled={busy} onClick={()=>void prepareMissingBalances()}>
                      Prepare {missingBalances.length} missing balance(s)
                    </Btn>
                  )}
                </div>
              )}
            </div>
          </div>
        )}

        {strategy==='packaged_tracked'&&(
          <div className="form-stack" style={{marginTop:0}}>
            <Pick
              label="Backing stock balance"
              rows={stocks}
              field="selection"
              display={r=>`${str(r.itemName)} · ${str(r.locationName)} (${str(baseUnit(items,r.itemId)??'unit')})`}
              value={stockSel}
              set={setStockSel}
            />
            <Input label="Stock units deducted per sale" value={unitsPer} set={setUnitsPer} inputMode="decimal"/>
          </div>
        )}

        {strategy==='non_stock_service'&&(
          <div className="notice" style={{marginBottom:0}}>
            <strong>Non-stock service strategy</strong>
            <span>Checkout reserves and consumes zero inventory. Pick the branch location where this service is offered.</span>
            <Pick label="Service branch location" rows={activeLocations} field="locationId" display={r=>str(r.name)} value={chosenLocationId} set={setSellLocation}/>
          </div>
        )}

        {progress&&(
          <div className="notice" role="status" style={{marginBottom:0}}>
            <strong>Publish progress (draft protected — not live on POS until enabled)</strong>
            <span>
              {strategy==='recipe_driven'&&recipeMode==='inline'?(progress.recipeVersionId?'1. Recipe ✓ · ':'1. Recipe … · '):''}
              {progress.draftCreated?'Draft variant ✓':'Draft variant …'} · {progress.labelDone?'Label ✓':'Label …'} · {progress.channelDone?'Station ✓':'Station …'}
              {strategy==='recipe_driven'?(progress.recipeBound?' · Recipe bound ✓':' · Recipe bound …'):''}
              {progress.enabledDone?' · Live on POS ✓':' · Enable pending'}
            </span>
            {progress.failedStep&&<span className="field-error">{progress.failedStep}</span>}
          </div>
        )}

        <div className="action-row">
          <Btn
            className="primary pos-full-btn"
            disabled={
              busy||c.busy||!prodName.trim()||!pricePhp.trim()||
              (strategy==='recipe_driven'&&(!canBindRecipe||!chosenLocationId||missingBalances.length>0||(recipeMode==='existing'?!existingRecipeVer:inlineLines.length===0)))||
              (strategy==='packaged_tracked'&&!stockSel)
            }
            onClick={()=>void submit()}
          >
            {busy?'Publishing product…':progress?'Resume & finish publish':'Publish product to POS'}
          </Btn>
        </div>
      </div>
    </Dialog>
  </>;
}

export function MenuWorkspace(c:Context){
  const catalog=useErpPages(c,'catalog','catalog_read',rowId('variantId'));
  const recipes=useErpPages(c,'recipes','catalog_read',rowId('versionId'));
  const items=useErpPages(c,'items','stock_read',rowId('itemId'));
  const locations=useErpPages(c,'locations','stock_read',rowId('locationId'));
  const stock=useErpPages(c,'stock','stock_read',stockRowId);
  const channelPolicies=useRead<Row[]>(c,'erp',qualification?'channel-policies?limit=100&offset=0':'','catalog_read');
  const variantStrategies=useRead<Row[]>(c,'erp',qualification?'variant-strategies?limit=100&offset=0':'','catalog_read');
  const [tab,setTab]=useState('products');
  const [search,setSearch]=useState('');
  const [statusFilter,setStatusFilter]=useState('All');
  const [stationEdit,setStationEdit]=useState<{variantId:string;description:string;priorRev:string|null;station:string;counter:boolean;dineIn:boolean;takeout:boolean;delivery:boolean}|null>(null);
  const [resumeDraft,setResumeDraft]=useState<DraftResumeTarget|null>(null);
  const [resumeBusy,setResumeBusy]=useState(false);

  const itemLabel=(v:unknown)=>str(items.data?.find(x=>x.itemId===v)?.name??v);
  const locLabel=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
  const stocks:Row[]=(stock.data??[]).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId),itemName:itemLabel(r.itemId),locationName:locLabel(r.locationId)}));

  const policyMap=useMemo(()=>{
    const map=new Map<string,Row>();
    for(const p of channelPolicies.data??[]){
      map.set(str(p.variantId),p);
    }
    return map;
  },[channelPolicies.data]);

  const strategyMap=useMemo(()=>{
    const map=new Map<string,Row>();
    for(const s of variantStrategies.data??[]){
      map.set(str(s.variantId),s);
    }
    return map;
  },[variantStrategies.data]);

  async function startResumeDraft(r:Row){
    setResumeBusy(true);
    try{
      const variantId=id(r.variantId);
      const [label,freshRecipes,freshPolicies,freshStrategies]=await Promise.all([
        read<Row|null>(c.branch,'erp','menu-label/'+variantId).catch(()=>null),
        recipes.data?Promise.resolve(recipes.data):read<Row[]>(c.branch,'erp','recipes?limit=100&offset=0').catch(()=>[] as Row[]),
        channelPolicies.data?Promise.resolve(channelPolicies.data):read<Row[]>(c.branch,'erp','channel-policies?limit=100&offset=0').catch(()=>[] as Row[]),
        variantStrategies.data?Promise.resolve(variantStrategies.data):read<Row[]>(c.branch,'erp','variant-strategies?limit=100&offset=0').catch(()=>[] as Row[]),
      ]);
      const pol=freshPolicies.find(p=>str(p.variantId)===variantId)??null;
      const explicitStrat=freshStrategies.find(s=>str(s.variantId)===variantId);
      const recipeList=freshRecipes;
      const boundRecipeId=r.recipeVersionId?str(r.recipeVersionId):null;
      const inferredStrategy:StockStrategyMode=
        explicitStrat?.strategy==='non_stock_service'||r.stockStrategy==='non_stock_service'?'non_stock_service':
        explicitStrat?.strategy==='recipe_driven'||r.stockStrategy==='recipe_driven'||boundRecipeId||(recipeList.length>0&&Number(r.unitsPerItem)===1)?'recipe_driven':
        'packaged_tracked';
      const existingRecipeVersionId=boundRecipeId||(inferredStrategy==='recipe_driven'&&recipeList.length===1?str(recipeList[0].versionId):'');
      setResumeDraft({
        seq:Date.now(),
        variantId,
        revisionId:id(r.revisionId),
        description:str(r.description),
        unitCentavos:Number(r.unitCentavos),
        locationId:id(r.locationId),
        itemId:id(r.itemId),
        unitsPerItem:Number(r.unitsPerItem)||1,
        recipeVersionId:boundRecipeId,
        strategy:inferredStrategy,
        existingRecipeVersionId,
        label,
        policy:pol,
        hasExplicitStrategy:!!explicitStrat,
      });
    }finally{
      setResumeBusy(false);
    }
  }

  const enrichedCatalog:Row[]=(catalog.data??[]).map((r):Row=>{
    const pol=policyMap.get(str(r.variantId));
    return {
      ...r,
      kitchenStation:pol?str(pol.kitchenStation):'UNASSIGNED',
      locationName:locLabel(r.locationId),
      strategyText:strategyLabel(r.stockStrategy),
      availabilityText:projectionLabel(r.availabilityStatus),
    };
  }).filter(r=>{
    const matchQ=!search.trim()||`${str(r.description)} ${str(r.kitchenStation)} ${str(r.strategyText)}`.toLowerCase().includes(search.trim().toLowerCase());
    const matchStatus=statusFilter==='All'||(statusFilter==='Enabled'?r.enabled===true:r.enabled===false);
    return matchQ&&matchStatus;
  });

  function toggleEnabled(r:Row){
    c.run(()=>erp('catalog-variant',{
      variantId:id(r.variantId),
      expectedRevisionId:id(r.revisionId),
      revisionId:uid(),
      description:str(r.description),
      unitCentavos:Number(r.unitCentavos),
      key:{locationId:id(r.locationId),itemId:id(r.itemId)},
      unitsPerItem:Number(r.unitsPerItem)||1,
      enabled:!(r.enabled===true),
    }));
  }

  function saveStationPolicy(){
    if(!stationEdit)return;
    c.run(()=>erp('channel-policy',{
      revisionId:uid(),
      variantId:id(stationEdit.variantId),
      expectedRevisionId:stationEdit.priorRev?id(stationEdit.priorRev):null,
      counterEnabled:stationEdit.counter,
      dineInEnabled:stationEdit.dineIn,
      takeoutEnabled:stationEdit.takeout,
      deliveryEnabled:stationEdit.delivery,
      kitchenStation:stationEdit.station,
    }));
    setStationEdit(null);
  }

  const tabs=[
    {
      id:'products',
      label:'Menu products',
      badge:catalog.data?.length,
      content:(
        <div className="thermal-stack">
          <AddProductWizard c={c} stocks={stocks} recipes={recipes.data??[]} items={items.data??[]} locations={locations.data??[]} resumeTarget={resumeDraft} onClearResume={()=>setResumeDraft(null)}/>
          <Panel title="Sellable menu products & station routing">
            <Freshness q={catalog}/>
            <MoreRecords label="Menu variants" q={catalog} busy={c.busy}/>
            <div className="form-stack form-grid-2">
              <Input label="Search products or stations" value={search} set={setSearch} placeholder="Spanish Latte, BAR, Pastry…"/>
              <label>Status filter
                <select aria-label="Status filter" value={statusFilter} onChange={e=>setStatusFilter(e.target.value)}>
                  <option value="All">All products</option>
                  <option value="Enabled">Enabled (live on POS)</option>
                  <option value="Disabled">Paused / draft</option>
                </select>
              </label>
            </div>
            {catalog.data?(
              <Table
                rows={enrichedCatalog}
                cols={[
                  ['description','Product & variant'],
                  ['unitCentavos','Price',true],
                  ['strategyText','Stock strategy'],
                  ['kitchenStation','Kitchen station'],
                  ['locationName','Stock location'],
                  ['availabilityText','POS availability'],
                  ['enabled','Live'],
                ]}
                action={c.grant('erp','catalog_write')?r=>{
                  const pol=policyMap.get(str(r.variantId));
                  return (
                    <div className="action-row">
                      {r.enabled!==true&&(
                        <button
                          type="button"
                          className="primary compact-btn"
                          disabled={c.busy||resumeBusy}
                          onClick={()=>void startResumeDraft(r)}
                        >
                          Resume draft
                        </button>
                      )}
                      <button
                        type="button"
                        className="secondary compact-btn"
                        disabled={c.busy}
                        onClick={()=>setStationEdit({
                          variantId:str(r.variantId),
                          description:str(r.description),
                          priorRev:pol?str(pol.revisionId):null,
                          station:pol?str(pol.kitchenStation):'BAR',
                          counter:pol?pol.counterEnabled!==false:true,
                          dineIn:pol?pol.dineInEnabled!==false:true,
                          takeout:pol?pol.takeoutEnabled!==false:true,
                          delivery:pol?pol.deliveryEnabled!==false:true,
                        })}
                      >
                        Station
                      </button>
                      <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>toggleEnabled(r)}>
                        {r.enabled===true?'Pause':'Enable'}
                      </button>
                    </div>
                  );
                }:undefined}
              />
            ):<Loading q={catalog}/>}
          </Panel>
        </div>
      ),
    },
    {
      id:'recipes',
      label:'Published recipes',
      badge:recipes.data?.length,
      content:(
        <Panel title="Published immutable recipes">
          <p className="muted">Recipe versions freeze exact ingredient quantities in base units (<code>g</code>, <code>ml</code>, <code>each</code>). Use <strong>+ Add menu product</strong> to create a recipe and bind it to a sellable item in one flow, or manage revisions in <a href="#/erp">Inventory &amp; receiving</a>.</p>
          <Freshness q={recipes}/>
          {recipes.data?(
            <Table
              rows={recipes.data.map(r=>({
                ...r,
                ingredientSummary:Array.isArray(r.ingredients)?(r.ingredients as Row[]).map(ing=>`${itemLabel(ing.itemId)} (${stockAmount(ing.quantity,baseUnit(items.data,ing.itemId))})`).join(', '):'—',
                readinessText:projectionLabel(r.checkoutReadinessStatus??r.readinessStatus),
              }))}
              cols={[
                ['description','Recipe'],
                ['yield','Yield'],
                ['ingredientSummary','Ingredients'],
                ['readinessText','Readiness'],
              ]}
            />
          ):<Loading q={recipes}/>}
        </Panel>
      ),
    },
  ];

  return (
    <div className="thermal-stack">
      <WorkspaceTabs label="Menu and product management" idPrefix="menu" tabs={tabs} activeId={tab} onSelect={setTab}/>
      <Dialog
        open={!!stationEdit}
        onClose={()=>setStationEdit(null)}
        title={stationEdit?`Kitchen routing · ${stationEdit.description}`:'Kitchen routing'}
        subtitle="Publishes an immutable channel availability & kitchen station revision"
        size="md"
      >
        {stationEdit&&(
          <div className="form-stack" style={{marginTop:0}}>
            <label>Kitchen station
              <select aria-label="Edit kitchen station" value={stationEdit.station} onChange={e=>setStationEdit({...stationEdit,station:e.target.value})}>
                {STATIONS.map(st=><option key={st.id} value={st.id}>{st.label}</option>)}
              </select>
            </label>
            <div className="action-row">
              <label><input type="checkbox" checked={stationEdit.counter} onChange={e=>setStationEdit({...stationEdit,counter:e.target.checked})}/> Counter</label>
              <label><input type="checkbox" checked={stationEdit.dineIn} onChange={e=>setStationEdit({...stationEdit,dineIn:e.target.checked})}/> Dine-in</label>
              <label><input type="checkbox" checked={stationEdit.takeout} onChange={e=>setStationEdit({...stationEdit,takeout:e.target.checked})}/> Takeout</label>
              <label><input type="checkbox" checked={stationEdit.delivery} onChange={e=>setStationEdit({...stationEdit,delivery:e.target.checked})}/> Delivery</label>
            </div>
            <Btn className="primary pos-full-btn" disabled={c.busy} onClick={saveStationPolicy}>Save station &amp; channel policy</Btn>
          </div>
        )}
      </Dialog>
    </div>
  );
}
