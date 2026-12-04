import {useState,type ChangeEvent} from 'react';
import {qualification} from '../qualification-mode';
import {execute,erp,uid,type Row} from '../qualification-api';
import {WorkspaceTabs} from '../ui/Tabs';
import {Btn,Freshness,Input,Loading,Panel,Table,useRead,str} from '../qualification-shared';
import type {Context} from '../qualification-shared';
import {reason} from '../iam';

const SAMPLE_CSV: Record<'Locations'|'Items'|'Parties', string> = {
  Locations: 'name,active\nMain Bar,true\nDry Pantry,true\nCold Storage,true',
  Items: 'name,base_unit,active\nBenguet Arabica Beans,g,true\nFresh Whole Milk,ml,true\n12oz Paper Cup,each,true',
  Parties: 'name,supplier,customer,active\nCordillera Coffee Roasters,true,false,true\nHighland Corporate Account,false,true,true',
};

/**
 * Original #38 — Guided First-Run Onboarding & CSV Import (Dry-Run + Duplicate Resolution + Idempotent Commit).
 */
export function OnboardingWorkspace(c:Context){
  const readiness=useRead<Row>(c,'erp','setup-readiness','stock_read');
  const [tab,setTab]=useState('readiness');
  const [entityKind,setEntityKind]=useState<'Locations'|'Items'|'Parties'>('Items');
  const [csvText,setCsvText]=useState(SAMPLE_CSV.Items);
  const [dupStrategy,setDupStrategy]=useState<'Skip'|'Update'|'Reject'>('Skip');
  const [commitReason,setCommitReason]=useState('Initial branch onboarding import');
  const [preview,setPreview]=useState<Row|null>(null);
  const [previewErr,setPreviewErr]=useState('');
  const [previewBusy,setPreviewBusy]=useState(false);

  if(!qualification)return null;

  const canImport=entityKind==='Parties'?c.grant('erp','party_write'):c.grant('erp','stock_setup');
  const checks=Array.isArray(readiness.data?.checks)?readiness.data.checks as Row[]:[];
  const previewRows=Array.isArray(preview?.rows)?preview.rows as Row[]:[];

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

  const tabs=[
    {
      id:'readiness',
      label:'Readiness checklist',
      content:(
        <Panel title="Server-verified branch readiness">
          <p className="muted">Live persisted configuration checks for this branch. Complete missing items using the guided CSV import tab or role workspaces.</p>
          <Freshness q={readiness}/>
          {readiness.data?(
            <>
              <p role={readiness.data.configurationReady?'status':'alert'}>
                <strong>Core configuration ready:</strong> {readiness.data.configurationReady?'Yes':'Not yet'}
              </p>
              <Table rows={checks} cols={[['label','Check'],['ready','Ready'],['actualCount','Count'],['detail','Detail']]}/>
              {typeof readiness.data.limitation==='string'&&<p className="muted">{readiness.data.limitation}</p>}
            </>
          ):<Loading q={readiness}/>}
        </Panel>
      ),
    },
    {
      id:'import',
      label:'CSV import & dry-run',
      content:(
        <Panel title="Guided CSV import with dry-run & duplicate resolution">
          <p className="muted">Validate Locations, Stock Items (<code>g</code>, <code>ml</code>, <code>each</code>), or Customers/Suppliers before committing. Zero accounting balances or negative stock are invented.</p>
          <div className="form-stack">
            <div className="action-row">
              <label>
                Import target
                <select aria-label="Import target" value={entityKind} onChange={e=>{const k=e.target.value as 'Locations'|'Items'|'Parties';setEntityKind(k);setCsvText(SAMPLE_CSV[k]);setPreview(null);setPreviewErr('');}}>
                  <option value="Locations">Storage Locations (name, active)</option>
                  <option value="Items">Stock Items & Ingredients (name, base_unit, active)</option>
                  <option value="Parties">Suppliers & Customers (name, supplier, customer, active)</option>
                </select>
              </label>
              <label>
                Duplicate resolution
                <select aria-label="Duplicate resolution" value={dupStrategy} onChange={e=>setDupStrategy(e.target.value as 'Skip'|'Update'|'Reject')}>
                  <option value="Skip">Skip existing duplicates</option>
                  <option value="Update">Update existing records safely</option>
                  <option value="Reject">Reject entire batch on any duplicate</option>
                </select>
              </label>
            </div>
            <div className="action-row">
              <label>
                Upload CSV file
                <input type="file" accept=".csv,text/csv" onChange={e=>void onFileUpload(e)}/>
              </label>
              <button type="button" className="secondary" onClick={()=>{setCsvText(SAMPLE_CSV[entityKind]);setPreview(null);setPreviewErr('');}}>Load sample CSV</button>
            </div>
            <label>
              CSV data (RFC-4180, max 500 rows)
              <textarea aria-label="CSV data" rows={7} value={csvText} onChange={e=>{setCsvText(e.target.value);setPreview(null);}}/>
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
                  <span>Total: {str(preview.totalRows)} · New: {str(preview.newRows)} · Duplicates: {str(preview.duplicateRows)} · Errors: {str(preview.errorRows)} · Hash: {str(preview.batchHash).slice(0,12)}</span>
                </div>
                <Table rows={previewRows} cols={[['rowNumber','Row'],['key','Key'],['status','Status'],['message','Validation message']]}/>
              </div>
            )}
          </div>
        </Panel>
      ),
    },
  ];

  return <WorkspaceTabs label="Onboarding and import sections" idPrefix="onboarding" tabs={tabs} activeId={tab} onSelect={setTab}/>;
}
