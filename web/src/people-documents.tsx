import {operational} from './qualification-mode';
import {verifyDocumentCopy} from './document-copy.mjs';
import {useOperationalRecovery} from './operational-recovery';
import {useEffect,useRef,useState,type ReactNode} from 'react';
import {ApiError,change,has,iam,reason,type Effective,type Member} from './iam';
import {read,id,uid,version,businessPath,type Row,type Receipt} from './qualification-api';
import {WorkspaceTabs} from './ui/Tabs';
import {Dialog} from './ui/Dialog';
import {CheckCard} from './ui/FormControls';
import {humanStatus} from './ui/Humanize';
import {translateFailure} from './ui/TransactionOutcome';

type Props={actor:string;branch:string;branchName?:string;effective:Effective;route:string;subRoute?:string;onError:(e:unknown)=>void};
type Cmd={module:'people'|'documents';path:string;body:{sourceId:string;key:string;command:Row}};
type Records={rows:Row[]|undefined;error:string;allowed:boolean};
type Ctx=Props&{rev:number;busy:boolean;run:(module:Cmd['module'],path:string,make:()=>Row)=>void;grant:(m:string,a:string)=>boolean;receipt:Receipt|null};

const str=(x:unknown)=>typeof x==='string'||typeof x==='number'?String(x):'—';
const time=(x:unknown)=>typeof x==='string'&&Number.isFinite(Date.parse(x))?new Intl.DateTimeFormat('en-PH',{timeZone:'Asia/Manila',dateStyle:'medium',timeStyle:'short'}).format(new Date(x)):'—';
const local=(x:unknown)=>typeof x==='string'&&Number.isFinite(Date.parse(x))?new Date(Date.parse(x)+8*3600000).toISOString().slice(0,16):'';
function date(s:string){if(!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(s)||!Number.isFinite(Date.parse(s+'+08:00')))throw Error('Enter a valid Manila date and time.');return s+':00+08:00';}
function required(s:string,max:number){const v=s.trim();if(!v||v.length>max)throw Error('Required text must be at most '+max+' characters.');return v;}

function useRecords(c:Ctx,m:string,path:string,action:string,permFeature=m):Records{
  const allowed=c.grant(permFeature,action),[rows,setRows]=useState<Row[]|undefined>(),[error,setError]=useState('');
  useEffect(()=>{
    let live=true;const controller=new AbortController();setRows(undefined);setError('');
    if(allowed)void read<Row[]>(c.branch,m,path,controller.signal).then(r=>{if(live){if(!Array.isArray(r))throw Error('Unexpected register');setRows(r);}}).catch(e=>{if(live){setRows(undefined);setError(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);}});
    return()=>{live=false;controller.abort();};
  },[c.branch,c.rev,m,path,allowed,c.onError]);
  return{rows:allowed?rows:undefined,error,allowed};
}

function Panel({title,children,action}:{title:string;children:ReactNode;action?:ReactNode}){
  return <section className="panel" aria-label={title}><div className="panel-head"><h2>{title}</h2>{action}</div>{children}</section>;
}
function Field({label,value,set,type='text',maxLength,placeholder}:{label:string;value:string;set:(v:string)=>void;type?:string;maxLength?:number;placeholder?:string}){
  return <label>{label}<input type={type} value={value} maxLength={maxLength} placeholder={placeholder} onChange={e=>set(e.target.value)}/></label>;
}
function Select({label,value,set,options}:{label:string;value:string;set:(v:string)=>void;options:{value:string;label:string}[]}){
  return <label>{label}<select value={value} onChange={e=>set(e.target.value)}><option value="">Select…</option>{options.map(x=><option key={x.value} value={x.value}>{x.label}</option>)}</select></label>;
}
function Btn({children,onClick,disabled=false,variant='primary'}:{children:ReactNode;onClick:()=>void;disabled?:boolean;variant?:'primary'|'secondary'}){
  return <button type="button" className={variant} onClick={onClick} disabled={disabled}>{children}</button>;
}

function Register({q,columns,action,emptyText='No records yet.'}:{q:Records;columns:[string,(r:Row)=>ReactNode][];action?:(r:Row)=>ReactNode;emptyText?:string}){
  if(!q.allowed)return <p className="muted">Unavailable under your current permissions.</p>;
  if(!q.rows)return <p role={q.error?'alert':undefined} className="muted">{q.error||'Loading records…'}</p>;
  if(!q.rows.length)return <p className="muted">{emptyText}</p>;
  return <div className="table-scroll" tabIndex={0} role="region" aria-label="Scrollable records"><table><thead><tr>{columns.map(([label])=><th key={label} scope="col">{label}</th>)}{action&&<th scope="col">Actions</th>}</tr></thead><tbody>{q.rows.map((r,i)=><tr key={i}>{columns.map(([label,render])=><td key={label}>{render(r)}</td>)}{action&&<td>{action(r)}</td>}</tr>)}</tbody></table></div>;
}

