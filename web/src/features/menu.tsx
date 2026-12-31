import {businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useMemo,useState} from 'react';
import {reason} from '../iam';
import {execute,erp,read,uid,id,version,cents,quantity,money,type Row} from '../qualification-api';
import {Subnav,type SubnavCategory} from '../ui/Subnav';
import {Dialog} from '../ui/Dialog';
import {InlineGuide} from '../ui/GuideDrawer';
import {CheckCard} from '../ui/FormControls';
import {humanActionName} from '../ui/Humanize';
import {useRead,useErpPages,rowId,Panel,Freshness,MoreRecords,Input,Pick,Btn,Loading,EmptyState,StatStrip,Table,str,baseUnit,stockAmount,projectionLabel,bounded} from '../qualification-shared';
import type {Context} from '../qualification-shared';

const CATEGORIES=['Espresso & Coffee','Non-Coffee & Tea','Pastries & Bakery','Food & Sandwiches','Beans & Merchandise','Services'];
const PRODUCT_TEMPLATES:{label:string;strategy:StockStrategyMode;category:string;station:string;size:string}[]=[
  {label:'Iced drink',strategy:'recipe_driven',category:'Espresso & Coffee',station:'BAR',size:'16oz Iced'},
  {label:'Hot coffee / tea',strategy:'recipe_driven',category:'Espresso & Coffee',station:'BAR',size:'12oz Hot'},
  {label:'Pastry / food',strategy:'packaged_tracked',category:'Pastries & Bakery',station:'PASTRY',size:'1 pc'},
  {label:'Bottled / retail',strategy:'packaged_tracked',category:'Beans & Merchandise',station:'EXPO',size:'1 bottle'},
];
const STATIONS=[
  {id:'BAR',label:'Bar (Espresso / Cold Bar)'},
  {id:'HOT_KITCHEN',label:'Hot Kitchen (Hot Food)'},
  {id:'PASTRY',label:'Pastry (Bakery & Cold)'},
  {id:'EXPO',label:'Expo (Counter / Pack)'},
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
const unitText=(unit:unknown)=>typeof unit==='string'&&unit.trim()?unit:'base unit unavailable';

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
  const [size,setSize]=useState('');
  const [pricePhp,setPricePhp]=useState('');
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
    if(!found)return itemId;
    const brand=typeof found.brand==='string'&&found.brand.trim()?` · ${found.brand.trim()}`:'';
    return `${str(found.name)}${brand} (${str(found.baseUnit)})`;
  };

  // Live estimated ingredient/stock cost & gross margin calculator (estimate only; actual COGS uses server FIFO/moving average on checkout)
  const costEstimate=useMemo(()=>{
    let sellCents:number|null=null;
    try{sellCents=pricePhp.trim()?cents(pricePhp.trim()):null;}catch{sellCents=null;}
    const unitCostFor=(locId:string,itemId:string)=>{
      const bal=stocks.find(s=>str(s.locationId)===locId&&str(s.itemId)===itemId);
      if(!bal||typeof bal.onHand!=='number'||bal.onHand<=0||typeof bal.valueCentavos!=='number'||bal.valueCentavos<0)return null;
      return bal.valueCentavos/bal.onHand;
    };
    let costCentavos:number|null=null;
    let missingCost=false;
    if(strategy==='recipe_driven'){
      const lines=recipeMode==='existing'
        ?(Array.isArray(selectedExistingRecipe?.ingredients)?(selectedExistingRecipe.ingredients as Row[]).map(x=>({itemId:str(x.itemId),quantity:Number(x.quantity)||0})):[])
        :inlineLines;
      const y=recipeMode==='existing'?(Number(selectedExistingRecipe?.yield)||1):(Number(inlineYield)||1);
      if(lines.length>0&&chosenLocationId&&y>0){
        let total=0;
        let pricedLines=0;
        for(const line of lines){
          const uCost=unitCostFor(chosenLocationId,line.itemId);
          if(uCost===null){missingCost=true;continue;}
          total+=uCost*line.quantity;
          pricedLines++;
        }
        costCentavos=pricedLines>0&&!missingCost?Math.round(total/y):null;
      }
    }else if(strategy==='packaged_tracked'&&stockSel){
      const bal=stocks.find(s=>s.selection===stockSel);
      const uPer=Number(unitsPer)||1;
      if(bal&&typeof bal.onHand==='number'&&bal.onHand>0&&typeof bal.valueCentavos==='number'&&bal.valueCentavos>=0&&uPer>0){
        costCentavos=Math.round((bal.valueCentavos/bal.onHand)*uPer);
      }else if(bal){missingCost=true;}
    }else if(strategy==='non_stock_service'){
      costCentavos=0;
    }
    const marginCentavos=sellCents!==null&&costCentavos!==null?sellCents-costCentavos:null;
    const marginPct=sellCents&&sellCents>0&&marginCentavos!==null?(marginCentavos/sellCents)*100:null;
    return{sellCents,costCentavos,marginCentavos,marginPct,missingCost};
  },[strategy,recipeMode,selectedExistingRecipe,inlineLines,inlineYield,chosenLocationId,stockSel,unitsPer,pricePhp,stocks]);

  function resetDraft(){
    setProgress(null);
    setErr('');
    setStatusMsg('');
    setStrategy('recipe_driven');
    setProdName('');
    setCategory('Espresso & Coffee');
    setSize('');
    setPricePhp('');
    setSku('');
    setBarcode('');
    setStation('BAR');
    setChCounter(true);
    setChDineIn(true);
    setChTakeout(true);
    setChDelivery(true);
    setSellLocation('');
    setRecipeMode('inline');
    setStockSel('');
    setUnitsPer('1');
    setInlineRecipeName('');
    setInlineYield('1');
    setInlineInc('1');
    setIngPick('');
    setIngQty('');
    setInlineLines([]);
    setExistingRecipeVer('');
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

      // Success: clear all draft state cleanly (prevents leaking prior size/price into next product)
      resetDraft();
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
      subtitle="Creates a draft first, links kitchen station & recipe, then publishes live to Point of Sale"
      variant="drawer-right"
      size="lg"
    >
      <div className="form-stack" style={{marginTop:0}}>
        {err&&<div role="alert" className="notice" style={{marginBottom:0}}><strong>Unable to complete publish</strong><span>{err}</span></div>}
        {statusMsg&&<div role="status" className="notice" style={{marginBottom:0,background:'var(--ok-bg)',color:'var(--ok-ink)',borderColor:'#93bda6'}}>{statusMsg}</div>}

        {!progress&&(
          <div>
            <small className="muted" style={{display:'block',marginBottom:'6px'}}>Quick café templates (pre-fills type, category, kitchen station &amp; size):</small>
            <div className="action-row" style={{gap:'6px'}}>
              {PRODUCT_TEMPLATES.map(tpl=>(
                <button
                  key={tpl.label}
                  type="button"
                  disabled={busy}
                  className="secondary compact-btn"
                  onClick={()=>{
                    setStrategy(tpl.strategy);
                    setCategory(tpl.category);
                    setStation(tpl.station);
                    setSize(tpl.size);
                    setErr('');
                  }}
                >
                  {tpl.label}
                </button>
              ))}
            </div>
          </div>
        )}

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

        <details className="details-disclosure">
          <summary>Advanced options (SKU, barcode, sales channels)</summary>
          <div className="form-stack" style={{marginTop:'10px'}}>
            <div className="form-stack form-grid-2" style={{marginTop:0}}>
              <Input label="SKU (optional)" value={sku} set={setSku} placeholder="SL-16OZ"/>
              <Input label="Barcode (optional)" value={barcode} set={setBarcode} placeholder="4800016501"/>
            </div>
            <div className="action-row" role="group" aria-label="Allowed order channels">
              <CheckCard compact label="Counter" checked={chCounter} onChange={setChCounter}/>
              <CheckCard compact label="Dine-in" checked={chDineIn} onChange={setChDineIn}/>
              <CheckCard compact label="Takeout" checked={chTakeout} onChange={setChTakeout}/>
              <CheckCard compact label="Delivery" checked={chDelivery} onChange={setChDelivery}/>
            </div>
          </div>
        </details>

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
                  <div className="form-stack form-grid-2" style={{marginTop:0}}>
                    <Pick label="Add ingredient" rows={activeItems} field="itemId" display={r=>{
                      const brand=typeof r.brand==='string'&&r.brand.trim()?` · ${r.brand.trim()}`:'';
                      const bal=chosenLocationId?stocks.find(s=>str(s.locationId)===chosenLocationId&&str(s.itemId)===str(r.itemId)):undefined;
                      const availText=bal&&typeof bal.available==='number'?` · ${stockAmount(bal.available,r.baseUnit)} avail`:'';
                      return `${str(r.name)}${brand} (${str(r.baseUnit)}${availText})`;
                    }} value={ingPick} set={setIngPick}/>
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
                  <details className="details-disclosure">
                    <summary>Batch recipe options (custom name, yield, min increment)</summary>
                    <div className="form-stack" style={{marginTop:'10px'}}>
                      <Input label="Recipe name (optional)" value={inlineRecipeName} set={setInlineRecipeName} placeholder="Spanish Latte 16oz Recipe"/>
                      <div className="form-stack form-grid-2" style={{marginTop:0}}>
                        <Input label="Recipe yield" value={inlineYield} set={setInlineYield} inputMode="decimal"/>
                        <Input label="Min sale increment" value={inlineInc} set={setInlineInc} inputMode="decimal"/>
                      </div>
                    </div>
                  </details>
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

        {(costEstimate.costCentavos!==null||costEstimate.sellCents!==null)&&(
          <div className="wizard-review-grid" aria-label="Estimated recipe cost and profit margin">
            <div className="wizard-review-item">
              <span>Est. ingredient cost</span>
              <strong className="mono-num">{costEstimate.costCentavos!==null?money(costEstimate.costCentavos):'—'}</strong>
            </div>
            <div className="wizard-review-item">
              <span>Selling price</span>
              <strong className="mono-num">{costEstimate.sellCents!==null?money(costEstimate.sellCents):'—'}</strong>
            </div>
            <div className="wizard-review-item">
              <span>Est. gross margin</span>
              <strong className="mono-num" style={{color:costEstimate.marginCentavos!==null?(costEstimate.marginCentavos<0?'var(--danger-ink)':costEstimate.marginPct!==null&&costEstimate.marginPct>=50?'var(--ok-ink)':'var(--ink)'):undefined}}>
                {costEstimate.marginCentavos!==null?`${money(costEstimate.marginCentavos)}${costEstimate.marginPct!==null?` (${costEstimate.marginPct.toFixed(0)}%)`:''}`:'Enter price & ingredients'}
              </strong>
            </div>
          </div>
        )}
        {costEstimate.missingCost&&<small className="muted">Some selected ingredients have zero stocked value yet; receive opening stock to estimate their unit cost.</small>}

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
  const bindings=useRead<Row[]>(c,'sales','recipe-bindings','recipe.manage');
  const priceSchedules=useErpPages(c,qualification?'price-schedules':'','catalog_read',rowId('priceId'));
  const discountRules=useRead<Row[]>(c,'erp',qualification?'discount-rules?limit=50&offset=0':'','approve-cash-operation',false,'sales');
  const discountGovernances=useRead<Row[]>(c,'erp',qualification?'discount-governances':'','approve-cash-operation',false,'sales');
  const now=new Date(),today=`${now.getFullYear()}-${String(now.getMonth()+1).padStart(2,'0')}-${String(now.getDate()).padStart(2,'0')}`;
  const [search,setSearch]=useState('');
  const [statusFilter,setStatusFilter]=useState('All');
  const [stationEdit,setStationEdit]=useState<{variantId:string;description:string;priorRev:string|null;station:string;counter:boolean;dineIn:boolean;takeout:boolean;delivery:boolean}|null>(null);
  const [resumeDraft,setResumeDraft]=useState<DraftResumeTarget|null>(null);
  const [resumeBusy,setResumeBusy]=useState(false);

  // Recipes & bindings drawer state
  const [recipeDrawer,setRecipeDrawer]=useState(false);
  const [recDesc,setRecDesc]=useState(''),[recYield,setRecYield]=useState('1'),[recItemSel,setRecItemSel]=useState(''),[recQty,setRecQty]=useState(''),[recLines,setRecLines]=useState<{locationId:string;itemId:string;quantity:string}[]>([]);
  const [bindDrawer,setBindDrawer]=useState(false);
  const [bindVariant,setBindVariant]=useState(''),[bindVersion,setBindVersion]=useState('');

  // Pricing & discounts drawer state
  const [priceDrawer,setPriceDrawer]=useState(false);
  const [priceVar,setPriceVar]=useState(''),[priceScope,setPriceScope]=useState<'CompanyBase'|'BranchOverride'|'ChannelOverride'>('BranchOverride'),[priceChannel,setPriceChannel]=useState<'Counter'|'DineIn'|'Takeout'|'Delivery'>('DineIn'),[priceFrom,setPriceFrom]=useState(today),[priceTo,setPriceTo]=useState(''),[priceAmt,setPriceAmt]=useState(''),[priceReason,setPriceReason]=useState('Scheduled branch price update');
  const [discountDrawer,setDiscountDrawer]=useState(false);
  const [discCode,setDiscCode]=useState(''),[discName,setDiscName]=useState(''),[discKind,setDiscKind]=useState<'Scheduled'|'Product'|'Customer'|'Quantity'|'Discretionary'>('Scheduled'),[discPct,setDiscPct]=useState('10'),[discFixed,setDiscFixed]=useState('0'),[discReason,setDiscReason]=useState('Promotional discount rule');

  // Modifiers state
  const [modVariant,setModVariant]=useState(''),[modGroups,setModGroups]=useState<Row[]>([]),[modDraftKey,setModDraftKey]=useState('');
  const modCurrent=useRead<Row>(c,'erp',modVariant&&c.grant('erp','stock_read')?'modifier-configuration/'+modVariant:'','catalog_read');
  const modStamp=modCurrent.current?JSON.stringify([modVariant,modCurrent.data?.revisionId??null,c.sessionReadIdentity]):'';
  useEffect(()=>{if(modStamp&&modCurrent.data){setModGroups(Array.isArray(modCurrent.data.groups)?modCurrent.data.groups as Row[]:[]);setModDraftKey(modStamp);}else{setModGroups([]);setModDraftKey('');}},[modStamp]);
  const patchModGroup=(i:number,patch:Row)=>setModGroups(g=>g.map((x,n)=>n===i?{...x,...patch}:x));
  const modOpts=(g:Row)=>Array.isArray(g.options)?g.options as Row[]:[];
  const patchModOption=(gi:number,oi:number,patch:Row)=>patchModGroup(gi,{options:modOpts(modGroups[gi]).map((x,n)=>n===oi?{...x,...patch}:x)});
  const modIngredients=(o:Row)=>Array.isArray(o.ingredients)?o.ingredients as Row[]:[];

  const itemLabel=(v:unknown)=>str(items.data?.find(x=>x.itemId===v)?.name??v);
  const locLabel=(v:unknown)=>str(locations.data?.find(x=>x.locationId===v)?.name??v);
  const stocks:Row[]=(stock.data??[]).map(r=>({...r,selection:str(r.locationId)+'/'+str(r.itemId),itemName:itemLabel(r.itemId),locationName:locLabel(r.locationId)}));
  const activeItemIds=useMemo(()=>new Set((items.data??[]).filter(i=>i.active!==false).map(i=>str(i.itemId))),[items.data]);
  const activeLocIds=useMemo(()=>new Set((locations.data??[]).filter(l=>l.active!==false).map(l=>str(l.locationId))),[locations.data]);
  const activeStocks:Row[]=stocks.filter(s=>(!items.data||activeItemIds.has(str(s.itemId)))&&(!locations.data||activeLocIds.has(str(s.locationId))));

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

  const stationLabel=(raw:string)=>({
    BAR:'Bar',
    HOT_KITCHEN:'Hot kitchen',
    PASTRY:'Pastry',
    EXPO:'Expo',
    UNASSIGNED:'Unassigned',
  }[raw.toUpperCase()]??raw);

  const enrichedCatalog:Row[]=(catalog.data??[]).map((r):Row=>{
    const pol=policyMap.get(str(r.variantId));
    const rawStation=pol?str(pol.kitchenStation):'UNASSIGNED';
    const boundRecipe=r.recipeVersionId?(recipes.data??[]).find(v=>v.versionId===r.recipeVersionId):undefined;
    const recipeSummary=boundRecipe&&Array.isArray(boundRecipe.ingredients)
      ?(boundRecipe.ingredients as Row[]).map(ing=>`${itemLabel(ing.itemId)} (${stockAmount(ing.quantity,baseUnit(items.data,ing.itemId))})`).join(', ')
      :r.stockStrategy==='non_stock_service'?'No stock deducted':itemLabel(r.itemId);
    return {
      ...r,
      kitchenStation:stationLabel(rawStation),
      locationName:locLabel(r.locationId),
      strategyText:strategyLabel(r.stockStrategy),
      recipeSummary,
      availabilityText:projectionLabel(r.availabilityStatus),
    };
  }).filter(r=>{
    const matchQ=!search.trim()||`${str(r.description)} ${str(r.kitchenStation)} ${str(r.strategyText)} ${str(r.recipeSummary)}`.toLowerCase().includes(search.trim().toLowerCase());
    const matchStatus=statusFilter==='All'||(statusFilter==='Enabled'?r.enabled===true:r.enabled===false);
    return matchQ&&matchStatus;
  });

  function toggleEnabled(r:Row){
    const currentlyLive=r.enabled===true;
    void c.run(()=>erp('catalog-variant',{
      variantId:id(r.variantId),
      expectedRevisionId:id(r.revisionId),
      revisionId:uid(),
      description:str(r.description),
      unitCentavos:Number(r.unitCentavos),
      key:{locationId:id(r.locationId),itemId:id(r.itemId)},
      unitsPerItem:Number(r.unitsPerItem)||1,
      enabled:!currentlyLive,
    }),{
      title:currentlyLive?'Pause menu product on POS':'Enable menu product on POS',
      critical:currentlyLive,
      confirmTitle:currentlyLive?`Pause "${str(r.description)}" on POS?`:undefined,
      confirmBody:currentlyLive?'Cashiers will not be able to add this item to new orders until you enable it again.':undefined,
      confirmLabel:'Pause product',
    });
  }

  function saveStationPolicy(){
    if(!stationEdit)return;
    const target=stationEdit;
    void c.run(()=>erp('channel-policy',{
      revisionId:uid(),
      variantId:id(target.variantId),
      expectedRevisionId:target.priorRev?id(target.priorRev):null,
      counterEnabled:target.counter,
      dineInEnabled:target.dineIn,
      takeoutEnabled:target.takeout,
      deliveryEnabled:target.delivery,
      kitchenStation:target.station,
    }),{
      title:`Update routing for ${target.description}`,
      onSuccess:()=>setStationEdit(null),
    });
  }

  const navCategories:SubnavCategory[]=[
    {
      id:'catalog',
      label:'Catalog & pricing',
      items:[
        {id:'products',label:'Menu products',badge:catalog.data?.length},
        ...(qualification?[
          {id:'pricing',label:'Price schedules'},
          {id:'discounts',label:'Promotional discounts',badge:discountRules.data?.filter(r=>r.enabled===true).length||undefined},
        ]:[]),
      ],
    },
    {
      id:'recipes',
      label:'Recipes & modifiers',
      items:[
        {id:'recipes',label:'Published recipes',badge:recipes.data?.length},
        ...(bindings.allowed?[{id:'bindings',label:'Recipe bindings'}]:[]),
        ...(c.grant('erp','stock_read')&&catalog.allowed?[{id:'modifiers',label:'Modifiers & add-ons'}]:[]),
      ],
    },
  ];
  const validDests=new Set(navCategories.flatMap(cat=>cat.items.map(i=>i.id)));
  const activeDest=c.subRoute&&validDests.has(c.subRoute)?c.subRoute:'products';
  const selectDest=(dest:string)=>{window.location.hash='#/menu/'+dest;};

  const liveCount=(catalog.data??[]).filter(r=>r.enabled===true).length;
  return (
    <div className="thermal-stack">
      <Subnav
        categories={navCategories}
        activeId={activeDest}
        baseRoute="menu"
        onSelect={selectDest}
        ariaLabel="Menu and catalog sections"
      />
      {activeDest==='products'&&(
        <div className="thermal-stack">
          <InlineGuide
            title="How menu products connect to stock and kitchen"
            steps={[
              'Click + Add menu product to add a made-to-order drink (uses a recipe), packaged item (1-for-1 stock), or service.',
              'Pick the Kitchen station (Bar, Hot Kitchen, Pastry) so paid orders route to the right barista screen.',
              'Products stay safely hidden as drafts until all steps finish, then appear live at Point of Sale.',
            ]}
            nextLinks={[
              {label:'Check ingredient stock',href:'#/erp/balances'},
              {label:'Open Point of Sale',href:'#/pos/sell'},
            ]}
          />
          <StatStrip items={[
            {label:'Menu products',value:catalog.data?.length??'—',hint:`${liveCount} live on POS`},
            {label:'Published recipes',value:recipes.data?.length??'—'},
            ...(qualification?[{label:'Active discounts',value:discountRules.data?discountRules.data.filter(r=>r.enabled===true).length:'—'}]:[]),
          ]}/>
          <AddProductWizard c={c} stocks={activeStocks} recipes={recipes.data??[]} items={items.data??[]} locations={locations.data??[]} resumeTarget={resumeDraft} onClearResume={()=>setResumeDraft(null)}/>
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
                  ['strategyText','Type'],
                  ['recipeSummary','Recipe / stock'],
                  ['kitchenStation','Kitchen station'],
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
                      {qualification&&(
                        <button
                          type="button"
                          className="secondary compact-btn"
                          disabled={c.busy}
                          onClick={()=>{setPriceVar(str(r.variantId));setPriceAmt(((Number(r.unitCentavos)||0)/100).toFixed(2));setPriceFrom(today);setPriceTo('');setPriceDrawer(true);}}
                        >
                          Price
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
      )}
      {activeDest==='recipes'&&(
        <Panel title="Published recipes">
          <div className="action-row">
            {c.grant('erp','catalog_write')&&<Btn disabled={c.busy} onClick={()=>setRecipeDrawer(true)}>+ New recipe</Btn>}
          </div>
          <p className="muted">Recipe versions freeze exact ingredient quantities in base units (<code>g</code>, <code>ml</code>, <code>each</code>).</p>
          <Freshness q={recipes}/>
          {recipes.data?(
            recipes.data.length>0?(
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
            ):<EmptyState title="No recipes yet" message="Create a recipe or use + Add menu product to build drinks and food items."/>
          ):<Loading q={recipes}/>}
        </Panel>
      )}
      {activeDest==='bindings'&&bindings.allowed&&(
        <Panel title="Product recipe bindings">
          <div className="action-row">
            <button type="button" className="primary" disabled={c.busy||!bindings.data} onClick={()=>setBindDrawer(true)}>Bind recipe to product</button>
          </div>
          <p className="muted">Bind a published recipe revision to any recipe-driven menu item or mark it as packaged stock.</p>
          <Freshness q={bindings}/>
          {bindings.data?(
            bindings.data.length>0?(
              <Table
                rows={bindings.data.map(r=>({
                  ...r,
                  recipeLabel:r.recipeVersionId?(str(recipes.data?.find(v=>v.versionId===r.recipeVersionId)?.description??str(r.recipeVersionId).slice(0,8))):'Packaged / non-recipe',
                }))}
                cols={[['description','Menu item'],['recipeLabel','Bound recipe']]}
                action={r=><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setBindVariant(str(r.variantId));setBindVersion(str(r.recipeVersionId??''));setBindDrawer(true);}}>Change binding</button>}
              />
            ):<EmptyState title="No bindable products" message="Add a menu product first to bind it to a recipe."/>
          ):<Loading q={bindings}/>}
        </Panel>
      )}
      {activeDest==='pricing'&&qualification&&(
        <Panel title="Price schedules">
          <div className="action-row">
            {c.grant('erp','catalog_write')&&<Btn disabled={c.busy||!catalog.data?.length} onClick={()=>setPriceDrawer(true)}>+ Publish price update</Btn>}
          </div>
          <p className="muted">Published company base, branch override, and channel-specific price schedules resolved dynamically at checkout (Channel &gt; Branch &gt; Company base).</p>
          <Freshness q={priceSchedules}/>
          {priceSchedules.data?(
            priceSchedules.data.length>0?(
              <Table
                rows={priceSchedules.data.map(r=>({...r,itemName:str(catalog.data?.find(m=>m.variantId===r.variantId)?.description??r.variantId),scopeLabel:r.scope==='ChannelOverride'?'Channel override':r.scope==='BranchOverride'?'Branch override':'Company base',channelLabel:r.channel==='ALL'?'All channels':humanActionName(r.channel),dateRange:r.effectiveTo?`${str(r.effectiveFrom)} → ${str(r.effectiveTo)}`:`${str(r.effectiveFrom)} onward`,statusLabel:r.enabled===true?'Active':'Disabled'}))}
                cols={[['itemName','Menu item'],['scopeLabel','Scope'],['channelLabel','Channel'],['unitCentavos','Scheduled price',true],['dateRange','Effective window'],['statusLabel','Status'],['reason','Reason']]}
              />
            ):<EmptyState title="No scheduled price overrides yet" message="Catalog items currently use their default base catalog price. Publish a price schedule above to override by branch, channel, or date window."/>
          ):<Loading q={priceSchedules}/>}
          <MoreRecords label="Price schedules" q={priceSchedules} busy={c.busy}/>
          <h3>Current base catalog pricing</h3>
          {catalog.data?(
            catalog.data.length>0?(
              <Table
                rows={catalog.data.map(r=>({...r,availabilityText:projectionLabel(r.availabilityStatus)}))}
                cols={[['description','Menu item'],['unitCentavos','Base catalog price',true],['availabilityText','Status']]}
                action={c.grant('erp','catalog_write')?r=><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setPriceVar(str(r.variantId));setPriceAmt(((Number(r.unitCentavos)||0)/100).toFixed(2));setPriceFrom(today);setPriceTo('');setPriceDrawer(true);}}>Schedule price</button>:undefined}
              />
            ):<EmptyState title="No menu items priced" message="Add a menu product first to schedule price updates."/>
          ):<Loading q={catalog}/>}
        </Panel>
      )}
      {activeDest==='discounts'&&qualification&&(
        <Panel title="Promotional discount rules">
          <div className="action-row">
            {c.grant('sales','approve-cash-operation')&&<Btn disabled={c.busy} onClick={()=>setDiscountDrawer(true)}>+ New discount rule</Btn>}
          </div>
          <p className="muted">Configure percentage or fixed promotional discount rules enforced during POS checkout.</p>
          {c.grant('sales','approve-cash-operation')?(
            <>
              <Freshness q={discountRules}/>
              {discountRules.data?(
                discountRules.data.length>0?(
                  <Table
                    rows={discountRules.data.map(r=>({...r,kindLabel:humanActionName(r.kind),valueLabel:typeof r.percentageBps==='number'&&r.percentageBps>0?`${(r.percentageBps/100).toFixed(2)}%`:money(r.fixedCentavos),statusLabel:r.enabled===true?'Active':'Disabled'}))}
                    cols={[['code','Code'],['name','Rule name'],['kindLabel','Type'],['valueLabel','Discount'],['priority','Priority'],['statusLabel','Status']]}
                  />
                ):<EmptyState title="No discount rules" message="Create a scheduled or coupon discount rule for POS cashiers."/>
              ):<Loading q={discountRules}/>}
              {discountGovernances.allowed&&(
                <>
                  <h3>Discount governance &amp; safety caps</h3>
                  <Freshness q={discountGovernances}/>
                  {discountGovernances.data?(
                    discountGovernances.data.length>0?(
                      <Table
                        rows={discountGovernances.data.map(g=>({...g,maxPctLabel:`${((Number(g.maxCombinedBps)||0)/100).toFixed(2)}%`,stackLabel:g.allowStackingDefault?'Allowed':'Single discount default',statusLabel:g.enabled===true?'Active':'Disabled'}))}
                        cols={[['maxPctLabel','Max combined %'],['maxCombinedCentavos','Max combined cap',true],['minSellingPriceCentavos','Floor price',true],['discretionaryApprovalThresholdCentavos','Manager approval above',true],['stackLabel','Stacking'],['statusLabel','Status'],['reason','Policy reason']]}
                      />
                    ):<EmptyState title="No custom discount cap published" message="Server defaults apply until a branch discount governance cap is published."/>
                  ):<Loading q={discountGovernances}/>}
                </>
              )}
            </>
          ):<EmptyState title="Discount management restricted" message="Discount configuration requires supervisor cash approval authority."/>}
        </Panel>
      )}
      {activeDest==='modifiers'&&c.grant('erp','stock_read')&&catalog.allowed&&(
        <Panel title="Product modifier groups & add-ons">
          <Freshness q={modCurrent}/>
          <MoreRecords label="Menu products" q={catalog} busy={c.busy}/>
          <p className="muted">Configure milk swaps, sugar levels, espresso shots, or pastry warm-ups per product. Selected prices and ingredient usage freeze at checkout.</p>
          <Pick label="Product to configure modifiers" rows={catalog.data??[]} field="variantId" display={r=>str(r.description)} value={modVariant} set={setModVariant}/>
          {!modVariant&&<EmptyState title="Choose a menu product" message="Select a product above to view or customize its modifier groups and add-ons."/>}
          {modStamp&&modDraftKey===modStamp&&(
            <div className="form-stack">
              <div className="action-row">
                <button type="button" className="secondary" disabled={c.busy||modGroups.length>=20} onClick={()=>setModGroups(g=>[...g,{groupId:uid(),name:'',minimum:0,maximum:1,options:[]}])}>+ Add modifier group</button>
              </div>
              {modGroups.map((g,gi)=>(
                <fieldset key={id(g.groupId)}>
                  <legend>Modifier group {gi+1}</legend>
                  <div className="form-grid-2">
                    <Input label={'Group name '+(gi+1)} value={str(g.name)==='—'?'':str(g.name)} set={name=>patchModGroup(gi,{name})}/>
                    <Input label={'Min selections '+(gi+1)} value={str(g.minimum)} set={minimum=>patchModGroup(gi,{minimum})} inputMode="numeric"/>
                    <Input label={'Max selections '+(gi+1)} value={str(g.maximum)} set={maximum=>patchModGroup(gi,{maximum})} inputMode="numeric"/>
                  </div>
                  {modOpts(g).map((o,oi)=>(
                    <fieldset key={id(o.optionId)}>
                      <legend>Option {oi+1}</legend>
                      <div className="form-grid-2">
                        <Input label={'Option name '+(oi+1)} value={str(o.name)==='—'?'':str(o.name)} set={name=>patchModOption(gi,oi,{name})}/>
                        <Input label="Add-on price (PHP)" value={typeof o.priceInput==='string'?o.priceInput:typeof o.priceCentavos==='number'?String(o.priceCentavos/100):''} set={priceInput=>patchModOption(gi,oi,{priceInput})} inputMode="decimal"/>
                      </div>
                      {modIngredients(o).map((ingredient,ii)=>(
                        <div key={ii} className="action-row">
                          <Pick label={'Ingredient '+(ii+1)} rows={activeStocks} field="selection" display={r=>`${str(r.itemName)} · ${str(r.locationName)} (${unitText(baseUnit(items.data,r.itemId))})`} value={str(ingredient.locationId)+'/'+str(ingredient.itemId)} set={v=>{const chosen=activeStocks.find(x=>x.selection===v);if(chosen)patchModOption(gi,oi,{ingredients:modIngredients(o).map((x,n)=>n===ii?{...x,...keyOf(chosen)}:x)});}}/>
                          <Input label="Base quantity" value={typeof ingredient.quantity==='string'?ingredient.quantity:str(ingredient.quantity)==='—'?'':str(ingredient.quantity)} set={q=>patchModOption(gi,oi,{ingredients:modIngredients(o).map((x,n)=>n===ii?{...x,quantity:q}:x)})} inputMode="decimal"/>
                          <button type="button" className="secondary compact-btn" onClick={()=>patchModOption(gi,oi,{ingredients:modIngredients(o).filter((_,n)=>n!==ii)})}>Remove ingredient</button>
                        </div>
                      ))}
                      <div className="action-row">
                        <button type="button" className="secondary compact-btn" disabled={modIngredients(o).length>=20} onClick={()=>patchModOption(gi,oi,{ingredients:[...modIngredients(o),{locationId:'',itemId:'',quantity:''}]})}>+ Add ingredient</button>
                        <button type="button" className="secondary compact-btn" onClick={()=>patchModGroup(gi,{options:modOpts(g).filter((_,n)=>n!==oi)})}>Remove option</button>
                      </div>
                    </fieldset>
                  ))}
                  <div className="action-row">
                    <button type="button" className="secondary compact-btn" disabled={modOpts(g).length>=20} onClick={()=>patchModGroup(gi,{options:[...modOpts(g),{optionId:uid(),name:'',priceInput:'0',ingredients:[]}]})}>+ Add option</button>
                    <button type="button" className="secondary compact-btn" onClick={()=>setModGroups(x=>x.filter((_,n)=>n!==gi))}>Remove group</button>
                  </div>
                </fieldset>
              ))}
              <Btn disabled={c.busy||!c.grant('erp','catalog_write')||!modCurrent.current} onClick={()=>void c.run(()=>erp('menu-modifiers',{variantId:id(modVariant),revisionId:uid(),expectedRevisionId:typeof modCurrent.data?.revisionId==='string'?id(modCurrent.data.revisionId):null,groups:modGroups.map(g=>({groupId:id(g.groupId),name:bounded(str(g.name),100),minimum:version(Number(g.minimum)),maximum:version(Number(g.maximum)),options:modOpts(g).map(o=>({optionId:id(o.optionId),name:bounded(str(o.name),100),priceCentavos:typeof o.priceInput==='string'?cents(o.priceInput):version(o.priceCentavos),ingredients:modIngredients(o).map(i=>({locationId:id(i.locationId),itemId:id(i.itemId),quantity:quantity(String(i.quantity))}))}))}))}),{title:'Publish modifier configuration'})}>Publish modifier configuration</Btn>
            </div>
          )}
        </Panel>
      )}

      <Dialog
        open={!!stationEdit}
        onClose={()=>setStationEdit(null)}
        title={stationEdit?`Kitchen routing · ${stationEdit.description}`:'Kitchen routing'}
        subtitle="Publishes channel availability & kitchen station routing"
        variant="drawer-right"
      >
        {stationEdit&&(
          <div className="form-stack" style={{marginTop:0}}>
            <label>Kitchen station
              <select aria-label="Edit kitchen station" value={stationEdit.station} onChange={e=>setStationEdit({...stationEdit,station:e.target.value})}>
                {STATIONS.map(st=><option key={st.id} value={st.id}>{st.label}</option>)}
              </select>
            </label>
            <div className="action-row">
              <CheckCard compact label="Counter" checked={stationEdit.counter} onChange={val=>setStationEdit({...stationEdit,counter:val})}/>
              <CheckCard compact label="Dine-in" checked={stationEdit.dineIn} onChange={val=>setStationEdit({...stationEdit,dineIn:val})}/>
              <CheckCard compact label="Takeout" checked={stationEdit.takeout} onChange={val=>setStationEdit({...stationEdit,takeout:val})}/>
              <CheckCard compact label="Delivery" checked={stationEdit.delivery} onChange={val=>setStationEdit({...stationEdit,delivery:val})}/>
            </div>
            <Btn className="primary pos-full-btn" disabled={c.busy} onClick={saveStationPolicy}>Save station &amp; channel policy</Btn>
          </div>
        )}
      </Dialog>

      <Dialog open={recipeDrawer} onClose={()=>setRecipeDrawer(false)} title="Publish new recipe version" subtitle="Freezes ingredient quantities in base units (g, ml, each)" variant="drawer-right">
        <div className="form-stack">
          <Input label="Recipe description" value={recDesc} set={setRecDesc} placeholder="e.g. Iced Spanish Latte 16oz"/>
          <Input label="Yield per preparation" value={recYield} set={setRecYield} inputMode="decimal"/>
          <Pick label="Stock ingredient" rows={activeStocks} field="selection" display={r=>`${str(r.itemName)} · ${str(r.locationName)} (${unitText(baseUnit(items.data,r.itemId))})`} value={recItemSel} set={setRecItemSel}/>
          <div className="action-row">
            <Input label={`Quantity (${unitText(baseUnit(items.data,stocks.find(s=>s.selection===recItemSel)?.itemId))})`} value={recQty} set={setRecQty} inputMode="decimal"/>
            <button type="button" className="secondary compact-btn" disabled={!recItemSel||!recQty.trim()} onClick={()=>{const chosen=activeStocks.find(s=>s.selection===recItemSel);if(!chosen)return;setRecLines(l=>[...l,{locationId:id(chosen.locationId),itemId:id(chosen.itemId),quantity:recQty.trim()}]);setRecQty('');}}>Add ingredient</button>
          </div>
          {recLines.length>0&&(
            <div className="rows">
              {recLines.map((line,idx)=>(
                <div key={idx}>
                  <span>{itemLabel(line.itemId)} · {line.quantity} {unitText(baseUnit(items.data,line.itemId))}</span>
                  <button type="button" className="secondary compact-btn" onClick={()=>setRecLines(l=>l.filter((_,i)=>i!==idx))}>Remove</button>
                </div>
              ))}
            </div>
          )}
          <Btn disabled={c.busy||!recDesc.trim()||!recYield.trim()||!recLines.length} onClick={()=>void c.run(()=>erp('recipe-version',{recipeId:uid(),versionId:uid(),description:bounded(recDesc,200),minimumSaleIncrement:1,yield:quantity(recYield),ingredients:recLines.map(x=>({itemId:id(x.itemId),quantity:quantity(x.quantity)}))}),{title:'Publish recipe version',onSuccess:()=>{setRecLines([]);setRecDesc('');setRecipeDrawer(false);}})}>Publish recipe version</Btn>
        </div>
      </Dialog>

      <Dialog open={bindDrawer} onClose={()=>setBindDrawer(false)} title="Bind recipe to menu item" subtitle="Choose a published recipe or packaged-stock mode" variant="drawer-right">
        <div className="form-stack">
          {bindings.data?<Pick label="Menu item" rows={bindings.data} field="variantId" display={r=>str(r.description)+(r.recipeVersionId?' · recipe-linked':' · packaged')} value={bindVariant} set={v=>{setBindVariant(v);setBindVersion(str(bindings.data?.find(r=>r.variantId===v)?.recipeVersionId??''));}}/>:<Loading q={bindings}/>}
          <label>Recipe version
            <select aria-label="Recipe version" value={bindVersion} onChange={e=>setBindVersion(e.target.value)}>
              <option value="">Packaged menu item (no recipe)</option>
              {(recipes.data??[]).map(r=><option key={str(r.versionId)} value={str(r.versionId)}>{str(r.description)} · yield {str(r.yield)}</option>)}
            </select>
          </label>
          <Btn disabled={c.busy||!bindVariant||!bindings.data||!recipes.data||(!!bindVersion&&!recipes.data.some(r=>r.versionId===bindVersion))} onClick={()=>{const row=bindings.data?.find(r=>r.variantId===bindVariant);if(!row)return;const revisionId=uid();void c.run(()=>({module:'sales',path:'recipe-bindings/'+id(row.variantId),method:'PUT',body:{key:uid(),sourceId:revisionId,expectedRevisionId:id(row.revisionId),revisionId,recipeVersionId:bindVersion?id(bindVersion):null}}),{title:'Bind recipe to menu item',onSuccess:()=>setBindDrawer(false)});}}>Publish binding revision</Btn>
        </div>
      </Dialog>

      <Dialog open={priceDrawer} onClose={()=>setPriceDrawer(false)} title="Publish scheduled price override" subtitle="Applies Channel > Branch > Company base pricing" variant="drawer-right">
        <div className="form-stack">
          <label>Menu item<select value={priceVar} onChange={e=>setPriceVar(e.target.value)}><option value="">Select menu item…</option>{(catalog.data??[]).map(m=><option key={str(m.variantId)} value={str(m.variantId)}>{str(m.description)} · current {money(m.unitCentavos)}</option>)}</select></label>
          <label>Price scope<select value={priceScope} onChange={e=>setPriceScope(e.target.value as 'CompanyBase'|'BranchOverride'|'ChannelOverride')}><option value="CompanyBase">Company base price</option><option value="BranchOverride">Branch price override</option><option value="ChannelOverride">Sales channel override</option></select></label>
          {priceScope==='ChannelOverride'&&(
            <label>Sales channel<select value={priceChannel} onChange={e=>setPriceChannel(e.target.value as 'Counter'|'DineIn'|'Takeout'|'Delivery')}><option value="Counter">Counter</option><option value="DineIn">Dine-in</option><option value="Takeout">Takeout</option><option value="Delivery">Delivery</option></select></label>
          )}
          <div className="form-grid-2">
            <Input label="Effective from (YYYY-MM-DD)" type="date" value={priceFrom} set={setPriceFrom}/>
            <Input label="Effective through (optional)" type="date" value={priceTo} set={setPriceTo}/>
          </div>
          <Input label="New unit price (PHP)" value={priceAmt} set={setPriceAmt} inputMode="decimal"/>
          <Input label="Reason" value={priceReason} set={setPriceReason}/>
          <Btn disabled={c.busy||!priceVar||!priceAmt.trim()||!priceFrom.trim()||!priceReason.trim()} onClick={()=>{const priceId=uid();void c.run(()=>erp('price-schedule',{sourceId:priceId,priceId,variantId:id(priceVar),scope:priceScope,channel:priceScope==='ChannelOverride'?priceChannel:'ALL',unitCentavos:cents(priceAmt.trim()),effectiveFrom:priceFrom.trim(),effectiveTo:priceTo.trim()||null,enabled:true,reason:priceReason.trim()}),{title:'Publish price schedule',onSuccess:()=>{setPriceTo('');setPriceDrawer(false);}});}}>Publish price schedule</Btn>
        </div>
      </Dialog>

      <Dialog open={discountDrawer} onClose={()=>setDiscountDrawer(false)} title="Publish discount rule" subtitle="Promotional or customer discount active on POS" variant="drawer-right">
        <div className="form-stack">
          <Input label="Discount code (e.g. HAPPY10)" value={discCode} set={setDiscCode}/>
          <Input label="Rule name" value={discName} set={setDiscName}/>
          <label>Discount kind<select value={discKind} onChange={e=>setDiscKind(e.target.value as 'Scheduled'|'Product'|'Customer'|'Quantity'|'Discretionary')}><option value="Scheduled">Scheduled promotion</option><option value="Product">Product discount</option><option value="Customer">Customer discount</option><option value="Quantity">Quantity discount</option><option value="Discretionary">Discretionary</option></select></label>
          <Input label="Percentage off (0-100)" value={discPct} set={setDiscPct} inputMode="decimal"/>
          <Input label="Fixed amount off (PHP, optional)" value={discFixed} set={setDiscFixed} inputMode="decimal"/>
          <Input label="Reason" value={discReason} set={setDiscReason}/>
          <Btn disabled={c.busy||!discCode.trim()||!discName.trim()||!discReason.trim()} onClick={()=>{const ruleId=uid();const bps=Math.round((Number(discPct)||0)*100);const fixed=cents(discFixed.trim()||'0');void c.run(()=>erp('discount-rule',{sourceId:ruleId,ruleId,code:discCode.trim().toUpperCase(),name:discName.trim(),kind:discKind,percentageBps:bps,fixedCentavos:fixed,minQuantity:1,variantId:null,customerId:null,effectiveFrom:today,effectiveTo:null,priority:10,stackable:false,compatibilityGroup:null,requiresApproval:false,maxDiscountCentavos:null,enabled:true,reason:discReason.trim()}),{title:'Publish discount rule',onSuccess:()=>setDiscountDrawer(false)});}}>Publish discount rule</Btn>
        </div>
      </Dialog>
    </div>
  );
}
