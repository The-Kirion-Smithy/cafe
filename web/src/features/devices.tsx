import {operational} from '../qualification-mode';
import {useEffect,useRef,useState} from 'react';
import {reason,ApiError,iam,request,change,withSessionLock,type Admin} from '../iam';
import {uid,id,type Row} from '../qualification-api';
import {useRead,str,Panel,Pick,registerName,Input,Btn,Table,manilaDate} from '../qualification-shared';
import type {Context} from '../qualification-shared';

export function Devices(c:Context){
  const owner=c.grant('iam','admin'),canPair=c.grant('platform','device.pair');
  const regs=useRead<{qualificationTerminalId:string|null;registers:Row[]}>(c,'sales','register-admin','register.manage');
  const [admin,setAdmin]=useState<Admin|null>(null),[devices,setDevices]=useState<Row[]|null>(null),[current,setCurrent]=useState<string|null>(null),[loaded,setLoaded]=useState(false),[err,setErr]=useState(''),[info,setInfo]=useState(''),[issued,setIssued]=useState<{deviceId:string;pairingCode:string;expiresAt:string}|null>(null);
  const [actor,setActor]=useState(''),[terminal,setTerminal]=useState(''),[label,setLabel]=useState(''),[pair,setPair]=useState(''),[working,setWorking]=useState(false),[copied,setCopied]=useState(false);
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

  return (
    <div className="thermal-stack">
      <section className="panel" aria-label="How terminal pairing works">
        <span className="eyebrow">HOW TERMINAL PAIRING WORKS</span>
        <h2>Connect a counter browser to a branch register</h2>
        <div className="rows">
          <div><div><strong>1. Server (Host)</strong><small className="muted">Stores your café menu, orders, stock, and cash records securely.</small></div><span className="pill">Central</span></div>
          <div><div><strong>2. Counter Browser (Client)</strong><small className="muted">Any tablet or computer browser at your counter — no native install required.</small></div><span className="pill">This device</span></div>
          <div><div><strong>3. Owner issues a 5-minute pairing code</strong><small className="muted">Pick the named cashier and the counter register below, then share the one-time code privately.</small></div><span className="pill">Owner / Manager</span></div>
          <div><div><strong>4. Cashier pairs inside Point of Sale</strong><small className="muted">The cashier signs in on the counter browser, enters the code, and can open their shift. Owners viewing reports do not need to pair.</small></div><span className="pill">Cashier</span></div>
        </div>
      </section>

      {err&&<div className="notice" role="alert">{err}</div>}
      {info&&<div className="notice" role="status">{info}</div>}

      <div className="operational-grid">
        {owner&&(
          <Panel title="Issue a pairing code (Owner / Manager)">
            <div className="form-stack">
              <p className="muted">Generate a one-time 5-minute code for a specific staff member and counter register.</p>
              {terminals.length===0&&(
                <div className="notice">
                  <strong>No active counter register found</strong>
                  <span>Create a counter register first in <a href="#/setup">Guided setup</a> or <a href="#/owner">Dashboard &amp; approvals</a>.</span>
                </div>
              )}
              <Pick label="Staff member (cashier)" rows={members} field="actorId" display={r=>str(r.displayName)+' (@'+str(r.username)+')'} value={actor} set={setActor}/>
              <Pick label="Counter register" rows={terminals} field="terminalId" display={r=>registerName(r)} value={terminal} set={setTerminal}/>
              <Input label="Device name (e.g. Front Counter iPad)" value={label} set={setLabel} placeholder="Front Counter iPad"/>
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
              {issued&&(
                <div className="notice" role="status">
                  <strong>One-time pairing code ready</strong>
                  <label>Pairing code
                    <input aria-label="Issued pairing credential" readOnly value={issued.deviceId+'.'+issued.pairingCode}/>
                  </label>
                  <span>Expires {issued.expiresAt}. Share privately with the cashier to enter on the counter browser.</span>
                  <div className="action-row" style={{marginTop:'6px'}}>
                    <button type="button" className="primary compact-btn" onClick={()=>void copyCode()}>{copied?'Copied!':'Copy code'}</button>
                    <button type="button" className="secondary compact-btn" onClick={()=>setIssued(null)}>Done / hide code</button>
                  </div>
                </div>
              )}
            </div>
          </Panel>
        )}

        {canPair&&(
          <Panel title="Pair this counter browser (Cashier)">
            <div className="form-stack">
              <div className="notice" role="status">
                <strong>{!loaded?'Checking browser status…':current?'This browser is paired':'This browser is not paired yet'}</strong>
                <span>{!loaded?'Verifying terminal custody with the server…':current?`Connected to ${pairedRegister?registerName(pairedRegister):'authorized branch register'}. Ready for Point of Sale.`:'Ask your branch owner or manager for a 5-minute pairing code, then paste it below.'}</span>
              </div>
              <label>Owner-issued pairing code
                <input aria-label="Pairing credential" type="password" autoComplete="off" value={pair} onChange={e=>setPair(e.target.value)} placeholder="Paste pairing code here…"/>
              </label>
              <div className="action-row">
                <Btn
                  disabled={working||(operational&&c.busy)||!pair.trim()}
                  onClick={()=>{
                    const token=pair.trim();setPair('');
                    void act(async()=>{
                      const match=/^([a-f0-9-]{36})\.([a-f0-9]{64})$/i.exec(token);
                      if(!match)throw Error('Paste the complete pairing code issued by your owner or manager.');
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
                {current&&<a className="primary" href="#/pos">Open Point of Sale →</a>}
              </div>
            </div>
          </Panel>
        )}
      </div>

      {owner&&(
        <Panel title="Paired & issued devices">
          {devices?(
            devices.length>0?(
              <Table
                rows={devices.map(r=>({...r,pairedLabel:r.pairedAt?manilaDate(r.pairedAt):'Waiting for cashier',revokedLabel:r.revokedAt?manilaDate(r.revokedAt):'Active'}))}
                cols={[['label','Device name'],['pairedLabel','Paired'],['revokedLabel','Status']]}
                action={r=>!r.revokedAt?(
                  <Btn
                    disabled={working}
                    onClick={()=>{
                      if(window.confirm('Revoke this device? The cashier will need a new pairing code to use this browser.'))
                        void act(async()=>{await change<void>(path+'/'+id(r.deviceId)+'/revoke','POST',{});setIssued(null);setInfo('Device revoked.');});
                    }}
                  >
                    Revoke
                  </Btn>
                ):null}
              />
            ):<p className="muted">No devices have been issued yet. Issue a pairing code above when setting up a counter browser.</p>
          ):<p className="muted">Loading device records…</p>}
        </Panel>
      )}
    </div>
  );
}