const col=(label:string,key:string):[string,(r:Row)=>ReactNode]=>[label,r=>str(r[key])];
const dated=(label:string,key:string):[string,(r:Row)=>ReactNode]=>[label,r=>time(r[key])];
const choice=(rows:Row[]|undefined,key:string,label:(r:Row)=>string)=>(rows??[]).map(r=>({value:str(r[key]),label:label(r)}));

function People(c:Ctx){
  const employees=useRecords(c,'people','employees','employee.read');
  const rosters=useRecords(c,'people','rosters','employee.read');
  const mine=useRecords(c,'people','my-attendance','attendance.self');
  const attendance=useRecords(c,'people','attendance','attendance.manage');
  const corrections=useRecords(c,'people','corrections','attendance.approve');
  const incidents=useRecords(c,'people','incidents','incident.read');
  const shiftLinksPerm=c.grant('sales','approve-close')?'approve-close':c.grant('sales','approve-cash-operation')?'approve-cash-operation':'shift.read';
  const shiftLinks=useRecords(c,'erp','shift-attendance-links?limit=50&offset=0',shiftLinksPerm,'sales');
  const canManage=c.grant('people','employee.manage'),canAdmin=c.grant('iam','admin');

  const [members,setMembers]=useState<Member[]>([]),[directoryError,setDirectoryError]=useState('');
  useEffect(()=>{
    let live=true;const ac=new AbortController();setMembers([]);setDirectoryError('');
    if(canManage&&canAdmin)void iam.admin(c.branch,ac.signal).then(a=>{if(live)setMembers(a.members);}).catch(e=>{if(live)setDirectoryError(reason(e));});
    return()=>{live=false;ac.abort();};
  },[c.branch,c.rev,canManage,canAdmin]);

  const [drawer,setDrawer]=useState<''|'employee'|'roster'|'correction'|'incident'>('');
  const [employee,setEmployee]=useState(''),[actor,setActor]=useState(''),[code,setCode]=useState(''),[name,setName]=useState(''),[active,setActive]=useState(true),[employeeVersion,setEmployeeVersion]=useState<number|null>(null);
  const [roster,setRoster]=useState(''),[rosterEmployee,setRosterEmployee]=useState(''),[starts,setStarts]=useState(''),[ends,setEnds]=useState(''),[rosterVersion,setRosterVersion]=useState<number|null>(null);
  const [correctionAttendance,setCorrectionAttendance]=useState(''),[proposedIn,setProposedIn]=useState(''),[proposedOut,setProposedOut]=useState(''),[correctionReason,setCorrectionReason]=useState(''),[decisionReason,setDecisionReason]=useState(''),[decision,setDecision]=useState('');
  const [incidentEmployee,setIncidentEmployee]=useState(''),[category,setCategory]=useState(''),[description,setDescription]=useState('');

  const names=(v:unknown)=>{const r=employees.rows?.find(x=>x.employeeId===v);return r?str(r.displayName)+' ('+str(r.employeeCode)+')':'Employee '+str(v).slice(0,8);};
  const employeeOptions=choice(employees.rows,'employeeId',r=>names(r.employeeId));
  const openShift=mine.rows?.find(r=>r.clockOut===null);
  const closedMine=(mine.rows??[]).filter(r=>r.clockOut!==null);
  const pendingCorrections=(corrections.rows??[]).filter(r=>r.approved===null);

  const openNewEmployee=()=>{setEmployee('');setActor('');setCode('');setName('');setActive(true);setEmployeeVersion(null);setDrawer('employee');};
  const openEditEmployee=(r:Row)=>{setEmployee(str(r.employeeId));setActor(str(r.actorId));setCode(str(r.employeeCode));setName(str(r.displayName));setActive(r.active===true);setEmployeeVersion(version(r.version));setDrawer('employee');};
  const openNewRoster=()=>{setRoster('');setRosterEmployee('');setStarts('');setEnds('');setRosterVersion(null);setDrawer('roster');};
  const openEditRoster=(r:Row)=>{setRoster(str(r.rosterId));setRosterEmployee(str(r.employeeId));setStarts(local(r.startsAt));setEnds(local(r.endsAt));setRosterVersion(version(r.version));setDrawer('roster');};

  const attendanceColumns:[string,(r:Row)=>ReactNode][]=[['Employee',r=>names(r.employeeId)],dated('Clock-in','clockIn'),dated('Clock-out','clockOut'),dated('Effective in','effectiveIn'),dated('Effective out','effectiveOut')];

  const defaultTab=mine.allowed?'my-time':(employees.allowed||canManage)?'team':'branch-time';
  const [tab,setTab]=useState(c.subRoute&&['my-time','team','branch-time','incidents'].includes(c.subRoute)?c.subRoute:defaultTab);
  useEffect(()=>{if(c.subRoute&&['my-time','team','branch-time','incidents'].includes(c.subRoute))setTab(c.subRoute);},[c.subRoute]);

  const tabs=[
    ...(mine.allowed?[{
      id:'my-time',
      label:'My time clock',
      badge:openShift?'On shift':undefined,
      content:(
        <div className="thermal-stack">
          <Panel
            title="Time clock"
            action={closedMine.length>0?<button type="button" className="secondary compact-btn" onClick={()=>setDrawer('correction')}>Request correction</button>:undefined}
          >
            <div className="notice" role="status" style={{marginBottom:'12px'}}>
              <strong>{openShift?'Currently clocked in':'Not clocked in'}</strong>
              <span>{openShift?`Clocked in ${time(openShift.clockIn)} (Asia/Manila).`:'Clock in when starting your shift. Times are recorded by the server.'}</span>
            </div>
            <div className="action-row" style={{marginBottom:'14px'}}>
              <Btn disabled={c.busy||!mine.rows||!!openShift} onClick={()=>c.run('people','clock-in',()=>({attendanceId:uid()}))}>Clock in</Btn>
              <Btn variant="secondary" disabled={c.busy||!openShift} onClick={()=>c.run('people','clock-out',()=>({attendanceId:id(openShift?.attendanceId)}))}>Clock out</Btn>
            </div>
            <Register q={mine} columns={attendanceColumns.slice(1)} emptyText="No attendance entries recorded yet."/>
          </Panel>
        </div>
      ),
    }]:[]),
    ...((employees.allowed||canManage||rosters.allowed)?[{
      id:'team',
      label:'Team & roster',
      badge:employees.rows?.length||undefined,
      content:(
        <div className="operational-grid">
          {(employees.allowed||canManage)&&(
            <Panel
              title="Employee directory"
              action={canManage?<button type="button" className="primary compact-btn" disabled={c.busy} onClick={openNewEmployee}>+ Add employee</button>:undefined}
            >
              <p className="muted">Link each named branch account to an employee profile for attendance and scheduling.</p>
              <Register
                q={employees}
                emptyText="No employees added yet. Click + Add employee to link a staff account."
                columns={[col('Code','employeeCode'),col('Name','displayName'),['Status',r=>r.active?'Active':'Inactive']]}
                action={canManage?r=><button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>openEditEmployee(r)}>Edit</button>:undefined}
              />
            </Panel>
          )}
          {(rosters.allowed||canManage)&&(
            <Panel
              title="Shift schedule"
              action={canManage?<div className="action-row"><button type="button" className="primary compact-btn" disabled={c.busy||!(employees.rows?.length)} title={!(employees.rows?.length)?'Add an employee first':undefined} onClick={openNewRoster}>+ Schedule shift</button>{!(employees.rows?.length)&&<span className="hint-text">Add an employee first</span>}</div>:undefined}
            >
              <p className="muted">Asia/Manila time. Upcoming shifts can be edited or cancelled; overlapping shifts are prevented.</p>
              <Register
                q={rosters}
                emptyText="No shifts scheduled yet."
                columns={[['Employee',r=>names(r.employeeId)],dated('Starts','startsAt'),dated('Ends','endsAt'),['Status',r=>r.cancelled?'Cancelled':'Scheduled']]}
                action={canManage?r=>r.cancelled===false&&Date.parse(str(r.startsAt))>Date.now()?<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>openEditRoster(r)}>Edit</button>:null:undefined}
              />
            </Panel>
          )}
        </div>
      ),
    }]:[]),
    ...((attendance.allowed||corrections.allowed)?[{
      id:'branch-time',
      label:'Attendance & approvals',
      badge:pendingCorrections.length||undefined,
      content:(
        <div className="thermal-stack">
          {corrections.allowed&&(
            <Panel title="Pending time-clock corrections">
              <Register
                q={corrections}
                emptyText="No attendance correction requests waiting for review."
                columns={[['Employee',r=>{const row=attendance.rows?.find(x=>x.attendanceId===r.attendanceId);return row?names(row.employeeId):str(r.attendanceId).slice(0,8);}],dated('Proposed in','proposedIn'),dated('Proposed out','proposedOut'),col('Reason','reason'),['Status',r=>r.approved===null?'Pending':r.approved?'Approved':'Rejected']]}
                action={r=>r.approved===null?<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setDecision(str(r.correctionId));setDecisionReason('');}}>Review</button>:null}
              />
              {decision&&(
                <div className="review-confirm-box" style={{marginTop:'12px'}}>
                  <h3>Review correction request</h3>
                  <div className="form-stack">
                    <Field label="Decision reason" value={decisionReason} set={setDecisionReason} maxLength={500} placeholder="e.g. Verified against shift log"/>
                    <div className="action-row">
                      <Btn disabled={c.busy||!decisionReason.trim()||!corrections.rows?.some(r=>r.correctionId===decision&&r.approved===null)} onClick={()=>{c.run('people','correction-decide',()=>({correctionId:id(decision),approved:true,reason:required(decisionReason,500)}));setDecision('');}}>Approve</Btn>
                      <Btn variant="secondary" disabled={c.busy||!decisionReason.trim()||!corrections.rows?.some(r=>r.correctionId===decision&&r.approved===null)} onClick={()=>{c.run('people','correction-decide',()=>({correctionId:id(decision),approved:false,reason:required(decisionReason,500)}));setDecision('');}}>Reject</Btn>
                      <button type="button" className="secondary" onClick={()=>setDecision('')}>Cancel</button>
                    </div>
                  </div>
                </div>
              )}
            </Panel>
          )}
          {attendance.allowed&&(
            <Panel title="Branch attendance log">
              <Register q={attendance} columns={attendanceColumns} emptyText="No branch attendance recorded yet."/>
            </Panel>
          )}
          {shiftLinks.allowed&&(
            <Panel title="Shift clock-in & custody linkage (informational)">
              <p className="muted">Records employee clock-in status at shift open. Register custody remains governed separately from HR attendance.</p>
              <Register
                q={shiftLinks}
                emptyText="No shift-attendance links recorded yet."
                columns={[
                  ['Employee',r=>str(r.employeeName)!=='—'?`${str(r.employeeName)} (${str(r.employeeCode)})`:str(r.cashierActorId).slice(0,8)],
                  ['Shift status',r=>humanStatus(r.shiftState)],
                  ['At shift open',r=>r.clockedInAtShiftOpen===true?'Clocked in':'Not clocked in'],
                  ['Custody fence',r=>r.custodyAuthorityDistinct===true?'Custody independent':'Shared'],
                  dated('Linked at','linkedAt'),
                ]}
              />
            </Panel>
          )}
        </div>
      ),
    }]:[]),
    ...((incidents.allowed||c.grant('people','incident.write'))?[{
      id:'incidents',
      label:'Incidents',
      badge:incidents.rows?.length||undefined,
      content:(
        <Panel
          title="Restricted incident log"
          action={c.grant('people','incident.write')?<button type="button" className="primary compact-btn" disabled={c.busy} onClick={()=>setDrawer('incident')}>+ Record incident</button>:undefined}
        >
          <p className="muted">Confidential employee incident records, visible only to authorized managers.</p>
          <Register q={incidents} emptyText="No incidents recorded." columns={[['Employee',r=>names(r.employeeId)],col('Category','category'),col('Description','description'),dated('Recorded','createdAt')]}/>
        </Panel>
      ),
    }]:[]),
  ];

  return (
    <>
      <WorkspaceTabs label="Staff and attendance sections" idPrefix="people" tabs={tabs} activeId={tab} onSelect={next=>{setTab(next);window.location.hash='#/people/'+next;}}/>

      <Dialog open={drawer==='employee'} onClose={()=>setDrawer('')} title={employee?'Edit employee':'Add employee'} subtitle="Link a named branch account to an employee record" variant="drawer-right">
        <div className="form-stack">
          {employee?(
            <p className="muted">Linked staff account cannot be changed after creation.</p>
          ):canAdmin?(
            <>
              <Select label="Staff account" value={actor} set={setActor} options={members.map(m=>({value:m.actorId,label:m.displayName+' (@'+m.username+')'}))}/>
              {directoryError&&<p role="alert">{directoryError}</p>}
            </>
          ):(
            <Field label="Authorized staff actor ID" value={actor} set={setActor}/>
          )}
          <Field label="Employee code" value={code} set={setCode} maxLength={40} placeholder="e.g. EMP-001"/>
          <Field label="Display name" value={name} set={setName} maxLength={120} placeholder="e.g. Maria Santos"/>
          <CheckCard label="Active employee" checked={active} onChange={setActive}/>
          <div className="action-row">
            <Btn disabled={c.busy||!actor||!code.trim()||!name.trim()} onClick={()=>{c.run('people','employee-save',()=>({employeeId:employee?id(employee):uid(),actorId:id(actor),employeeCode:required(code,40),displayName:required(name,120),active,expectedVersion:employeeVersion}));setDrawer('');}}>Save employee</Btn>
            <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
          </div>
        </div>
      </Dialog>

      <Dialog open={drawer==='roster'} onClose={()=>setDrawer('')} title={roster?'Edit scheduled shift':'Schedule shift'} subtitle="Asia/Manila time · up to 24 hours" variant="drawer-right">
        <div className="form-stack">
          <Select label="Employee" value={rosterEmployee} set={v=>{if(!roster)setRosterEmployee(v);}} options={choice(employees.rows?.filter(r=>r.active===true||r.employeeId===rosterEmployee),'employeeId',r=>names(r.employeeId))}/>
          <Field label="Shift starts" value={starts} set={setStarts} type="datetime-local"/>
          <Field label="Shift ends" value={ends} set={setEnds} type="datetime-local"/>
          <div className="action-row">
            <Btn disabled={c.busy||!rosterEmployee||!starts||!ends} onClick={()=>{c.run('people','roster-save',()=>{const a=date(starts),b=date(ends);if(Date.parse(b)<=Date.parse(a)||Date.parse(b)-Date.parse(a)>86400000)throw Error('Shift must be positive and no longer than 24 hours.');return{rosterId:roster?id(roster):uid(),employeeId:id(rosterEmployee),startsAt:a,endsAt:b,cancelled:false,expectedVersion:rosterVersion};});setDrawer('');}}>Save shift</Btn>
            {roster&&<Btn variant="secondary" disabled={c.busy} onClick={()=>{c.run('people','roster-save',()=>{const r=rosters.rows?.find(x=>x.rosterId===roster&&x.version===rosterVersion&&x.cancelled===false);if(!r)throw Error('Refresh and select the current roster.');return{rosterId:id(r.rosterId),employeeId:id(r.employeeId),startsAt:str(r.startsAt),endsAt:str(r.endsAt),cancelled:true,expectedVersion:version(r.version)};});setDrawer('');}}>Cancel shift</Btn>}
          </div>
        </div>
      </Dialog>

      <Dialog open={drawer==='correction'} onClose={()=>setDrawer('')} title="Request attendance correction" subtitle="Original clock-in/out records remain intact for audit" variant="drawer-right">
        <div className="form-stack">
          <Select label="Completed shift" value={correctionAttendance} set={v=>{setCorrectionAttendance(v);const r=mine.rows?.find(x=>x.attendanceId===v);setProposedIn(local(r?.effectiveIn));setProposedOut(local(r?.effectiveOut));}} options={choice(closedMine,'attendanceId',r=>time(r.clockIn)+' – '+time(r.clockOut))}/>
          <Field label="Corrected clock-in" value={proposedIn} set={setProposedIn} type="datetime-local"/>
          <Field label="Corrected clock-out" value={proposedOut} set={setProposedOut} type="datetime-local"/>
          <Field label="Reason" value={correctionReason} set={setCorrectionReason} maxLength={500} placeholder="e.g. Forgot to clock out after closing"/>
          <div className="action-row">
            <Btn disabled={c.busy||!correctionAttendance||!correctionReason.trim()} onClick={()=>{c.run('people','correction-request',()=>{const a=date(proposedIn),b=date(proposedOut);if(Date.parse(b)<=Date.parse(a)||Date.parse(b)>Date.now()||Date.parse(b)-Date.parse(a)>86400000)throw Error('Correction must be a completed shift of at most 24 hours.');return{correctionId:uid(),attendanceId:id(correctionAttendance),proposedIn:a,proposedOut:b,reason:required(correctionReason,500)};});setDrawer('');}}>Submit correction</Btn>
            <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
          </div>
        </div>
      </Dialog>

      <Dialog open={drawer==='incident'} onClose={()=>setDrawer('')} title="Record confidential incident" variant="drawer-right">
        <div className="form-stack">
          <Select label="Employee" value={incidentEmployee} set={setIncidentEmployee} options={employeeOptions}/>
          <Field label="Category" value={category} set={setCategory} maxLength={80} placeholder="e.g. Safety, Cash handling, Attendance"/>
          <label>Description<textarea value={description} maxLength={1000} onChange={e=>setDescription(e.target.value)}/></label>
          {!employees.allowed&&<p className="muted">Employee read access is required to choose a named employee.</p>}
          <div className="action-row">
            <Btn disabled={c.busy||!incidentEmployee||!category.trim()||!description.trim()} onClick={()=>{c.run('people','incident-record',()=>({incidentId:uid(),employeeId:id(incidentEmployee),category:required(category,80),description:required(description,1000)}));setCategory('');setDescription('');setDrawer('');}}>Save incident</Btn>
            <button type="button" className="secondary" onClick={()=>setDrawer('')}>Cancel</button>
          </div>
        </div>
      </Dialog>
    </>
  );
}

