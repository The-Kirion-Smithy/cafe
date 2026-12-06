import {useEffect,useState,type FormEvent} from 'react';
import {iam,reason,withSessionLock,type Admin,type Role,type Permission} from './iam';
import {qualification,businessEnabled,operational} from './qualification-mode';
import {WorkspaceTabs} from './ui/Tabs';
import {Dialog} from './ui/Dialog';

const platformGrant:Permission={feature:'platform',action:'outbox.read'};

const MODULE_LABELS:Record<string,{title:string;detail:string}>={
  sales:{title:'Point of Sale & Kitchen',detail:'Counter orders, cash shifts, kitchen board, delivery & bookings'},
  erp:{title:'Inventory & Accounting',detail:'Menu catalog, recipes, stock balances, purchasing & financial reports'},
  people:{title:'Staff & Attendance',detail:'Employee directory, time clock & shift attendance'},
  documents:{title:'Internal Documents',detail:'Issued receipts, reprints & internal document log'},
  platform:{title:'Terminal Pairing & Platform',detail:'Browser terminal pairing, device custody & audit log'},
  iam:{title:'Users & Roles',detail:'Named staff accounts & branch access control (always on)'},
};

const ROLE_PRESETS:Record<'Cashier'|'Kitchen'|'Manager',{label:string;desc:string;match:(p:Permission)=>boolean}>={
  Cashier:{
    label:'Cashier',
    desc:'Point of Sale, shift open/close, order payment, and terminal pairing',
    match:(p)=>(p.feature==='platform'&&p.action==='device.pair')||(p.feature==='sales'&&['shift.read','open','close','menu.read','orders.read','confirm-cart','cash-exchange','tender-record','drawer-operation-complete','delivery-rates.read','delivery.read','booking-resources.read','booking.read'].includes(p.action)),
  },
  Kitchen:{
    label:'Barista / Kitchen',
    desc:'Kitchen Board — view station tickets, start preparation, and mark orders ready',
    match:(p)=>p.feature==='sales'&&['kitchen.read','prepare','ready'].includes(p.action),
  },
  Manager:{
    label:'Shift Manager',
    desc:'Approvals queue, inventory & receiving, menu updates, and reports',
    match:(p)=>p.feature!=='iam'&&p.action!=='outbox.read',
  },
};

type Props={actor:string;branch:string;refresh:()=>Promise<void>;onError:(e:unknown)=>void};

