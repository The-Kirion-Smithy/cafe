import {useEffect,useState,type FormEvent} from 'react';
import {iam,reason,withSessionLock,type Admin,type Role,type Permission} from './iam';
import {qualification,businessEnabled,operational} from './qualification-mode';
import {WorkspaceTabs} from './ui/Tabs';
import {ConfirmDialog,Dialog} from './ui/Dialog';
import {CheckCard} from './ui/FormControls';

const platformGrant:Permission={feature:'platform',action:'outbox.read'};

const MODULE_LABELS:Record<string,{title:string;detail:string}>={
  sales:{title:'Point of Sale & Kitchen',detail:'Counter orders, cash shifts, kitchen board, delivery & bookings'},
  erp:{title:'Inventory & Accounting',detail:'Menu catalog, recipes, stock balances, purchasing & financial reports'},
  people:{title:'Staff & Attendance',detail:'Employee directory, time clock & shift attendance'},
  documents:{title:'Internal Documents',detail:'Issued receipts, reprints & internal document log'},
  platform:{title:'Terminal Pairing & Platform',detail:'Browser terminal pairing, device custody & audit log'},
  iam:{title:'Users & Roles',detail:'Named staff accounts & branch access control (always on)'},
};

const ACTION_LABELS:Record<string,string>={
  'outbox.read':'View platform event log',
  'device.pair':'Pair counter browser to a register',
  'employee.read':'View employee directory & schedules',
  'employee.manage':'Add/edit employees & shift schedules',
  'attendance.self':'Clock in & clock out',
  'attendance.manage':'View branch attendance log',
  'attendance.approve':'Approve attendance corrections',
  'incident.read':'View confidential incidents',
  'incident.write':'Record confidential incidents',
  'read':'View internal documents',
  'issue':'Issue internal documents',
  'reprint':'Generate document copies',
  'void':'Void internal document copies',
  'shift.read':'View counter shifts & registers',
  'open':'Open a cashier shift',
  'close':'Close a cashier shift',
  'count':'Submit blind cash count',
  'menu.read':'View sellable menu',
  'orders.read':'View branch orders',
  'confirm':'Confirm single-item POS orders',
  'confirm-cart':'Create & confirm POS orders',
  'confirm-delivery':'Create delivery orders',
  'cash-intent':'Start cash payment & calculate change',
  'cash-complete':'Confirm cash received & complete payment',
  'electronic-confirm':'Verify & complete GCash / Maya / Card / Bank payments',
  'evidence-submit':'Submit electronic tender for manager review (legacy)',
  'fulfill':'Hand off prepared orders to customers',
  'void-unpaid':'Void unpaid order (with manager approval)',
  'exchange-cancel':'Cancel pending cash exchange (with approval)',
  'approve-exchange-cancel':'Approve pending cash exchange cancellation',
  'approve_void':'Approve order void / refund',
  'void-intent':'Start cash refund for voided order',
  'void-complete':'Complete cash refund for voided order',
  'drawer-operation-intent':'Start approved drawer cash movement',
  'drawer-operation-complete':'Complete approved drawer cash movement',
  'drawer-operation-cancel':'Cancel pending drawer cash movement',
  'kitchen.read':'View Kitchen Board',
  'kitchen-ack':'Accept kitchen tickets',
  'prepare':'Start order preparation',
  'ready':'Mark orders ready for handoff',
  'delivery-rates.read':'View delivery fee rates',
  'delivery-rate-publish':'Publish delivery fee rates',
  'delivery-rate-disable':'Disable delivery fee rates',
  'delivery.read':'View delivery dispatch queue',
  'delivery-assign':'Assign riders to delivery orders',
  'delivery-dispatch':'Dispatch delivery orders',
  'delivery-deliver':'Confirm completed deliveries',
  'delivery-fail':'Record failed deliveries',
  'delivery-recover':'Approve supervised delivery retry',
  'booking-resources.read':'View booking resources',
  'booking.read':'View reservations & bookings',
  'booking-resource-save':'Configure booking resources',
  'booking-reserve':'Create reservations',
  'booking-revise':'Revise reservations',
  'booking-cancel':'Cancel reservations',
  'register.manage':'Create & manage counter registers',
  'recipe.manage':'Link menu items to recipes',
  'report.read':'View sales & shift reports',
  'approve-close':'Approve shift cash variance',
  'approve-cash-operation':'Approve drawer cash movements & float',
  'evidence-resolve':'Confirm or reject GCash/card evidence',
  'stock_read':'View stock balances & movements',
  'stock_setup':'Manage storage areas & ingredients',
  'stock_manage':'Request counts, waste & transfers',
  'catalog_read':'View menu catalog & recipes',
  'catalog_write':'Create & edit menu items & recipes',
  'procurement_read':'View purchase requests & orders',
  'purchase_request':'Create purchase requests',
  'approve_purchase':'Approve purchase requests',
  'purchase_order':'Issue purchase orders',
  'purchase_receive':'Receive supplier deliveries',
  'party_read':'View suppliers & customers',
  'party_write':'Manage suppliers & customers',
  'finance_read':'View AP/AR & financial summaries',
  'journal_read':'View financial statements & general ledger',
  'approve_finance':'Approve financial & accounting actions',
  'settle_document':'Record supplier & customer settlements',
  'ap_invoice':'Match supplier invoices',
  'ar_originate':'Request customer credit receivables',
  'execute':'Receive direct stock',
};

