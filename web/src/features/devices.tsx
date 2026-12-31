import {operational,businessEnabled as qualification} from '../qualification-mode';
import {useEffect,useRef,useState} from 'react';
import {reason,ApiError,iam,request,change,withSessionLock,type Admin} from '../iam';
import {register,uid,id,type Row} from '../qualification-api';
import {WorkspaceTabs} from '../ui/Tabs';
import {Dialog} from '../ui/Dialog';
import {useRead,str,Panel,Pick,registerName,Input,Btn,Table,manilaDate,bounded,EmptyState} from '../qualification-shared';
import type {Context} from '../qualification-shared';

export function Devices(c:Context){
  const owner=c.grant('iam','admin'),canPair=c.grant('platform','device.pair'),canRegisters=c.grant('sales','register.manage');
  const regs=useRead<{qualificationTerminalId:string|null;registers:Row[]}>(c,'sales','register-admin','register.manage');
  const [admin,setAdmin]=useState<Admin|null>(null),[devices,setDevices]=useState<Row[]|null>(null),[current,setCurrent]=useState<string|null>(null),[loaded,setLoaded]=useState(false),[err,setErr]=useState(''),[info,setInfo]=useState(''),[issued,setIssued]=useState<{deviceId:string;pairingCode:string;expiresAt:string}|null>(null);
  const [actor,setActor]=useState(''),[terminal,setTerminal]=useState(''),[label,setLabel]=useState(''),[pair,setPair]=useState(''),[working,setWorking]=useState(false),[copied,setCopied]=useState(false);
  const [revokeTarget,setRevokeTarget]=useState<Row|null>(null);
  const [regDrawer,setRegDrawer]=useState(false),[editingReg,setEditingReg]=useState<Row|null>(null),[regLabel,setRegLabel]=useState('');
  const initialTab=c.subRoute&&['registers','issue','pair'].includes(c.subRoute)?c.subRoute:(owner?'issue':canRegisters?'registers':'pair');
  const [tab,setTab]=useState(initialTab);
  useEffect(()=>{setTab(c.subRoute&&['registers','issue','pair'].includes(c.subRoute)?c.subRoute:(owner?'issue':canRegisters?'registers':'pair'));},[c.subRoute,owner,canRegisters]);
  const lock=useRef(false),live=useRef(true);
  const path='/platform/branches/'+encodeURIComponent(c.branch)+'/devices';

  async function load(signal?:AbortSignal){
    try{
      if(owner){
        const [a,rows]=await Promise.all([iam.admin(c.branch,signal),request<Row[]>(path,'GET',undefined,undefined,signal)]);
        if(live.current&&!signal?.aborted){setAdmin(a);setDevices(rows);}
      }
      if(canPair){
        try{
          const result=await request<{terminalId:string}>(path+'/current','GET',undefined,undefined,signal);
          if(live.current&&!signal?.aborted)setCurrent(id(result.terminalId));
        }catch(e){
          if(!(e instanceof ApiError&&e.status===403))throw e;
          if(live.current&&!signal?.aborted)setCurrent(null);
        }
      }
    }catch(e){
      if(live.current&&!signal?.aborted){setErr(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);}
    }finally{if(live.current&&!signal?.aborted)setLoaded(true);}
  }

  useEffect(()=>{live.current=true;const a=new AbortController();void load(a.signal);return()=>{live.current=false;a.abort();};},[c.branch,owner,canPair]);

  async function act(work:()=>Promise<void>){
    if(lock.current)return;
    lock.current=true;setWorking(true);setErr('');setInfo('');
    try{
      await withSessionLock(async()=>{
        if(operational&&(await iam.session()).actorId!==c.actor)throw Error('Named operator changed. Sign in again.');
        await work();
      });
    }catch(e){
      if(live.current){setErr(reason(e));if(e instanceof ApiError&&e.status===401)c.onError(e);}
    }finally{if(live.current){await load();setWorking(false);}lock.current=false;}
  }

  const members=(admin?.members??[]).filter(m=>m.isOwner||admin?.roles.find(r=>r.roleId===m.roleId)?.permissions.some(p=>p.feature==='platform'&&p.action==='device.pair'));
  const terminals=Array.from(new Map((regs.data?.registers??[]).filter(r=>r.enabled===true).map(r=>[str(r.terminalId),r])).values());
  const pairedRegister=terminals.find(t=>str(t.terminalId)===current);

  async function copyCode(){
    if(!issued)return;
    try{
      await navigator.clipboard.writeText(issued.deviceId+'.'+issued.pairingCode);
      setCopied(true);
      window.setTimeout(()=>setCopied(false),2500);
    }catch{/* ignore clipboard permission errors */}
  }

  const fromSetup=typeof sessionStorage!=='undefined'&&sessionStorage.getItem('cafe.fromSetup')==='1';
  const issueContent=(
    <div className="thermal-stack">
      {fromSetup&&(
        <div className="notice" role="status" style={{display:'flex',justifyContent:'space-between',alignItems:'center',flexWrap:'wrap',gap:'8px'}}>
          <span><strong>Guided setup in progress</strong> — finished setting up registers or pairing?</span>
          <a className="primary-link-btn compact-btn" href="#/setup" onClick={()=>{try{sessionStorage.removeItem('cafe.fromSetup');}catch{}}}>← Back to Guided setup</a>
        </div>
      )}
      <Panel title="Issue a 5-minute pairing code (Branch Owner)">
        <p className="muted">Only a <strong>Branch Owner</strong> can issue a pairing code. Share the one-time code privately with your cashier so they can pair the counter browser inside Point of Sale. Owners viewing reports do not need to pair.</p>
        {terminals.length===0?(
          <div className="notice" style={{marginTop:'12px'}}>
            <strong>Create a counter register first</strong>
            <span>No active counter register exists for this branch yet. Create one in Guided setup, then return here to issue a pairing code.</span>
            <div className="action-row" style={{marginTop:'8px'}}>
              {canRegisters&&(
                <button type="button" className="primary compact-btn" onClick={()=>{setTab('registers');location.hash='/devices/registers';}}>
                  Open Counter registers
                </button>
              )}
              <a className="secondary-link-btn" href="#/setup">Open Guided setup →</a>
            </div>
          </div>
        ):(
          <div className="form-stack">
            <div className="form-stack form-grid-2" style={{marginTop:0}}>
              <Pick label="Staff member (cashier)" rows={members} field="actorId" display={r=>str(r.displayName)+' (@'+str(r.username)+')'} value={actor} set={setActor}/>
              <Pick label="Counter register" rows={terminals} field="terminalId" display={r=>registerName(r)} value={terminal} set={v=>{setTerminal(v);const found=terminals.find(t=>str(t.terminalId)===v);if(found&&!label.trim())setLabel(`${registerName(found)} Browser`);}}/>
            </div>
            <Input label="Device name (e.g. Front Counter iPad)" value={label} set={setLabel} placeholder="Front Counter iPad" autoComplete="off"/>
            <div className="action-row">
              <Btn
                disabled={working||!actor||!terminal||!label.trim()||!!issued}
                onClick={()=>void act(async()=>{
                  const result=await change<{deviceId:string;pairingCode:string;expiresAt:string}>(path+'/issue','POST',{deviceId:uid(),terminalId:id(terminal),actorId:id(actor),label:label.trim()});
                  if(!/^[a-f0-9]{64}$/i.test(result.pairingCode))throw Error('Unexpected pairing credential. Review device records before issuing again.');
                  if(live.current){setIssued(result);setCopied(false);}
                })}
              >
                Issue 5-minute pairing code
              </Btn>
              {(!actor||!terminal||!label.trim())&&!issued&&<span className="hint-text">Select a staff member, counter register, and device name to issue a code.</span>}
            </div>
            {issued&&(
              <div className="notice" role="status">
                <strong>One-time pairing code ready</strong>
                <label>Pairing code
                  <input aria-label="Issued pairing credential" readOnly value={issued.deviceId+'.'+issued.pairingCode}/>
                </label>
                <span>Expires {manilaDate(issued.expiresAt)}. Give this privately to the cashier to paste on the counter browser.</span>
                <div className="action-row" style={{marginTop:'6px'}}>
                  <button type="button" className="primary compact-btn" onClick={()=>void copyCode()}>{copied?'Copied!':'Copy code'}</button>
                  <button type="button" className="secondary compact-btn" onClick={()=>setIssued(null)}>Done / hide code</button>
                </div>
              </div>
            )}
          </div>
        )}
      </Panel>

      <Panel title="Paired & issued devices">
        {devices?(
          devices.length>0?(
            <Table
              rows={devices.map(r=>({...r,pairedLabel:r.pairedAt?manilaDate(r.pairedAt):'Waiting for cashier',revokedLabel:r.revokedAt?manilaDate(r.revokedAt):'Active'}))}
              cols={[['label','Device name'],['pairedLabel','Paired'],['revokedLabel','Status']]}
              action={r=>!r.revokedAt?(
                <Btn
                  disabled={working}
                  onClick={()=>setRevokeTarget(r)}
                >
                  Revoke
                </Btn>
              ):null}
            />
          ):<p className="muted">No counter devices issued yet.</p>
        ):<p className="muted">Loading devices…</p>}
      </Panel>
    </div>
  );

  const pairContent=(
    <Panel title="Pair this counter browser (Cashier)">
      <div className="form-stack">
        <div className="notice" role="status">
          <strong>{!loaded?'Checking browser status…':current?'This browser is paired':'This browser is not paired yet'}</strong>
          <span>{!loaded?'Verifying terminal connection…':current?`Connected to ${pairedRegister?registerName(pairedRegister):'authorized branch register'}. Ready for Point of Sale.`:'Ask your Branch Owner to issue a 5-minute pairing code for your account and counter register, then paste it below.'}</span>
        </div>
        <label>Owner-issued pairing code
          <input
            aria-label="Pairing credential"
            name="cafe_one_time_pairing_code"
            type="text"
            autoComplete="off"
            spellCheck={false}
            data-lpignore="true"
            value={pair}
            onChange={e=>setPair(e.target.value)}
            placeholder="Paste 5-minute pairing code here…"
          />
        </label>
        <div className="action-row">
          <Btn
            disabled={working||(operational&&c.busy)||!pair.trim()}
            onClick={()=>{
              const token=pair.trim();setPair('');
              void act(async()=>{
                const match=/^([a-f0-9-]{36})\.([a-f0-9]{64})$/i.exec(token);
                if(!match)throw Error('Paste the complete pairing code issued by your Branch Owner.');
                await change<void>(path+'/pair','POST',{deviceId:id(match[1]),code:match[2]});
                const result=await request<{terminalId:string}>(path+'/current');
                setCurrent(id(result.terminalId));
                setInfo('Browser paired! You can now open Point of Sale.');
              });
            }}
          >
            Pair this browser
          </Btn>
          <button type="button" className="secondary" disabled={working} onClick={()=>void act(async()=>{})}>Refresh status</button>
          {current&&<a className="primary-link-btn" href="#/pos">Open Point of Sale →</a>}
        </div>
      </div>
    </Panel>
  );

  const registersContent=canRegisters&&(
    <Panel
      title="Counter registers"
      subtitle="Create and manage branch cash drawers before issuing browser pairing codes."
      action={<Btn disabled={c.busy||!regs.data} onClick={()=>{setEditingReg(null);setRegLabel('');setRegDrawer(true);}}>+ Add register</Btn>}
    >
      {regs.data?(regs.data.registers.length>0?(
        <Table
          rows={regs.data.registers.map(r=>({...r,registerName:registerName(r),availability:r.enabled===true?'Enabled':'Disabled'}))}
          cols={[['registerName','Register'],['availability','Status']]}
          action={r=>(
            <div className="action-row">
              <button type="button" className="secondary compact-btn" disabled={c.busy} onClick={()=>{setEditingReg(r);setRegLabel(typeof r.label==='string'?r.label:'');setRegDrawer(true);}}>Rename</button>
              <button
                type="button"
                className="secondary compact-btn"
                disabled={c.busy}
                onClick={()=>void c.run(()=>register(id(r.drawerId),id(r.terminalId),r.enabled!==true),{
                  title:r.enabled===true?`Disable ${registerName(r)}`:`Enable ${registerName(r)}`,
                  critical:r.enabled===true,
                  confirmTitle:r.enabled===true?`Disable register "${registerName(r)}"?`:undefined,
                  confirmBody:r.enabled===true?'New shifts cannot open on a disabled register.':undefined,
                  confirmLabel:'Disable register',
                  confirmTone:'danger',
                })}
              >
                {r.enabled===true?'Disable':'Enable'}
              </button>
            </div>
          )}
        />
      ):<EmptyState title="No registers configured yet" message="Add a counter register to open shifts on Point of Sale and issue pairing codes."/>):<p className="muted">Loading registers…</p>}
      <Dialog open={regDrawer} onClose={()=>setRegDrawer(false)} title={editingReg?`Rename ${registerName(editingReg)}`:'Add counter register'} subtitle={operational?'Each new register receives a unique terminal identity for browser pairing.':'Bound branch terminal'} variant="drawer-right">
        <div className="form-stack" style={{marginTop:0}}>
          <Input label="Register label" value={regLabel} set={setRegLabel} placeholder="e.g. Front Counter 01"/>
          <div className="action-row">
            <Btn
              disabled={c.busy||!regLabel.trim()||regLabel.trim().length>100||!regs.data}
              onClick={()=>void c.run(()=>{
                if(editingReg){
                  const cur=regs.data?.registers.find(r=>r.drawerId===editingReg.drawerId);
                  if(!cur||cur.label!==editingReg.label||cur.enabled!==editingReg.enabled)throw Error('Register changed; reselect the current record.');
                  return register(id(cur.drawerId),id(cur.terminalId),cur.enabled===true,bounded(regLabel,100));
                }
                return register(uid(),operational?uid():id(regs.data!.qualificationTerminalId),true,bounded(regLabel,100));
              },{title:editingReg?'Rename register':'Create counter register',onSuccess:()=>{setRegLabel('');setEditingReg(null);setRegDrawer(false);}})}
            >
              {editingReg?'Save label':'Create register'}
            </Btn>
            <button type="button" className="secondary" onClick={()=>setRegDrawer(false)}>Cancel</button>
          </div>
        </div>
      </Dialog>
    </Panel>
  );

  const tabs=[
    ...(owner?[{id:'issue',label:'Issue code & devices',badge:devices?.filter(d=>!d.revokedAt).length||undefined,content:issueContent}]:[]),
    ...(canRegisters?[{id:'registers',label:'Counter registers',badge:regs.data?.registers.length||undefined,content:registersContent}]:[]),
    ...(canPair?[{id:'pair',label:'Pair this browser',badge:current?'Paired':undefined,content:pairContent}]:[]),
  ];

  return (
    <div className="thermal-stack">
      <div className="action-row" style={{justifyContent:'space-between',alignItems:'center'}}>
        <details className="panel" style={{padding:'10px 14px',margin:0,flex:1}}>
          <summary style={{cursor:'pointer',fontWeight:600}}>How terminal pairing works (Host · Browser · Register)</summary>
          <div className="rows" style={{marginTop:'10px'}}>
            <div><div><strong>1. Café server (Host)</strong><small className="muted">Stores menu, orders, stock, and cash records centrally.</small></div><span className="pill">Host</span></div>
            <div><div><strong>2. Counter browser (Client)</strong><small className="muted">Any tablet or computer browser at your counter — no native install required.</small></div><span className="pill">Client</span></div>
            <div><div><strong>3. Branch Owner issues a 5-minute code</strong><small className="muted">Selects the named cashier and counter register under &ldquo;Issue pairing code&rdquo;.</small></div><span className="pill">Owner</span></div>
            <div><div><strong>4. Cashier pairs on the counter browser</strong><small className="muted">Signs in on the counter device, pastes the code, and opens their shift. Owners viewing reports do not need to pair.</small></div><span className="pill">Cashier</span></div>
          </div>
        </details>
        {qualification&&<a className="secondary-link-btn" href="#/settings/printers">Printer layout &amp; queue →</a>}
      </div>

      {err&&<div className="notice" role="alert">{err}</div>}
      {info&&<div className="notice" role="status">{info}</div>}

      {tabs.length>1?(
        <WorkspaceTabs label="Terminal pairing sections" idPrefix="devices" tabs={tabs} activeId={tab} onSelect={next=>{setTab(next);window.location.hash='#/devices/'+next;}}/>
      ):tabs.length===1?(
        tabs[0].content
      ):<Panel title="Terminals & pairing"><p className="muted">Requires Branch Owner or device pairing access.</p></Panel>}

      <Dialog open={!!revokeTarget} onClose={()=>setRevokeTarget(null)} title="Revoke terminal pairing?" subtitle={revokeTarget?str(revokeTarget.label):''}>
        <p className="muted">Revoking disables Point of Sale custody for this browser until an owner issues a new 5-minute pairing code.</p>
        <div className="action-row">
          <Btn className="danger" disabled={working||!revokeTarget} onClick={()=>{const t=revokeTarget;if(!t)return;setRevokeTarget(null);void act(async()=>{await change<void>(path+'/'+id(t.deviceId)+'/revoke','POST',{});setIssued(null);setInfo('Device pairing revoked.');});}}>Revoke pairing</Btn>
          <button type="button" className="secondary" onClick={()=>setRevokeTarget(null)}>Cancel</button>
        </div>
      </Dialog>
    </div>
  );
}