const sourceKinds=[{value:'PR',label:'Purchase request'},{value:'PO',label:'Purchase order'},{value:'RR',label:'Receiving report'}];
const sources:Record<string,[string,string,string]>={PR:['purchase-requests?limit=50&offset=0','procurement_read','requestId'],PO:['purchase-orders?limit=50&offset=0','procurement_read','orderId'],RR:['receiving-reports?limit=50&offset=0','procurement_read','receiptId'],AP:['documents?limit=50&offset=0','finance_read','documentId'],AR:['documents?limit=50&offset=0','finance_read','documentId'],Allocation:['allocations?limit=50&offset=0','finance_read','allocationId'],StockCount:['stock-operations?limit=50&offset=0','stock_manage','requestId']};

const docKindLabel=(v:unknown)=>v==='PR'?'Purchase request':v==='PO'?'Purchase order':v==='RR'?'Receiving report':humanStatus(v);

function Documents(c:Ctx){
  const registry=useRecords(c,'documents','registry','read'),prints=useRecords(c,'documents','prints','read');
  const [tab,setTab]=useState(c.subRoute&&['registry','prints'].includes(c.subRoute)?c.subRoute:'registry');
  useEffect(()=>{if(c.subRoute&&['registry','prints'].includes(c.subRoute))setTab(c.subRoute);},[c.subRoute]);
  const [issueOpen,setIssueOpen]=useState(false);
  const [kind,setKind]=useState('RR'),[source,setSource]=useState(''),[series,setSeries]=useState('INT-RR'),[selected,setSelected]=useState(''),[why,setWhy]=useState(''),[downloadError,setDownloadError]=useState('');
  const meta=sources[kind],sourceRows=useRecords(c,'erp',meta?.[0]??'documents',meta?.[1]??'__unavailable');
  const sourceAccess=(value:unknown)=>sourceKinds.some(k=>k.value===value)&&typeof value==='string'&&!!sources[value]&&c.grant('erp',sources[value][1]);
  const selectedRow=registry.rows?.find(r=>r.documentId===selected&&r.state==='Issued');
  const result=c.receipt?.result;

  async function download(){
    try{
      setDownloadError('');
      const bytes=await verifyDocumentCopy(result);
      const url=URL.createObjectURL(new Blob([bytes],{type:'text/html'}));
      const anchor=document.createElement('a');
      anchor.href=url;anchor.download='internal-'+id(result?.documentId)+'.html';anchor.click();
      setTimeout(()=>URL.revokeObjectURL(url),1000);
    }catch(e){setDownloadError(e instanceof Error?e.message:'Download unavailable.');}
  }

  return (
    <>
      <WorkspaceTabs
        label="Internal document sections"
        idPrefix="documents"
        activeId={tab}
        onSelect={next=>{setTab(next);window.location.hash='#/documents/'+next;}}
        tabs={[
          {
            id:'registry',
            label:'Document registry',
            badge:registry.rows?.length||undefined,
            content:(
              <div className="thermal-stack">
                <Panel
                  title="Internal non-fiscal documents"
                  action={c.grant('documents','issue')?<button type="button" className="primary compact-btn" disabled={c.busy} onClick={()=>setIssueOpen(true)}>+ Issue document</button>:undefined}
                >
                  <p className="muted">Internal branch records only (not a tax invoice or official receipt). Voiding a copy does not reverse the underlying transaction.</p>
                  <Register
                    q={registry}
                    emptyText="No internal documents issued yet."
                    columns={[col('Series','series'),col('Number','number'),['Type',r=>docKindLabel(r.kind)],['Source',r=>'#'+str(r.sourceId).slice(0,6).toUpperCase()],dated('Issued','issuedAt'),['Status',r=>humanStatus(r.state)]]}
                    action={r=>r.state==='Issued'&&(c.grant('documents','void')||c.grant('documents','reprint'))?<button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setSelected(str(r.documentId));setWhy('');}}>Actions</button>:null}
                  />
                </Panel>

                <Dialog open={!!selectedRow} onClose={()=>setSelected('')} title={selectedRow?`Document ${str(selectedRow.series)}-${str(selectedRow.number)}`:'Document actions'} subtitle={selectedRow?`${docKindLabel(selectedRow.kind)} · Internal non-fiscal record`:''} variant="drawer-right">
                  {selectedRow&&(
                    <div className="form-stack" style={{marginTop:0}}>
                      <Field label="Reason for copy or void" value={why} set={setWhy} maxLength={500} placeholder="e.g. Supplier receiving file copy"/>
                      <div className="action-row">
                        {c.grant('documents','reprint')&&sourceAccess(selectedRow.kind)&&<Btn disabled={c.busy||!why.trim()} onClick={()=>{c.run('documents','reprint',()=>({printId:uid(),documentId:id(selectedRow.documentId),reason:required(why,500)}));setSelected('');}}>Generate HTML copy</Btn>}
                        {c.grant('documents','void')&&<Btn variant="secondary" disabled={c.busy||!why.trim()} onClick={()=>{c.run('documents','void',()=>({documentId:id(selectedRow.documentId),reason:required(why,500)}));setSelected('');}}>Void copy</Btn>}
                        <button type="button" className="secondary" onClick={()=>setSelected('')}>Close</button>
                      </div>
                    </div>
                  )}
                </Dialog>

                {result?.mediaType==='text/html'&&c.grant('documents','reprint')&&sourceAccess(registry.rows?.find(r=>r.documentId===result.documentId)?.kind)&&(
                  <Panel title="Recorded HTML copy ready">
                    <p className="muted">SHA-256 verified before download. Internal non-fiscal copy.</p>
                    <Btn onClick={()=>void download()}>Download HTML copy</Btn>
                    {downloadError&&<p role="alert">{downloadError}</p>}
                  </Panel>
                )}
              </div>
            ),
          },
          ...(prints.allowed?[{
            id:'prints',
            label:'Copy history',
            badge:prints.rows?.length||undefined,
            content:(
              <Panel title="Recorded copy history">
                <Register q={prints} emptyText="No HTML copies generated yet." columns={[['Document',r=>str(r.documentId).slice(0,8)],col('Reason','reason'),['Digest',r=>str(r.sha256).slice(0,12)+'…'],dated('Generated','createdAt')]}/>
              </Panel>
            ),
          }]:[]),
        ]}
      />

      <Dialog open={issueOpen} onClose={()=>setIssueOpen(false)} title="Issue internal document" subtitle="Link to a verified procurement record" variant="drawer-right">
        <div className="form-stack">
          {!sourceAccess(kind)&&<p role="alert">Procurement read access is required to issue this document type.</p>}
          <Select label="Document type" value={kind} set={v=>{setKind(v);setSource('');setSeries('INT-'+v);}} options={sourceKinds}/>
          {meta&&sourceRows.allowed&&(
            <Select label="Source record" value={source} set={setSource} options={choice(sourceRows.rows?.filter(r=>!['AP','AR'].includes(kind)||r.kind===kind),meta[2],r=>[str(r.reference??r.description??r.kind??r.businessDate),str(r[meta[2]]).slice(0,8)].join(' · '))}/>
          )}
          {sourceAccess(kind)&&<Field label="Source record ID" value={source} set={setSource}/>}
          <Field label="Document series" value={series} set={setSeries} maxLength={20} placeholder="INT-RR"/>
          <div className="action-row">
            <Btn disabled={c.busy||!sourceAccess(kind)||!source||!series.trim()} onClick={()=>{c.run('documents','issue',()=>{const s=required(series,20).toUpperCase();if(!/^[A-Z0-9-]+$/.test(s))throw Error('Use letters, digits and hyphens in series.');return{documentId:uid(),kind,sourceId:id(source),series:s};});setIssueOpen(false);}}>Issue document</Btn>
            <button type="button" className="secondary" onClick={()=>setIssueOpen(false)}>Cancel</button>
          </div>
        </div>
      </Dialog>
    </>
  );
}