function humanAction(action:string):string{
  if(ACTION_LABELS[action])return ACTION_LABELS[action];
  return action.replace(/[._-]+/g,' ').replace(/^\w/,ch=>ch.toUpperCase());
}

export const CASHIER_SALES_ACTIONS=['shift.read','open','close','count','blind-view','menu.read','orders.read','confirm','confirm-cart','confirm-delivery','delivery-assign','cash-intent','cash-complete','electronic-confirm','evidence-submit','fulfill','void-unpaid','exchange-cancel','mixed-reversal-intent','mixed-reversal-complete','drawer-operation-intent','drawer-operation-complete','delivery-rates.read','delivery.read','booking-resources.read','booking.read'];

const ROLE_PRESETS:Record<'Cashier'|'Kitchen'|'Manager'|'Buyer'|'Driver'|'Accountant',{label:string;desc:string;match:(p:Permission)=>boolean}>={
  Cashier:{
    label:'Cashier',
    desc:'Point of Sale, shift open/close, cash & split payments, approved drawer movements, order handoff, time clock, and terminal pairing',
    match:(p)=>(p.feature==='platform'&&p.action==='device.pair')||(p.feature==='people'&&p.action==='attendance.self')||(p.feature==='sales'&&CASHIER_SALES_ACTIONS.includes(p.action)),
  },
  Kitchen:{
    label:'Barista / Kitchen',
    desc:'Kitchen Board — view station tickets, accept, start preparation, mark orders ready, and time clock',
    match:(p)=>(p.feature==='people'&&p.action==='attendance.self')||(p.feature==='sales'&&['kitchen.read','kitchen-ack','prepare','ready'].includes(p.action)),
  },
  Manager:{
    label:'Shift Manager',
    desc:'Approvals queue, inventory & receiving, menu updates, and reports',
    match:(p)=>p.feature!=='iam'&&p.action!=='outbox.read',
  },
  Buyer:{
    label:'Inventory / Buyer',
    desc:'Stock balances, purchase requests, purchase orders, receiving, suppliers, and time clock',
    match:(p)=>(p.feature==='people'&&p.action==='attendance.self')||(p.feature==='erp'&&['stock_read','stock_manage','procurement_read','purchase_request','purchase_order','purchase_receive','party_read','party_write','catalog_read'].includes(p.action)),
  },
  Driver:{
    label:'Delivery Driver',
    desc:'View assigned deliveries, dispatch, confirm delivery, record failed delivery, and time clock',
    match:(p)=>(p.feature==='people'&&p.action==='attendance.self')||(p.feature==='sales'&&['delivery.read','delivery-dispatch','delivery-deliver','delivery-fail'].includes(p.action)),
  },
  Accountant:{
    label:'Accountant / Finance',
    desc:'Financial statements, general ledger, AP/AR settlements, invoices, and period reports',
    match:(p)=>(p.feature==='people'&&p.action==='attendance.self')||(p.feature==='sales'&&['report.read','shift.read'].includes(p.action))||(p.feature==='erp'&&['finance_read','journal_read','ap_invoice','settle_document','party_read','procurement_read','stock_read'].includes(p.action)),
  },
};

