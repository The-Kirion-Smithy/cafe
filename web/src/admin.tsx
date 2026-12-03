import {useEffect,useState,type FormEvent} from 'react';
import {iam,reason,withSessionLock,type Admin,type Role,type Permission} from './iam';
import {qualification,businessEnabled,operational} from './qualification-mode';
const platformGrant:Permission={feature:'platform',action:'outbox.read'};
type Props={actor:string;branch:string;refresh:()=>Promise<void>;onError:(e:unknown)=>void};
export function Administration({actor,branch,refresh,onError}:Props){
 const [data,setData]=useState<Admin|null>(null);
 const [error,setError]=useState('');
 const [busy,setBusy]=useState(false);
 const [epoch,setEpoch]=useState(0);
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
 async function mutate(operation:()=>Promise<void>){
  if(busy)return;
  setBusy(true);setError('');setMessage('');
  try{await withSessionLock(async()=>{if(operational&&(await iam.session()).actorId!==actor)throw Error('Named operator changed. Sign in again.');await operation();});setData(null);setEpoch(x=>x+1);await refresh();setMessage('Change accepted by server; refreshing authorized state.');}
  catch(e){setError(reason(e));setData(null);setEpoch(x=>x+1);onError(e);}
  finally{setBusy(false);}
 }
 function saveRole(e:FormEvent){e.preventDefault();const id=role?.roleId??crypto.randomUUID();void mutate(()=>iam.role(branch,id,name.trim(),grants));}
 function createUser(e:FormEvent){e.preventDefault();const secret=password;setPassword('');void mutate(async()=>{await iam.user(branch,username.trim(),display.trim(),secret,userRole);setUsername('');setDisplay('');setUserRole('');});}
 return <div className="admin-grid">
  {error&&<div className="notice" role="alert">{error}<button className="secondary" disabled={busy} onClick={()=>setEpoch(x=>x+1)}>Reload administration</button></div>}
  {message&&<p role="status">{message}</p>}
  {!data?<section className="panel" aria-busy={!error}>{error?'Administration unavailable.':'Loading branch administration…'}</section>:<>
  <section className="panel"><div className="panel-head"><div><span className="eyebrow">ACCESS CONTROL</span><h2>Role permissions</h2></div><button className="secondary" disabled={busy} onClick={()=>edit(null)}>New role</button></div>
   <div className="rows">{data.roles.length===0?<p>No custom roles.</p>:data.roles.map(r=><div key={r.roleId}><span><strong>{r.name}</strong><small>{r.permissions.length} explicit grant(s)</small></span><button className="secondary" disabled={busy} onClick={()=>edit(r)}>Edit {r.name}</button></div>)}</div>
   <form onSubmit={saveRole} className="form-stack"><h3>{role?'Edit role':'Create role'}</h3><label>Role name<input required maxLength={100} value={name} onChange={e=>setName(e.target.value)} disabled={busy}/></label>
   <div className="matrix"><div className="matrix-head"><strong>Module</strong><strong>Action / grant</strong></div>{(data.permissionCatalog??[platformGrant]).filter(p=>p.feature==='platform'||businessEnabled).map(p=><label key={p.feature+'/'+p.action}><span>{p.feature}</span><span><input type="checkbox" checked={grants.some(g=>g.feature===p.feature&&g.action===p.action)} onChange={e=>setGrants(g=>e.target.checked?[...g,p]:g.filter(x=>x.feature!==p.feature||x.action!==p.action))} disabled={busy}/> {p.action==='outbox.read'?'Read committed outbox':p.action}</span></label>)}<div><span>IAM administration</span><span>Owner only — not grantable</span></div>{data.features.filter(f=>!f.available).map(f=><div key={f.feature}><span>{f.feature}</span><span>Unavailable — not grantable</span></div>)}</div>
   <p className="muted">Only published action grants are offered; the server validates each grant. The API does not yet expose an edit version; concurrent administrative changes require server-side follow-up.</p><button className="primary" disabled={busy||!name.trim()}>{role?'Save role':'Create role'}</button></form>
  </section>
  <section className="panel"><h2>Branch features</h2><p className="muted">Checked means enabled by the server. Availability and permissions are separate.</p><div className="matrix">{data.features.map(f=><label key={f.feature}><span>{f.feature}<small>{!f.available?'Unavailable':f.feature==='iam'?'Required':'Configurable'}</small></span><span><input aria-label={'Enable '+f.feature} type="checkbox" checked={f.enabled} disabled={busy||!f.available||(f.feature!=='platform'&&!((qualification&&(f.feature==='sales'||f.feature==='erp'))||(operational&&['sales','erp','people','documents'].includes(f.feature))))} onChange={e=>{const enabled=e.target.checked;if(window.confirm((enabled?'Enable ':'Disable ')+f.feature+' for this branch?'))void mutate(()=>iam.feature(branch,f.feature,enabled));}}/> {f.enabled?'Enabled':'Disabled'}</span></label>)}</div></section>
  <section className="panel"><h2>Branch members</h2><div className="rows">{data.members.map(m=><div key={m.actorId}><span><strong>{m.displayName}</strong><small>{m.username}</small></span>{m.isOwner?<span className="pill">Owner · protected</span>:<label className="assignment">Assign role to {m.username}<select aria-label={'Role for '+m.username} disabled={busy} value={m.roleId??''} onChange={e=>{const id=e.target.value;if(id&&window.confirm('Change role for '+m.username+'?'))void mutate(()=>iam.assign(branch,m.actorId,id));}}><option value="" disabled>Select role</option>{data.roles.map(r=><option key={r.roleId} value={r.roleId}>{r.name}</option>)}</select></label>}</div>)}</div></section>
  <section className="panel"><h2>Create named user</h2><form onSubmit={createUser} className="form-stack"><label>Username<input required pattern="[a-z0-9][a-z0-9._\-]{2,63}" autoComplete="off" value={username} onChange={e=>setUsername(e.target.value)} disabled={busy}/></label><label>Display name<input required maxLength={100} value={display} onChange={e=>setDisplay(e.target.value)} disabled={busy}/></label><label>Initial password<input required type="password" minLength={14} maxLength={128} autoComplete="new-password" value={password} onChange={e=>setPassword(e.target.value)} disabled={busy}/></label><label>Role<select aria-label="Role" required value={userRole} onChange={e=>setUserRole(e.target.value)} disabled={busy}><option value="">Select custom role</option>{data.roles.map(r=><option key={r.roleId} value={r.roleId}>{r.name}</option>)}</select></label><button className="primary" disabled={busy||!data.roles.length}>Create user</button><small>Use a unique initial password and convey it securely. Owner creation and password reset are not exposed by this API.</small></form></section>
  </>}
 </div>;
}
