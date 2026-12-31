import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {createHash} from 'node:crypto';
const origin='https://client-only.invalid', actor='11111111-1111-4111-8111-111111111111',branch='22222222-2222-4222-8222-222222222222',terminal='33333333-3333-4333-8333-333333333333',drawer='44444444-4444-4444-8444-444444444444';
const business='/api/v1/business/branches/'+branch;
const device='66666666-6666-4666-8666-666666666666',otherDevice='77777777-7777-4777-8777-777777777777',shift='88888888-8888-4888-8888-888888888888',sale='99999999-9999-4999-8999-999999999999',exchange='aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',otherBranch='bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',otherActor='cccccccc-cccc-4ccc-8ccc-cccccccccccc',doc='dddddddd-dddd-4ddd-8ddd-dddddddddddd';
// Browser-only fault injection against the actual compiled bundle. No server/DB,
// payment, TLS installation, or business acceptance is inferred from these tests.
async function fixture(context:BrowserContext,mode:'people'|'sales'|'financial'|'documents',retryStatus=200){
 const attempts:string[]=[];const unexpected:string[]=[];const allApi:string[]=[];
 const state={actor,revoked:false,revokeCount:0,revokeFault:false,revokeUnexpected:false,deviceId:mode==='financial'||mode==='sales'?device:undefined as string|undefined,deviceStatus:200,docFault:'mismatch',hold:null as Promise<void>|null};
 await context.route('**/*',async route=>{
  const req=route.request(),url=new URL(req.url()),p=url.pathname;
  if(/^\/(api|health)(\/|$)/.test(p))allApi.push(req.method()+' '+req.url());
  if(url.hostname!=='client-only.invalid'){await route.abort();return;}
  const json=(value:unknown,status=200)=>route.fulfill({status,contentType:'application/json',body:JSON.stringify(value)});
  if(p.startsWith('/api/')||p.startsWith('/health/')){
   if(p==='/health/live')return json({status:'live'});
   if(p==='/health/ready')return json({status:'ready'});
   if(p==='/api/v1/auth/revoke-all'){state.revokeCount++;if(state.revokeFault)return route.abort('failed');if(state.revokeUnexpected)return json({confirmed:true},200);state.revoked=true;return route.fulfill({status:204});}
   if(p==='/api/v1/auth/session'&&state.revoked)return json({code:'unauthenticated'},401);
   if(p==='/api/v1/auth/session')return json({actorId:state.actor,username:'client-test',displayName:'Client test',expiresAt:'2099-01-01T00:00:00Z'});
   if(p==='/api/v1/auth/csrf')return json({token:'client-only-csrf'});
   if(p==='/api/v1/platform/branches')return json([{branchId:branch,name:'Client test branch',isOwner:false}]);
   if(p==='/api/v1/platform/branches/'+branch+'/permissions')return json({branchId:branch,features:[{feature:mode==='financial'?'sales':mode,available:true,enabled:true},{feature:'platform',available:true,enabled:true},...(mode==='documents'?[{feature:'erp',available:true,enabled:true}]:[])],permissions:mode==='people'?[{feature:'people',action:'attendance.self'}]:mode==='documents'?[{feature:'documents',action:'read'},{feature:'documents',action:'reprint'},{feature:'erp',action:'procurement_read'}]:[{feature:'sales',action:'shift.read'},{feature:'sales',action:'open'},{feature:'platform',action:'device.pair'},...(mode==='financial'?['orders.read','cash-complete','cash-intent'].map(action=>({feature:'sales',action})):[])]});
   if(p==='/api/v1/platform/branches/'+branch+'/devices/current')return state.deviceStatus===200?json({terminalId:terminal,...(state.deviceId?{deviceId:state.deviceId}:{})}):json({code:'denied'},state.deviceStatus);
   if(p===business+'/erp/expense-category-risks'||p.startsWith(business+'/erp/credit-prep-entitlements'))return json([]);
   if(p===business+'/people/my-attendance')return json([]);
   if(p===business+'/sales/current-shift')return json(mode==='financial'?{shiftId:shift,terminalId:terminal,state:'Open',epoch:1,version:4,businessDate:'2026-12-01'}:null);
   if(p===business+'/sales/shift-lifecycle')return json(mode==='financial'?{snapshot:{lifecycleId:'pos_shift_cash_lifecycle',currentState:'ACTIVE',stateLabel:'Shift Active',operationalSurface:'UNLOCKED',blindPhase:false,allowedActions:['PAUSE_SHIFT','INITIATE_CLOSE'],blockedOperations:{},redactedFields:['expected_cash_centavos','cash_variance_centavos'],data:{activeShiftId:1,workstationName:'Actual terminal identity fixture',openingFloatCentavos:10000,pauseReason:null,closeReason:null,requiresVarianceAuthorization:false,lastClosedSummary:null,suggestedOpeningFloatCentavos:0,version:4}},custody:{shiftId:shift,drawerId:drawer,terminalId:terminal,cashierId:actor,epoch:1,version:4,dbState:'Open',businessDate:'2026-12-01',registerLabel:'Actual terminal identity fixture',countVersion:null,varianceNote:null,hasVarianceApproval:false,approvalId:null,approvalReason:null},lastClosedShiftId:null,lastClosingReference:null}:{snapshot:{lifecycleId:'pos_shift_cash_lifecycle',currentState:'CLOSED',stateLabel:'Register Closed',operationalSurface:'LOCKED',blindPhase:false,allowedActions:['OPEN_SHIFT'],blockedOperations:{CREATE_ORDER:'CREATE_ORDER: Counter is locked because no shift is active. Start a shift first.'},redactedFields:[],data:{activeShiftId:null,workstationName:null,openingFloatCentavos:0,pauseReason:null,closeReason:null,requiresVarianceAuthorization:false,lastClosedSummary:null,suggestedOpeningFloatCentavos:0,version:0}},custody:null,lastClosedShiftId:null,lastClosingReference:null});
   if(p===business+'/sales/orders')return json([{saleId:sale,description:'Fixture order',state:'Confirmed',quantity:1,totalCentavos:10000,paidCentavos:0,version:3,pendingExchange:{kind:'Cash',exchangeId:exchange,receivedCentavos:10000,changeCentavos:0,appliedCentavos:10000}}]);
   if(p===business+'/sales/delivery-status'||p===business+'/documents/prints'||p===business+'/erp/receiving-reports')return json([]);
   if(p===business+'/documents/registry')return json([{documentId:doc,sourceId:sale,kind:'RR',series:'INT-RR',number:1,state:'Issued',issuedAt:'2026-12-01T00:00:00Z'}]);
   if(['branch-policies','closing-disposition-policies','closing-daily-expenses','opening-additional-fundings','shift-cash-transfers','shift-obligation-handovers'].some(path=>p===business+'/erp/'+path)||p===business+'/erp/printer-configs')return json([]);
   if(p===business+'/erp/opening-float-policies')return json([{revisionId:doc,drawerId:drawer,amountCentavos:10000,enabled:true}]);
   if(p===business+'/sales/registers')return json([{drawerId:drawer,terminalId:terminal,label:'Actual terminal identity fixture',enabled:true}]);
   if((p===business+'/people/clock-in'||p===business+'/sales/open'||p===business+'/sales/cash-complete'||p===business+'/documents/reprint')&&req.method()==='POST'){
    expect(req.headers()['x-csrf-token']).toBe('client-only-csrf');
    attempts.push(req.postData()??'');
    if(state.hold)await state.hold;
    if(mode==='documents'){const command=JSON.parse(attempts[attempts.length-1]).command,bytes=Buffer.from('<h1>INTERNAL RECORD — NON-FISCAL</h1>');return json({replayed:attempts.length>1,result:{printId:state.docFault==='mismatch'?otherDevice:command.printId,documentId:command.documentId,mediaType:'text/html',base64:bytes.toString('base64'),sha256:state.docFault==='digest'?'0'.repeat(64):createHash('sha256').update(bytes).digest('hex')}});}
    if(attempts.length===1)return route.abort('failed');
    if(retryStatus!==200)return json({code:'denied'},retryStatus);
    return json({replayed:true,result:mode==='financial'?{saleId:sale,exchangeId:exchange,version:4}: {attendanceId:'55555555-5555-4555-8555-555555555555'}});
   }
   unexpected.push(req.method()+' '+p);return json({code:'not_fixture'},404);
  }
  if(req.method()!=='GET'||!(p==='/'||/^\/assets\/[A-Za-z0-9_.-]+$/.test(p))){await route.abort();return;}
  const file=resolve(process.cwd(),'dist-operational',p==='/'?'index.html':p.slice(1));
  const type=p==='/'?'text/html':p.endsWith('.css')?'text/css':'application/javascript';
  await route.fulfill({status:200,contentType:type,body:await readFile(file)});
 });
 return{attempts,unexpected,allApi,state};
}
test('lost response survives new tab and exact replay',async({context,page})=>{
 const f=await fixture(context,'people');
 await page.goto(origin+'/#/people');
 await expect(page.getByRole('button',{name:'Clock in',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'Clock in',exact:true}).click();
 await expect(page.getByText('Submission status uncertain — new changes paused.',{exact:true})).toBeVisible();
 await expect.poll(()=>f.attempts.length).toBe(1);
 await expect(page.getByRole('button',{name:'Recheck exact request',exact:true})).toBeEnabled();
 expect(f.attempts).toHaveLength(1);
 const other=await context.newPage();await other.goto(origin+'/#/people');
 await expect(other.getByRole('button',{name:'Clock in',exact:true})).toBeDisabled();
 await expect(other.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 await other.getByRole('button',{name:'Recheck exact request'}).click();
 await expect(other.getByText('Already recorded on server',{exact:true})).toBeVisible();
 expect(f.attempts).toHaveLength(2);expect(f.attempts[1]).toBe(f.attempts[0]);expect(f.unexpected).toEqual([]);
});
test('403 after uncertain response retains command through reload',async({context,page})=>{
 const f=await fixture(context,'people',403);
 await page.goto(origin+'/#/people');
 await page.getByRole('button',{name:'Clock in',exact:true}).click();
 await expect(page.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 await page.getByRole('button',{name:'Recheck exact request'}).click();
 await expect.poll(()=>f.attempts.length).toBe(2);
 await page.reload();
 await expect(page.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 await expect(page.getByRole('button',{name:'Clock in',exact:true})).toBeDisabled();
 expect(f.attempts[1]).toBe(f.attempts[0]);expect(f.unexpected).toEqual([]);
});
test('paired replay refuses missing authoritative original device ID',async({context,page})=>{
 const f=await fixture(context,'sales');
 await page.goto(origin+'/#/pos');
 await page.goto(origin+'/#/pos/shift');
 await page.getByRole('button',{name:'Next: Count opening float →',exact:true}).click();
 await page.getByLabel('Physical opening cash counted (PHP)',{exact:true}).fill('100');
 await page.getByLabel('Opening count note / reference',{exact:true}).fill('Synthetic verified opening count');
 await page.getByRole('button',{name:'Next: Review & open →',exact:true}).click();
 await expect(page.getByRole('button',{name:'Open shift',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'Open shift',exact:true}).click();
 await expect(page.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 f.state.deviceId=undefined;await page.reload();
 await page.getByRole('button',{name:'Recheck exact request'}).click();
 await expect(page.getByText('Original verified device custody cannot be re-established. Supervisor reconciliation required.',{exact:true})).toBeVisible();
 expect(f.attempts).toHaveLength(1);expect(f.unexpected).toEqual([]);
});
test('operational HTTP refuses before any API request',async({context,page})=>{
 const f=await fixture(context,'people');
 await page.goto('http://client-only.invalid/#/login');
 await expect(page.getByRole('heading',{name:'Secure connection required'})).toBeVisible();
 expect(f.allApi).toEqual([]);expect(f.attempts).toEqual([]);expect(f.unexpected).toEqual([]);
});

const retry=(page:import('../../web/node_modules/@playwright/test').Page)=>page.getByRole('button',{name:'Recheck exact request'});
const complete=(page:import('../../web/node_modules/@playwright/test').Page)=>page.getByRole('button',{name:/Confirm cash received/});
async function openFinancial(page:import('../../web/node_modules/@playwright/test').Page){
 await page.goto(origin+'/#/pos');await expect(complete(page)).toBeEnabled();
 page.on('dialog',d=>void d.accept());
}
async function startFinancial(page:import('../../web/node_modules/@playwright/test').Page){
 await openFinancial(page);await complete(page).click();await expect(retry(page)).toBeEnabled();
}
test('financial completion lost response reload replays identical verified device envelope',async({context,page})=>{
 const f=await fixture(context,'financial');await startFinancial(page);
 const body=JSON.parse(f.attempts[0]);expect(body.command).toEqual({custody:{shiftId:shift,terminalId:terminal,epoch:1,version:4},saleId:sale,saleVersion:3,exchangeId:exchange});
 await page.reload();await expect(retry(page)).toBeEnabled();await expect(complete(page)).toBeDisabled();await retry(page).click();
 await expect(page.getByText('Payment completed',{exact:true})).toBeVisible();await expect(page.getByText(/already recorded earlier — no duplicate change was made/)).toBeVisible();expect(f.attempts).toHaveLength(2);expect(f.attempts[1]).toBe(f.attempts[0]);expect(f.unexpected).toEqual([]);
});
for(const fault of ['changed-device','revoked-device','changed-actor','stale-version'] as const){
 test('financial completion retains original envelope on '+fault,async({context,page})=>{
  const f=await fixture(context,'financial',fault==='stale-version'?409:200);await startFinancial(page);
  if(fault==='changed-device')f.state.deviceId=otherDevice;
  if(fault==='revoked-device')f.state.deviceStatus=403;
  if(fault==='changed-actor')f.state.actor=otherActor;
  await retry(page).click();
  if(fault==='revoked-device'){await expect.poll(()=>f.allApi.filter(x=>x.includes('/devices/current')).length).toBe(2);f.state.deviceStatus=200;await page.reload();}
  else await expect(page.getByRole('alert').filter({hasText:fault==='changed-device'?'Original verified device custody':fault==='changed-actor'?'Named operator changed':'Conflict. Refresh server state'})).toBeVisible();
  expect(f.attempts).toHaveLength(fault==='stale-version'?2:1);
  if(fault==='stale-version')expect(f.attempts[1]).toBe(f.attempts[0]);
  f.state.actor=actor;await page.reload();await expect(retry(page)).toBeEnabled();await expect(complete(page)).toBeDisabled();
 });
}
test('branch mismatch in retained financial envelope refuses before send',async({context,page})=>{
 const f=await fixture(context,'financial');await startFinancial(page);
 await page.evaluate(async ({actor,branch,otherBranch})=>{const db=await new Promise<IDBDatabase>((resolve,reject)=>{const r=indexedDB.open('cafe-operational-recovery',1);r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);});await new Promise<void>((resolve,reject)=>{const tx=db.transaction('pending','readwrite'),store=tx.objectStore('pending'),key='v1/'+actor+'/'+branch,r=store.get(key);r.onsuccess=()=>store.put({...r.result,branch:otherBranch},key);tx.oncomplete=()=>resolve();tx.onabort=()=>reject(tx.error);});db.close();},{actor,branch,otherBranch});
 await page.reload();await expect(page.getByRole('alert').filter({hasText:'Recovery storage unavailable or invalid'})).toBeVisible();await expect(complete(page)).toBeDisabled();expect(f.attempts).toHaveLength(1);
});
test('competing tabs serialize submissions while first financial completion is in flight',async({context,page})=>{
 const f=await fixture(context,'financial');await openFinancial(page);const other=await context.newPage();await openFinancial(other);
 let release!:()=>void;f.state.hold=new Promise<void>(r=>{release=r;});
 try{await complete(page).click();await expect.poll(()=>f.attempts.length).toBe(1);
  // The competing tab may observe the retained record before its click. Attempt
  // exact replay instead if it is already fenced; both must refuse while lock held.
  const second=await complete(other).isEnabled()?complete(other):retry(other);await expect(second).toBeEnabled();await second.click();
  await expect(other.getByRole('alert').filter({hasText:/Another tab|Unresolved physical custody/}).first()).toBeVisible();expect(f.attempts).toHaveLength(1);
 }finally{release();f.state.hold=null;}
 await expect(retry(page)).toBeEnabled();expect(f.attempts).toHaveLength(1);
});
test('physical completion storage write failure holds new writes and sends nothing',async({context,page})=>{
 const f=await fixture(context,'financial');await openFinancial(page);
 await page.evaluate(()=>{IDBObjectStore.prototype.put=function(){throw new DOMException('Injected write failure','QuotaExceededError');};});
 await complete(page).click();await expect(page.getByText('Unresolved cash custody — new changes paused.',{exact:true})).toBeVisible();await expect(complete(page)).toBeDisabled();expect(f.attempts).toEqual([]);
});
test('physical completion competing session lock before persistence sends nothing and holds custody',async({context,page})=>{
 const f=await fixture(context,'financial');await openFinancial(page);
 const other=await context.newPage();await other.goto(origin+'/#/pos');
 await other.evaluate(()=>{void navigator.locks.request('cafe-operational/session',()=>new Promise<void>(()=>{}));});
 await expect.poll(()=>page.evaluate(async()=> (await navigator.locks.query()).held?.some(x=>x.name==='cafe-operational/session'))).toBe(true);
 await complete(page).click();await expect(page.getByText('Unresolved cash custody — new changes paused.',{exact:true})).toBeVisible();await expect(complete(page)).toBeDisabled();expect(f.attempts).toEqual([]);await other.close();
});
test('unavailable durable storage blocks physical completion before click',async({context,page})=>{
 await context.addInitScript(()=>{Object.defineProperty(window,'indexedDB',{value:undefined});});
 const f=await fixture(context,'financial');await page.goto(origin+'/#/pos');await expect(page.getByRole('alert').filter({hasText:'Recovery storage unavailable or invalid'})).toBeVisible();await expect(complete(page)).toBeDisabled();expect(f.attempts).toEqual([]);
});
for(const fault of ['mismatch','digest']){
 test('document '+fault+' receipt retains exact request across reload',async({context,page})=>{
  const f=await fixture(context,'documents');f.state.docFault=fault;await page.goto(origin+'/#/documents');
  await page.getByRole('button',{name:'Actions',exact:true}).click();await page.getByLabel('Reason for copy or void',{exact:true}).fill('Client-only integrity test');
  await page.getByRole('button',{name:'Generate HTML copy'}).click();await expect(retry(page)).toBeEnabled();await expect(page.getByRole('button',{name:'Download HTML copy'})).toHaveCount(0);
  await page.reload();await expect(retry(page)).toBeEnabled();f.state.docFault='valid';await retry(page).click();
  await expect(page.getByRole('button',{name:'Download HTML copy'})).toBeEnabled();expect(f.attempts).toHaveLength(2);expect(f.attempts[1]).toBe(f.attempts[0]);expect(f.unexpected).toEqual([]);
 });
}

async function pendingBytes(page:import('../../web/node_modules/@playwright/test').Page){return page.evaluate(async()=>{const db=await new Promise<IDBDatabase>((resolve,reject)=>{const r=indexedDB.open('cafe-operational-recovery',1);r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);});const value=await new Promise<unknown>((resolve,reject)=>{const tx=db.transaction('pending'),r=tx.objectStore('pending').getAll();r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);});db.close();return JSON.stringify(value);});}
for(const uncertain of [false,true])test('account revocation preserves retained request with '+(uncertain?'uncertain':'confirmed')+' outcome',async({context,page})=>{
 const f=await fixture(context,'people');await page.goto(origin+'/#/people');await page.getByRole('button',{name:'Clock in',exact:true}).click();await expect(retry(page)).toBeEnabled();const before=await pendingBytes(page);expect(JSON.parse(before)).toHaveLength(1);
 await page.goto(origin+'/#/account/security');await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();await page.getByRole('button',{name:'Cancel',exact:true}).click();expect(f.state.revokeCount).toBe(0);expect(await pendingBytes(page)).toBe(before);
 f.state.revokeFault=uncertain;await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();await page.getByRole('button',{name:'Confirm all-session sign-out',exact:true}).click();
 await expect(page.getByRole('status').filter({hasText:uncertain?'All-session sign-out is not confirmed.':'All sessions for this account were signed out by the server.'})).toBeVisible();expect(f.state.revokeCount).toBe(1);expect(await pendingBytes(page)).toBe(before);expect(f.attempts).toHaveLength(1);expect(f.unexpected).toEqual([]);
 if(uncertain){await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();await expect(page.getByText('All sessions for this account were signed out by the server.',{exact:true})).toHaveCount(0);}
});
for(const fault of ['changed-actor','competing-lock'])test('account revocation refuses '+fault+' before POST',async({context,page})=>{
 const f=await fixture(context,'people');await page.goto(origin+'/#/account/security');await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();let other:import('../../web/node_modules/@playwright/test').Page|undefined;
 if(fault==='changed-actor')f.state.actor=otherActor;else{other=await context.newPage();await other.goto(origin+'/#/people');await other.evaluate(()=>{void navigator.locks.request('cafe-operational/session',()=>new Promise<void>(()=>{}));});await expect.poll(()=>page.evaluate(async()=>(await navigator.locks.query()).held?.some(x=>x.name==='cafe-operational/session'))).toBe(true);}
 try{await page.getByRole('button',{name:'Confirm all-session sign-out',exact:true}).click();await expect(page.getByRole('alert').filter({hasText:fault==='changed-actor'?'Named operator changed':'Another tab is handling this session'})).toBeVisible();expect(f.state.revokeCount).toBe(0);}finally{await other?.close();}
});

test('account revocation requires exact 204 even when unexpected 200 claims success',async({context,page})=>{
 const f=await fixture(context,'people');await page.goto(origin+'/#/people');await page.getByRole('button',{name:'Clock in',exact:true}).click();await expect(retry(page)).toBeEnabled();const before=await pendingBytes(page);
 f.state.revokeUnexpected=true;await page.goto(origin+'/#/account/security');await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();await page.getByRole('button',{name:'Confirm all-session sign-out',exact:true}).click();
 await expect(page.getByRole('status').filter({hasText:'All-session sign-out is not confirmed.'})).toBeVisible();await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();expect(await pendingBytes(page)).toBe(before);expect(f.state.revokeCount).toBe(1);expect(f.attempts).toHaveLength(1);expect(f.state.revoked).toBe(false);await expect(page.getByText('All sessions for this account were signed out by the server.',{exact:true})).toHaveCount(0);expect(f.unexpected).toEqual([]);
});

test('operational parked resume stays with the original Counter across tabs, storage faults and replay',async({context,page},info)=>{
 test.setTimeout(60000);
 const f=await fixture(context,'financial');
 const draftId=crypto.randomUUID(),variantId=crypto.randomUUID(),revision=crypto.randomUUID();
 const line={variantId,revision,quantity:2,modifierRevisionId:crypto.randomUUID(),modifiers:[{groupId:crypto.randomUUID(),optionIds:[crypto.randomUUID()]}]};
 const attempts:string[]=[];
 const scope='cafe-operational/'+actor+'/'+branch;
 const saved=()=>page.evaluate(async key=>{
  const db=await new Promise<IDBDatabase>(resolve=>{const req=indexedDB.open('cafe-operational-recovery');req.onsuccess=()=>resolve(req.result);});
  try{return await new Promise<any>(resolve=>{const req=db.transaction('pending').objectStore('pending').get(key);req.onsuccess=()=>resolve(req.result??null);});}
  finally{db.close();}
 },'v1/'+actor+'/'+branch);
 await context.route('**/api/v1/**',async route=>{
  const request=route.request(),path=new URL(request.url()).pathname;
  const json=(data:unknown)=>route.fulfill({json:data});
  if(path.endsWith('/permissions'))return json({branchId:branch,features:['sales','people'].map(feature=>({feature,available:true,enabled:true})),permissions:[...['shift.read','orders.read','menu.read','confirm-cart'].map(action=>({feature:'sales',action})),{feature:'people',action:'attendance.self'}]});
  if(path===business+'/sales/menu')return json([{variantId,revisionId:revision,description:'Coffee',unitCentavos:12000,availableQuantity:10}]);
  if(path===business+'/sales/orders'||path===business+'/erp/cafe-tables')return json([]);
  if(path===business+'/erp/order-drafts')return json(attempts.length?[]:[{draftId,channel:'Counter',tableLabel:'Recovery table',version:4,state:'Parked',lines:[line]}]);
  if(path===business+'/erp/order-draft-close'){
   expect(request.headers()['x-csrf-token']).toBe('client-only-csrf');
   attempts.push(request.postData()!);
   if(attempts.length===1)return route.abort('failed');
   return json({result:{draftId,state:'Resumed',version:5},replayed:true});
  }
  return route.fallback();
 });
 await page.goto(origin+'/#/pos/open-orders');
 await page.getByRole('button',{name:'Resume into cart'}).click();
 const recheck=page.getByRole('button',{name:'Recheck exact request'});
 await expect(recheck).toBeEnabled();
 const first=await saved();
 expect(first).toMatchObject({actor,branch,resume:{scope,lines:[line]}});
 expect(JSON.stringify(first.op.body)).toBe(attempts[0]);
 const other=await context.newPage();await other.goto(origin+'/#/pos/open-orders');
 await expect(other.getByText(/Return to Counter in the original tab/)).toBeVisible();
 await expect(other.getByRole('button',{name:'Recheck exact request'})).toBeDisabled();
 await expect.poll(()=>saved()).toEqual(first);
 expect(await other.evaluate(k=>sessionStorage.getItem(k+'/cart'),scope)).toBeNull();
 await page.goto(origin+'/#/people');
 await expect(recheck).toBeDisabled();
 await expect(page.getByText(/Return to Counter in the original tab/)).toBeVisible();
 expect(attempts).toHaveLength(1);
 await page.goto(origin+'/#/pos/open-orders');
 f.state.actor=otherActor;
 await recheck.click();await expect(recheck).toBeEnabled();
 expect(attempts).toHaveLength(1);expect(await saved()).toEqual(first);
 f.state.actor=actor;
 await page.evaluate(()=>{
  const put=Storage.prototype.setItem;
  Storage.prototype.setItem=function(k,v){if(k.endsWith('/cart'))throw Error('Injected cart fault');put.call(this,k,v);};
 });
 await recheck.click();await expect(recheck).toBeEnabled();
 await expect.poll(async()=>(await saved())?.resume.receipt?.result?.draftId).toBe(draftId);
 expect((await saved()).op).toEqual(first.op);
 await expect(page.getByRole('status').filter({hasText:'Submitting…'})).toHaveCount(0);
 await expect(page.getByText('Submitting…',{exact:true}).filter({visible:true})).toHaveCount(0);
 await expect(page.getByText(/The server resumed the order/)).toBeVisible();
 await page.screenshot({path:info.outputPath('operational-hold.png')});
 await page.reload();
 await page.evaluate(()=>{
  const remove=IDBObjectStore.prototype.delete;
  IDBObjectStore.prototype.delete=function(key){if(this.name==='pending')throw Error('Injected retirement fault');return remove.call(this,key);};
 });
 await recheck.click();
 const cart=()=>page.evaluate(k=>JSON.parse(sessionStorage.getItem(k+'/cart')??'[]'),scope);
 await expect.poll(cart).toMatchObject([line]);
 await expect(recheck).toBeEnabled();const acknowledged=await saved();expect(acknowledged.op).toEqual(first.op);
 await page.reload();
 await page.evaluate(()=>{
  const remove=Storage.prototype.removeItem;
  Storage.prototype.removeItem=function(k){if(k.endsWith('/awaiting-resume'))throw Error('Injected marker removal fault');remove.call(this,k);};
 });
 await recheck.click();await expect(recheck).toHaveCount(0);
 expect(await saved()).toBeNull();expect(attempts).toHaveLength(4);
 expect(new Set(attempts).size).toBe(1);expect(await cart()).toMatchObject([line]);
 await page.getByRole('button',{name:'Clear',exact:true}).click();
 await expect.poll(cart).toEqual([]);
 await page.reload();await expect(page.getByText('Parked order drafts',{exact:true})).toBeVisible();
 expect(await cart()).toEqual([]);
 // Simulate redelivery of the retained, acknowledged record after a real Clear.
 // The failed marker removal must leave a durable adopted stamp, never a new cart.
 await page.evaluate(async ({key,record})=>{
  const db=await new Promise<IDBDatabase>(resolve=>{const r=indexedDB.open('cafe-operational-recovery');r.onsuccess=()=>resolve(r.result);});
  const tx=db.transaction('pending','readwrite',{durability:'strict'});
  tx.objectStore('pending').put(record,key);
  await new Promise<void>((resolve,reject)=>{tx.oncomplete=()=>resolve();tx.onabort=()=>reject(tx.error);});
  db.close();window.dispatchEvent(new Event('focus'));
 },{key:'v1/'+actor+'/'+branch,record:acknowledged});
 await recheck.click();await expect(recheck).toHaveCount(0);
 expect(attempts).toHaveLength(5);expect(new Set(attempts).size).toBe(1);
 expect(await saved()).toBeNull();expect(await cart()).toEqual([]);
 expect(await other.evaluate(k=>sessionStorage.getItem(k+'/cart'),scope)).toBeNull();
 expect(f.allApi.filter(p=>p.startsWith('POST ')&&p.includes('/business/'))).toEqual([]);
 await info.attach('operational-resume',{body:JSON.stringify({first,attempts,afterClear:await cart()}),contentType:'application/json'});
});