type Props={actor:string;branch:string;subRoute?:string;refresh:()=>Promise<void>;onError:(e:unknown)=>void};

export function Administration({actor,branch,subRoute,refresh,onError}:Props){
  const [data,setData]=useState<Admin|null>(null);
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [epoch,setEpoch]=useState(0);
  const [tab,setTab]=useState(subRoute&&['staff','modules','roles'].includes(subRoute)?subRoute:'staff');
  useEffect(()=>{setTab(subRoute&&['staff','modules','roles'].includes(subRoute)?subRoute:'staff');},[subRoute]);
  const [addUserOpen,setAddUserOpen]=useState(false);
  const [resetTarget,setResetTarget]=useState<{actorId:string;username:string;displayName:string}|null>(null);
  const [resetPasswordVal,setResetPasswordVal]=useState('');
  const [pendingConfirm,setPendingConfirm]=useState<{title:string;subtitle?:string;body:string;confirmLabel:string;tone?:'primary'|'danger';run:()=>Promise<void>}|null>(null);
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

  function switchTab(next:string){
    setTab(next);
    const target='#/admin/'+next;
    if(window.location.hash!==target)window.location.hash=target;
  }

  function applyPreset(presetKey:'Cashier'|'Kitchen'|'Manager'|'Buyer'|'Driver'|'Accountant'){
    if(!data)return;
    const catalog=(data.permissionCatalog??[platformGrant]).filter(p=>p.feature==='platform'||businessEnabled);
    const preset=ROLE_PRESETS[presetKey];
    setRole(null);
    setName(preset.label);
    setGrants(catalog.filter(preset.match));
    switchTab('roles');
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
    const trimmed=name.trim();
    setPendingConfirm({
      title:role?`Save changes to "${trimmed}"?`:`Create role "${trimmed}"?`,
      subtitle:`${grants.length} effective permission${grants.length===1?'':'s'}`,
      body:role
        ?`Updates branch permissions for all staff assigned to "${trimmed}" immediately upon confirmation.`
        :`Creates the "${trimmed}" role with ${grants.length} selected permissions for this branch.`,
      confirmLabel:role?'Save role':'Create role',
      run:()=>mutate(()=>iam.role(branch,id,trimmed,grants)),
    });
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
  const rolesMissingPayment=(data?.roles??[]).filter(r=>r.permissions.some(p=>p.feature==='sales'&&p.action==='confirm-cart')&&!['cash-intent','cash-complete','electronic-confirm'].every(req=>r.permissions.some(p=>p.feature==='sales'&&p.action===req)));
  const groupedCatalog=Array.from(new Set(catalog.map(p=>p.feature))).map(feature=>({
    feature,
    title:MODULE_LABELS[feature]?.title??feature,
    items:catalog.filter(p=>p.feature===feature),
  }));
  const availableFeatures=(data?.features??[]).filter(f=>f.available);
  const unavailableFeatures=(data?.features??[]).filter(f=>!f.available);
  const needsCoreModules=businessEnabled&&availableFeatures.some(f=>(f.feature==='sales'||f.feature==='erp')&&!f.enabled);
  const fromSetup=typeof sessionStorage!=='undefined'&&sessionStorage.getItem('cafe.fromSetup')==='1';

  return (
    <div className="thermal-stack">
      {fromSetup&&(
        <div className="notice" role="status" style={{display:'flex',justifyContent:'space-between',alignItems:'center',flexWrap:'wrap',gap:'8px'}}>
          <span><strong>Guided setup in progress</strong> — finished adding roles or staff? Return to continue setting up your café.</span>
          <a className="primary-link-btn compact-btn" href="#/setup" onClick={()=>{try{sessionStorage.removeItem('cafe.fromSetup');}catch{}}}>← Back to Guided setup</a>
        </div>
      )}
      {needsCoreModules&&!fromSetup&&(
        <div className="notice" style={{display:'flex',justifyContent:'space-between',alignItems:'center',flexWrap:'wrap',gap:'8px'}}>
          <div><strong>Setting up a new café?</strong> <span>Use the step-by-step Guided setup wizard to enable POS &amp; Inventory, add staff, and launch your menu.</span></div>
          <a className="primary-link-btn compact-btn" href="#/setup">Open Guided setup →</a>
        </div>
      )}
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
            onSelect={next=>{setTab(next);window.location.hash='#/admin/'+next;}}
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
                      {rolesMissingPayment.length>0&&(
                        <div className="notice" role="alert" style={{marginBottom:'12px'}}>
                          <strong>Action needed: POS payment permissions missing on {rolesMissingPayment.map(r=>`"${r.name}"`).join(', ')}</strong>
                          <span>Cashiers assigned to a role with order creation need <strong>Start cash payment</strong>, <strong>Confirm cash received</strong>, <strong>Verify &amp; complete GCash / Maya / Card / Bank payments</strong>, and <strong>Hand off prepared orders</strong> to collect payment.</span>
                          <div className="action-row" style={{marginTop:'6px'}}>
                            {rolesMissingPayment.map(r=>(
                              <button key={r.roleId} type="button" className="primary compact-btn" onClick={()=>{edit(r);switchTab('roles');}}>
                                Fix {r.name} permissions →
                              </button>
                            ))}
                          </div>
                        </div>
                      )}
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
                              <strong>{m.displayName}</strong>{' '}
                              {m.enabled===false&&<span className="pill status-pending">Disabled</span>}
                              <small className="muted">@{m.username}</small>
                            </span>
                            {m.isOwner?(
                              <span className="pill status-delivered">Owner · protected</span>
                            ):(
                              <div className="action-row" style={{alignItems:'center'}}>
                                <label className="assignment">
                                  Role for {m.displayName}
                                  <select
                                    aria-label={'Role for '+m.username}
                                    disabled={busy||m.enabled===false}
                                    value={m.roleId??''}
                                    onChange={e=>{
                                      const id=e.target.value;
                                      const targetRole=data.roles.find(r=>r.roleId===id);
                                      if(!id)return;
                                      setPendingConfirm({
                                        title:`Change role for ${m.displayName}?`,
                                        subtitle:`@${m.username}`,
                                        body:`Assign the ${targetRole?.name??'selected'} role to ${m.displayName}. Their active branch permissions will update on confirmation.`,
                                        confirmLabel:'Assign role',
                                        run:()=>mutate(()=>iam.assign(branch,m.actorId,id)),
                                      });
                                    }}
                                  >
                                    <option value="" disabled>Select role</option>
                                    {data.roles.map(r=><option key={r.roleId} value={r.roleId}>{r.name}</option>)}
                                  </select>
                                </label>
                                <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>{setResetTarget({actorId:m.actorId,username:m.username,displayName:m.displayName});setResetPasswordVal('');}}>Reset password</button>
                                <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>setPendingConfirm({title:`Revoke sessions for ${m.displayName}?`,subtitle:`@${m.username}`,body:'Signs this staff member out of all browsers immediately.',confirmLabel:'Revoke sessions',tone:'danger',run:()=>mutate(()=>iam.revokeUserSessions(branch,m.actorId))})}>Revoke sessions</button>
                                <button type="button" className={m.enabled===false?'secondary compact-btn':'danger compact-btn'} disabled={busy} onClick={()=>setPendingConfirm({title:`${m.enabled===false?'Enable':'Disable'} ${m.displayName}?`,subtitle:`@${m.username}`,body:m.enabled===false?'Re-enables branch access for this staff member.':'Disables branch access immediately and revokes active sessions and paired devices.',confirmLabel:m.enabled===false?'Enable staff':'Disable staff',tone:m.enabled===false?'primary':'danger',run:()=>mutate(()=>iam.setMemberStatus(branch,m.actorId,m.enabled===false))})}>{m.enabled===false?'Enable':'Disable'}</button>
                              </div>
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
                badge:availableFeatures.filter(f=>f.enabled).length,
                content:(
                  <section className="panel">
                    <h2>Active café modules</h2>
                    <p className="muted">Turn modules on or off for this branch. Enabling a module makes its workspace available to staff whose role includes access.</p>
                    <div className="rows">
                      {availableFeatures.map(f=>{
                        const info=MODULE_LABELS[f.feature]??{title:f.feature,detail:'Branch module'};
                        const canToggle=!busy&&f.available&&f.feature!=='iam'&&(f.feature==='platform'||(qualification&&(f.feature==='sales'||f.feature==='erp'))||(operational&&['sales','erp','people','documents'].includes(f.feature)));
                        return (
                          <div key={f.feature}>
                            <div>
                              <strong>{info.title}</strong>
                              <small className="muted">{info.detail}</small>
                            </div>
                            <CheckCard
                              ariaLabel={'Enable '+f.feature}
                              label={f.enabled?'Module enabled':'Module disabled'}
                              checked={f.enabled}
                              disabled={!canToggle}
                              compact
                              badge={<span className={'pill '+(f.enabled?'status-delivered':'status-pending')}>{f.enabled?'Active':'Disabled'}</span>}
                              onChange={enabled=>{
                                if(enabled){
                                  void mutate(()=>iam.feature(branch,f.feature,true));
                                  return;
                                }
                                setPendingConfirm({
                                  title:`Disable ${info.title}?`,
                                  subtitle:'Branch module access',
                                  body:`Disable ${info.title} for this branch? Active data remains intact, but its workspace will be hidden from operators.`,
                                  confirmLabel:'Disable module',
                                  tone:'danger',
                                  run:()=>mutate(()=>iam.feature(branch,f.feature,false)),
                                });
                              }}
                            />
                          </div>
                        );
                      })}
                    </div>
                    {unavailableFeatures.length>0&&(
                      <details style={{marginTop:'14px'}}>
                        <summary className="muted" style={{cursor:'pointer',fontSize:'13px'}}>Not included in this deployment ({unavailableFeatures.length})</summary>
                        <p className="muted" style={{marginTop:'6px',fontSize:'13px'}}>Unavailable capabilities: {unavailableFeatures.map(f=>f.feature).join(', ')}.</p>
                      </details>
                    )}
                  </section>
                ),
              },
              {
                id:'roles',
                label:'Roles & permissions',
                badge:data.roles.length,
                content:(
                  <div className="admin-roles-layout">
                    <section className="panel">
                      <div className="panel-head">
                        <div>
                          <h2>Branch roles</h2>
                          <p className="muted">Pick a standard café preset or edit an existing role.</p>
                        </div>
                        <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>edit(null)}>New blank</button>
                      </div>
                      <div className="action-row" style={{marginBottom:'12px',flexWrap:'wrap'}}>
                        {(['Cashier','Kitchen','Manager','Buyer','Driver','Accountant'] as const).map(k=>(
                          <button key={k} type="button" className="secondary compact-btn" disabled={busy} onClick={()=>applyPreset(k)} title={ROLE_PRESETS[k].desc}>
                            + {ROLE_PRESETS[k].label}
                          </button>
                        ))}
                      </div>
                      <ul className="muted" style={{margin:'0 0 12px',paddingLeft:'18px',fontSize:'12.5px',lineHeight:'1.45'}}>
                        {(['Cashier','Kitchen','Manager','Buyer','Driver','Accountant'] as const).map(k=>(
                          <li key={k}><strong>{ROLE_PRESETS[k].label}:</strong> {ROLE_PRESETS[k].desc}</li>
                        ))}
                      </ul>
                      <div className="rows">
                        {data.roles.length===0?(
                          <p className="muted">No custom roles created yet. Choose a preset above to create your first role.</p>
                        ):data.roles.map(r=>(
                          <div key={r.roleId}>
                            <span>
                              <strong>{r.name}</strong>
                              <small className="muted">{`${r.permissions.length} ${r.permissions.length===1?'permission':'permissions'}`}</small>
                            </span>
                            <button type="button" className="secondary compact-btn" disabled={busy} onClick={()=>edit(r)}>Edit</button>
                          </div>
                        ))}
                      </div>
                    </section>

                    <section className="panel">
                      <form onSubmit={saveRole} className="form-stack">
                        <h3>{role?`Edit role · ${role.name}`:'Create role'}</h3>
                        <label>Role name<input required maxLength={100} autoComplete="off" value={name} onChange={e=>setName(e.target.value)} disabled={busy} placeholder="e.g. Cashier"/></label>
                        <p className="muted" style={{margin:0}}>Selected permissions: <strong>{grants.length}</strong>. Review included responsibilities below or expand any module for advanced grants.</p>
                        <div className="wizard-review-grid">
                          <div className="wizard-review-item">
                            <span>Sell &amp; collect payment</span>
                            <strong>{grants.some(x=>x.feature==='sales'&&x.action==='confirm-cart')?'Included':'Not included'}</strong>
                          </div>
                          <div className="wizard-review-item">
                            <span>Kitchen preparation</span>
                            <strong>{grants.some(x=>x.feature==='sales'&&x.action==='prepare')?'Included':'Not included'}</strong>
                          </div>
                          <div className="wizard-review-item">
                            <span>Approve other staff</span>
                            <strong>{grants.some(x=>['approve-close','approve_void','approve_finance','approve_purchase'].includes(x.action))?'Included (Review)':'Not included'}</strong>
                          </div>
                        </div>
                        {(name===ROLE_PRESETS.Manager.label||grants.length>=25)&&(
                          <div className="notice" role="status" style={{margin:0,borderLeft:'4px solid #b45309',background:'#fffbeb'}}>
                            <strong>Broad multi-module authority ({grants.length} permissions)</strong>
                            <span style={{fontSize:'13px'}}>Includes non-IAM operations across modules. Remove accounting approvals or vendor settlement grants if creating a front-of-house supervisor only.</span>
                          </div>
                        )}
                        {groupedCatalog.map(g=>{
                          const selectedCount=g.items.filter(p=>grants.some(x=>x.feature===p.feature&&x.action===p.action)).length;
                          return (
                            <details key={g.feature}>
                              <summary style={{cursor:'pointer',fontWeight:600,padding:'6px 0'}}>{`${g.title} (${selectedCount}/${g.items.length})`}</summary>
                              <div className="matrix" style={{marginTop:'6px'}}>
                                {g.items.map(p=>(
                                  <label key={p.feature+'/'+p.action}>
                                    <span>{humanAction(p.action)}</span>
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
                          );
                        })}
                        {role&&(()=>{
                          const added=grants.filter(g=>!role.permissions.some(r=>r.feature===g.feature&&r.action===g.action));
                          const removed=role.permissions.filter(r=>!grants.some(g=>g.feature===r.feature&&g.action===r.action));
                          if(!added.length&&!removed.length)return null;
                          return (
                            <div className="notice" role="status" style={{margin:0}}>
                              <strong>Unsaved permission changes (+{added.length} / −{removed.length})</strong>
                              <div style={{fontSize:'12.5px'}}>
                                {added.length>0&&<div><strong>+ Added:</strong> {added.slice(0,8).map(p=>humanAction(p.action)).join(', ')}{added.length>8?` +${added.length-8} more`:''}</div>}
                                {removed.length>0&&<div><strong>− Removed:</strong> {removed.slice(0,8).map(p=>humanAction(p.action)).join(', ')}{removed.length>8?` +${removed.length-8} more`:''}</div>}
                              </div>
                            </div>
                          );
                        })()}
                        <div className="action-row">
                          <button type="submit" className="primary" disabled={busy||!name.trim()}>{role?'Save role changes':'Create role'}</button>
                          {role&&grants.some(x=>x.feature==='sales'&&x.action==='confirm-cart')&&!['cash-intent','cash-complete','electronic-confirm','fulfill'].every(req=>grants.some(x=>x.feature==='sales'&&x.action===req))&&(
                            <button type="button" className="secondary" disabled={busy} onClick={()=>{
                              const missing=catalog.filter(ROLE_PRESETS.Cashier.match).filter(p=>!grants.some(x=>x.feature===p.feature&&x.action===p.action));
                              setGrants(prev=>[...prev,...missing]);
                            }}>+ Add Cashier payment &amp; handoff grants</button>
                          )}
                          {!name.trim()&&<span className="hint-text">Enter a role name or choose a preset on the left.</span>}
                        </div>
                      </form>
                    </section>
                  </div>
                ),
              },
            ]}
          />

          <Dialog open={addUserOpen} onClose={()=>setAddUserOpen(false)} title="Add named staff member" subtitle="They will sign in at this same website with their own username and password" variant="drawer-right">
            <form onSubmit={createUser} className="form-stack">
              <label>Full name (shown on receipts &amp; shifts)<input required maxLength={100} autoComplete="off" value={display} onChange={e=>setDisplay(e.target.value)} disabled={busy} placeholder="e.g. Maria Santos"/></label>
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

          <Dialog open={!!resetTarget} onClose={()=>setResetTarget(null)} title={resetTarget?`Reset password · ${resetTarget.displayName}`:'Reset password'} subtitle={resetTarget?`@${resetTarget.username} · Signs out all active sessions immediately`:''} variant="drawer-right">
            <form className="form-stack" onSubmit={e=>{
              e.preventDefault();
              if(!resetTarget)return;
              const secret=resetPasswordVal;
              const target=resetTarget;
              setResetPasswordVal('');
              void mutate(async()=>{await iam.resetPassword(branch,target.actorId,secret);setResetTarget(null);});
            }}>
              <label>New password (14 to 128 characters)<input required type="password" minLength={14} maxLength={128} autoComplete="new-password" value={resetPasswordVal} onChange={e=>setResetPasswordVal(e.target.value)} disabled={busy}/></label>
              <small className="muted">Share this new password privately with the staff member. They can change it afterwards under Account &amp; security.</small>
              <div className="action-row">
                <button type="submit" className="primary" disabled={busy||resetPasswordVal.length<14}>Reset password</button>
                <button type="button" className="secondary" onClick={()=>setResetTarget(null)}>Cancel</button>
              </div>
            </form>
          </Dialog>

          <ConfirmDialog
            open={!!pendingConfirm}
            onClose={()=>setPendingConfirm(null)}
            title={pendingConfirm?.title??''}
            subtitle={pendingConfirm?.subtitle}
            body={pendingConfirm?.body??''}
            confirmLabel={pendingConfirm?.confirmLabel}
            tone={pendingConfirm?.tone}
            busy={busy}
            onConfirm={()=>{
              const next=pendingConfirm;
              setPendingConfirm(null);
              if(next)void next.run();
            }}
          />
        </>
      )}
    </div>
  );
}
