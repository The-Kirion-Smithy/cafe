import {useEffect,useRef,useState} from 'react';
import {businessPath} from '../qualification-api';
import {ApiError,reason} from '../iam';

type Report='trial-balance'|'financial-position'|'income-statement'|'general-ledger'|'historical-profitability'|'aging'|'party-statement';
// Exact registered contracts. The other three families have no CSV endpoint.
export const CSV_REPORTS=new Set<Report>(['trial-balance','financial-position','income-statement','general-ledger']);
export function ExportBar({branch,reportBase,query,hasCsv=true,allowPrint=false}:{branch:string;reportBase:Report;query:string;hasCsv?:boolean;allowPrint?:boolean}){
 const [pending,setPending]=useState(''),[error,setError]=useState('');
 const active=useRef<AbortController|null>(null),sequence=useRef(0);
 useEffect(()=>{sequence.current++;active.current?.abort();setPending('');setError('');return()=>{sequence.current++;active.current?.abort();};},[branch,reportBase,query]);
 async function download(format:'pdf'|'xlsx'|'csv'){
  if(active.current)return;const controller=new AbortController(),generation=sequence.current;active.current=controller;setPending(format);setError('');
  try{
   const url='/api/v1'+businessPath(branch,'erp',reportBase+'.'+format+(query?'?'+query:''));
   const response=await fetch(url,{credentials:'same-origin',cache:'no-store',redirect:'error',signal:controller.signal});
   if(!response.ok)throw new ApiError(response.status);
   const mime=({pdf:'application/pdf',xlsx:'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',csv:'text/csv'})[format];
   if(!response.headers.get('content-type')?.startsWith(mime))throw Error('Server did not return the requested report file.');
   const bytes=new Uint8Array(await response.arrayBuffer());
   if(!bytes.length||format==='pdf'&&new TextDecoder().decode(bytes.slice(0,5))!=='%PDF-'||format==='xlsx'&&!(bytes[0]===80&&bytes[1]===75&&bytes[2]===3&&bytes[3]===4))throw Error('Report file is empty or has an unexpected format.');
   if(controller.signal.aborted||generation!==sequence.current)return;
   const blobUrl=URL.createObjectURL(new Blob([bytes],{type:mime})),a=document.createElement('a');
   const name=response.headers.get('content-disposition')?.match(/filename="?([^";]+)"?/i)?.[1];
   a.href=blobUrl;a.download=name&&/^[\w. -]+$/.test(name)?name:reportBase+'.'+format;a.click();setTimeout(()=>URL.revokeObjectURL(blobUrl),1000);
  }catch(e){if(!controller.signal.aborted&&generation===sequence.current)setError(e instanceof ApiError?reason(e):e instanceof Error?e.message:'Download unavailable. Check your connection and try again.');}
  finally{if(active.current===controller)active.current=null;if(generation===sequence.current)setPending('');}
 }
 return <div className="form-stack"><div className="export-bar" role="group" aria-label={'Export '+reportBase.replace(/-/g,' ')}>
  <button type="button" className="primary export-btn" disabled={!!pending} onClick={()=>void download('pdf')}>Download PDF</button>
  <button type="button" className="secondary export-btn" disabled={!!pending} onClick={()=>void download('xlsx')}>Download Excel (.xlsx)</button>
  {hasCsv&&CSV_REPORTS.has(reportBase)&&<button type="button" className="secondary export-btn" disabled={!!pending} onClick={()=>void download('csv')}>CSV</button>}
  {allowPrint&&<button type="button" className="secondary export-btn" onClick={()=>window.print()}>Print A4</button>}
 </div>{pending&&<p role="status">Downloading selected report…</p>}{error&&<p role="alert">Report download unavailable. {error} Review the active filters and your access before retrying.</p>}{!CSV_REPORTS.has(reportBase)&&<small className="muted">CSV is not available for this report. Use PDF or Excel.</small>}</div>;
}