export default function PeopleWorkspace(p:Props){
  const scope='cafe-people-document-pending/'+p.actor+'/'+p.branch;
  const [rev,setRev]=useState(0),[busy,setBusy]=useState(false),[error,setError]=useState(''),[receipt,setReceipt]=useState<Receipt|null>(null),[pending,setPending]=useState<Cmd|null>(null),[fenced,setFenced]=useState(()=>{try{return sessionStorage.getItem(scope)!==null;}catch{return true;}}),[conflict,setConflict]=useState(false);
  const lock=useRef(false),live=useRef(true);
  const durable=useOperationalRecovery(p.actor,p.branch,operational,p.onError,(_op,value)=>{if(live.current){setReceipt(value);setRev(v=>v+1);}});
  useEffect(()=>{live.current=true;return()=>{live.current=false;};},[]);
  const grant=(m:string,a:string)=>has(p.effective,m,a);

  async function send(cmd:Cmd,retry:boolean){
    if(operational){setReceipt(null);await durable.submit({...cmd,method:'POST'});return;}
    if(lock.current)return;
    lock.current=true;setBusy(true);setError('');setReceipt(null);
    try{sessionStorage.setItem(scope,JSON.stringify({path:cmd.path,sourceId:cmd.body.sourceId}));}catch{setError('Unable to retain operation identity; no request sent.');lock.current=false;setBusy(false);return;}
    try{
      const value=await change<Receipt>(businessPath(p.branch,cmd.module,cmd.path),'POST',cmd.body);
      if(!value||typeof value.replayed!=='boolean'||!value.result||typeof value.result!=='object')throw Error('Uncertain response');
      sessionStorage.removeItem(scope);
      if(live.current){setReceipt(value);setPending(null);setFenced(false);setRev(v=>v+1);}
    }catch(e){
      const refused=!retry&&e instanceof ApiError&&[400,401,403,404,409,429].includes(e.status);
      if(refused)sessionStorage.removeItem(scope);
      if(live.current){setError(reason(e));setPending(refused?null:cmd);setFenced(!refused);setConflict(refused&&e instanceof ApiError&&e.status===409);setRev(v=>v+1);if(e instanceof ApiError&&e.status===401)p.onError(e);}
    }finally{lock.current=false;if(live.current)setBusy(false);}
  }

  function run(module:Cmd['module'],path:string,make:()=>Row){
    if(operational){if(durable.blocked)return;try{void send({module,path,body:{sourceId:uid(),key:uid(),command:make()}},false);}catch(e){setError(e instanceof Error?e.message:reason(e));}return;}
    if(lock.current||pending||fenced||conflict)return;
    try{if(sessionStorage.getItem(scope)!==null){setFenced(true);return;}const command=make();void send({module,path,body:{sourceId:uid(),key:uid(),command}},false);}catch(e){setError(e instanceof Error?e.message:reason(e));}
  }

  const c:Ctx={...p,rev,busy:operational?durable.blocked:busy||fenced||!!pending||conflict,run,grant,receipt};

  return (
    <div className="qualification">
      <div className="workspace-utility-bar">
        <span className="muted">{operational?'Server-verified · Online':'Qualification workspace'}</span>
        <button className="secondary compact-btn" type="button" disabled={busy} onClick={()=>{setRev(v=>v+1);setReceipt(null);}}>Refresh data</button>
      </div>
      {operational&&durable.notice}
      {error&&(()=>{const f=translateFailure(error);return <div role="alert" className="notice"><strong>{f.headline}</strong><span>{f.guidance}</span></div>;})()}
      {conflict&&<div className="notice"><strong>Records updated — review before trying again.</strong><button type="button" className="secondary" onClick={()=>{setConflict(false);setError('');}}>Acknowledge</button></div>}
      {!operational&&fenced&&<div className="notice" role="alert"><strong>Submission status uncertain — new changes paused.</strong><p>{pending?'Recheck the identical request without changing its details.':'Ask an authorized supervisor to verify this request against server records.'}</p>{pending&&<button type="button" className="primary compact-btn" disabled={busy} onClick={()=>void send(pending,true)}>Recheck exact request</button>}</div>}
      {receipt&&<div className="notice" role="status"><strong>{receipt.replayed?'Already recorded on server':'Change confirmed'}</strong><span>Updated records are shown below.</span></div>}
      {p.route==='people'?<People {...c}/>:<Documents {...c}/>}
    </div>
  );
}