export function Administration({actor,branch,refresh,onError}:Props){
  const [data,setData]=useState<Admin|null>(null);
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [epoch,setEpoch]=useState(0);
  const [tab,setTab]=useState('staff');
  const [addUserOpen,setAddUserOpen]=useState(false);
  const [role,setRole]=useState<Role|null>(null);
  const [name,setName]=useState('');
  const [grants,setGrants]=useState<Permission[]>([]);
  const [username,setUsername]=useState('');
  const [display,setDisplay]=useState('');
  const [password,setPassword]=useState('');
  const [userRole,setUserRole]=useState('');
  const [message,setMessage]=useState('');

  useEffect(()=>{
    let live=true;const c=new AbortController();
    iam.admin(branch,c.signal).then(value=>{if(live){setData(value);setError('');}}).catch(e=>{if(live){setData(null);setError(reason(e));onError(e);}});
    return()=>{live=false;c.abort();};
  },[branch,epoch,onError]);

  function edit(r:Role|null){setRole(r);setName(r?.name??'');setGrants(r?.permissions??[]);setMessage('');}

  function applyPreset(presetKey:'Cashier'|'Kitchen'|'Manager'){
    if(!data)return;
    const catalog=(data.permissionCatalog??[platformGrant]).filter(p=>p.feature==='platform'||businessEnabled);
    const preset=ROLE_PRESETS[presetKey];
    setRole(null);
    setName(preset.label);
    setGrants(catalog.filter(preset.match));
    setTab('roles');
  }

  async function mutate(operation:()=>Promise<void>){
    if(busy)return;
    setBusy(true);setError('');setMessage('');
    try{
      await withSessionLock(async()=>{
        if(operational&&(await iam.session()).actorId!==actor)throw Error('Named operator changed. Sign in again.');
        await operation();
      });
      setData(null);setEpoch(x=>x+1);await refresh();
      setMessage('Saved and refreshed branch access.');
    }catch(e){
      setError(reason(e));setData(null);setEpoch(x=>x+1);onError(e);
    }finally{setBusy(false);}
  }

  function saveRole(e:FormEvent){
    e.preventDefault();
    const id=role?.roleId??crypto.randomUUID();
    void mutate(()=>iam.role(branch,id,name.trim(),grants));
  }

  function createUser(e:FormEvent){
    e.preventDefault();
    const secret=password;setPassword('');
    void mutate(async()=>{
      await iam.user(branch,username.trim(),display.trim(),secret,userRole);
      setUsername('');setDisplay('');setUserRole('');setAddUserOpen(false);
    });
  }

  const catalog=(data?.permissionCatalog??[platformGrant]).filter(p=>p.feature==='platform'||businessEnabled);
  const groupedCatalog=Array.from(new Set(catalog.map(p=>p.feature))).map(feature=>({
    feature,
    title:MODULE_LABELS[feature]?.title??feature,
    items:catalog.filter(p=>p.feature===feature),
  }));

  return (
    <div className="thermal-stack">
      {error&&<div className="notice" role="alert">{error}<button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>setEpoch(x=>x+1)}>Reload</button></div>}
      {message&&<div className="notice" role="status">{message}</div>}
      {!data?(
        <section className="panel" aria-busy={!error}>{error?'Users & roles unavailable.':'Loading branch staff and modules…'}</section>
      ):(
        <>
          <WorkspaceTabs
            label="Users, modules and roles"
            idPrefix="admin"
            activeId={tab}
            onSelect={setTab}
            tabs={[
              {
                id:'staff',
                label:'Staff accounts',
                badge:data.members.length,
                content:(
                  <div className="thermal-stack">
                    <section className="panel">
                      <div className="panel-head">
                        <div>
                          <h2>Branch team</h2>
                          <p className="muted">Every staff member signs in at this same website with their own username and password, and automatically opens their role-specific workspace (Point of Sale, Kitchen Board, or Manager Dashboard).</p>
                        </div>
                        <button type="button" className="primary" disabled={busy||!data.roles.length} onClick={()=>setAddUserOpen(true)}>
                          + Add staff member
                        </button>
                      </div>
                      {!data.roles.length&&(
                        <div className="notice" style={{marginBottom:'12px'}}>
                          <strong>Create a staff role first</strong>
                          <span>Before adding a cashier or kitchen account, create at least one role (for example, Cashier or Barista / Kitchen).</span>
                          <div className="action-row" style={{marginTop:'8px'}}>
                            <button type="button" className="primary compact-btn" onClick={()=>applyPreset('Cashier')}>Create Cashier role</button>
                            <button type="button" className="secondary compact-btn" onClick={()=>applyPreset('Kitchen')}>Create Kitchen role</button>
                            <button type="button" className="secondary compact-btn" onClick={()=>applyPreset('Manager')}>Create Manager role</button>
                          </div>
                        </div>
                      )}
                      <div className="rows">
                        {data.members.map(m=>(
                          <div key={m.actorId}>
                            <span>
                              <strong>{m.displayName}</strong>
                              <small className="muted">@{m.username}</small>
                            </span>
                            {m.isOwner?(
                              <span className="pill status-delivered">Owner · protected</span>
                            ):(
                              <label className="assignment">
                                Role for {m.displayName}
                                <select
                                  aria-label={'Role for '+m.username}
                                  disabled={busy}
                                  value={m.roleId??''}
                                  onChange={e=>{
                                    const id=e.target.value;
                                    if(id&&window.confirm('Change role for '+m.displayName+'?'))void mutate(()=>iam.assign(branch,m.actorId,id));
                                  }}
                                >
                                  <option value="" disabled>Select role</option>
                                  {data.roles.map(r=><option key={r.roleId} value={r.roleId}>{r.name}</option>)}
                                </select>
                              </label>
                            )}
                          </div>
                        ))}
                      </div>
                    </section>
                  </div>
                ),
              },
              {
                id:'modules',
                label:'Café modules',
                badge:data.features.filter(f=>f.enabled&&f.available).length,
                content:(
                  <section className="panel">
                    <h2>Active café modules</h2>
                    <p className="muted">Turn modules on or off for this branch. Enabling a module makes its workspace available to staff whose role includes access.</p>
                    <div className="rows">
                      {data.features.map(f=>{
                        const info=MODULE_LABELS[f.feature]??{title:f.feature,detail:'Branch module'};
                        const canToggle=!busy&&f.available&&f.feature!=='iam'&&(f.feature==='platform'||(qualification&&(f.feature==='sales'||f.feature==='erp'))||(operational&&['sales','erp','people','documents'].includes(f.feature)));
                        return (
                          <div key={f.feature}>
                            <div>
                              <strong>{info.title}</strong>
                              <small className="muted">{info.detail}</small>
                            </div>
                            <label className="action-row" style={{cursor:canToggle?'pointer':'default'}}>
                              <input
                                aria-label={'Enable '+f.feature}
                                type="checkbox"
                                checked={f.enabled}
                                disabled={!canToggle}
                                onChange={e=>{
                                  const enabled=e.target.checked;
                                  if(window.confirm((enabled?'Enable ':'Disable ')+info.title+' for this branch?'))void mutate(()=>iam.feature(branch,f.feature,enabled));
                                }}
                              />
                              <span className={'pill '+(!f.available?'':f.enabled?'status-delivered':'status-pending')}>
                                {!f.available?'Unavailable':f.enabled?'Active':'Disabled'}
                              </span>
                            </label>
                          </div>
                        );
                      })}
                    </div>
                  </section>
                ),
              },
              {
                id:'roles',
                label:'Roles & permissions',
                badge:data.roles.length,
                content:(
                  <div className="operational-grid">
                    <section className="panel">
                      <div className="panel-head">
                        <div>
                          <h2>Branch roles</h2>
                          <p className="muted">Start from a standard café role preset or edit an existing role.</p>
                        </div>
                        <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>edit(null)}>New blank role</button>
                      </div>
                      <div className="action-row" style={{marginBottom:'12px'}}>
                        {(['Cashier','Kitchen','Manager'] as const).map(k=>(
                          <button key={k} type="button" className="secondary compact-btn" disabled={busy} onClick={()=>applyPreset(k)}>
                            + {ROLE_PRESETS[k].label} preset
                          </button>
                        ))}
                      </div>
                      <div className="rows">
                        {data.roles.length===0?(
                          <p className="muted">No custom roles created yet. Choose a preset above to create your first role.</p>
                        ):data.roles.map(r=>(
                          <div key={r.roleId}>
                            <span>
                              <strong>{r.name}</strong>
                              <small className="muted">{r.permissions.length} permission{r.permissions.length===1?'':'s'}</small>
                            </span>
                            <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>edit(r)}>Edit {r.name}</button>
                          </div>
                        ))}
                      </div>
                    </section>

                    <section className="panel">
                      <form onSubmit={saveRole} className="form-stack">
                        <h3>{role?`Edit role · ${role.name}`:'Create role'}</h3>
                        <label>Role name<input required maxLength={100} value={name} onChange={e=>setName(e.target.value)} disabled={busy} placeholder="e.g. Cashier"/></label>
                        {groupedCatalog.map(g=>(
                          <details key={g.feature} open={g.items.some(p=>grants.some(x=>x.feature===p.feature&&x.action===p.action))}>
                            <summary style={{cursor:'pointer',fontWeight:600,padding:'6px 0'}}>{g.title} ({g.items.filter(p=>grants.some(x=>x.feature===p.feature&&x.action===p.action)).length}/{g.items.length})</summary>
                            <div className="matrix" style={{marginTop:'6px'}}>
                              {g.items.map(p=>(
                                <label key={p.feature+'/'+p.action}>
                                  <span>{p.action==='outbox.read'?'Read committed outbox':p.action}</span>
                                  <span>
                                    <input
                                      type="checkbox"
                                      checked={grants.some(x=>x.feature===p.feature&&x.action===p.action)}
                                      onChange={e=>setGrants(prev=>e.target.checked?[...prev,p]:prev.filter(x=>x.feature!==p.feature||x.action!==p.action))}
                                      disabled={busy}
                                    />
                                  </span>
                                </label>
                              ))}
                            </div>
                          </details>
                        ))}
                        <button type="submit" className="primary" disabled={busy||!name.trim()}>{role?'Save role changes':'Create role'}</button>
                      </form>
                    </section>
                  </div>
                ),
              },
            ]}
          />

          <Dialog open={addUserOpen} onClose={()=>setAddUserOpen(false)} title="Add named staff member" subtitle="They will sign in at this same website with their own username and password" variant="drawer-right">
            <form onSubmit={createUser} className="form-stack">
              <label>Full name (shown on receipts &amp; shifts)<input required maxLength={100} value={display} onChange={e=>setDisplay(e.target.value)} disabled={busy} placeholder="e.g. Maria Santos"/></label>
              <label>Username (lowercase, no spaces)<input required pattern="[a-z0-9][a-z0-9._\-]{2,63}" autoComplete="off" value={username} onChange={e=>setUsername(e.target.value)} disabled={busy} placeholder="e.g. maria.cashier"/></label>
              <label>Branch role
                <select aria-label="Role" required value={userRole} onChange={e=>setUserRole(e.target.value)} disabled={busy}>
                  <option value="">Select role…</option>
                  {data.roles.map(r=><option key={r.roleId} value={r.roleId}>{r.name}</option>)}
                </select>
              </label>
              <label>Initial password (min 14 characters)<input required type="password" minLength={14} maxLength={128} autoComplete="new-password" value={password} onChange={e=>setPassword(e.target.value)} disabled={busy}/></label>
              <small className="muted">Share this initial password privately with the staff member. Individual named accounts keep cash custody and approvals auditable.</small>
              <div className="action-row">
                <button type="submit" className="primary" disabled={busy||!data.roles.length}>Create staff account</button>
                <button type="button" className="secondary" onClick={()=>setAddUserOpen(false)}>Cancel</button>
              </div>
            </form>
          </Dialog>
        </>
      )}
    </div>
  );
}
