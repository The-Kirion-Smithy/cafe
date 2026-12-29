import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';

const origin='https://client-only.invalid';
const actor='11111111-1111-4111-8111-111111111111';
const branch='22222222-2222-4222-8222-222222222222';
const terminal='33333333-3333-4333-8333-333333333333';
const drawer='44444444-4444-4444-8444-444444444444';
const device='66666666-6666-4666-8666-666666666666';
const policyRev='dddddddd-dddd-4ddd-8ddd-dddddddddddd';
const variantId='eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee';
const revId='ffffffff-ffff-4fff-8fff-ffffffffffff';
const business='/api/v1/business/branches/'+branch;

type SimState='CLOSED'|'ACTIVE'|'PAUSED'|'CLOSING_BLIND_COUNT'|'CLOSING_RECONCILIATION'|'CLOSING_AUTHORIZATION';

function makeLifecycleHarness(context:BrowserContext,simulateVariance=false){
 const sim={
  state:'CLOSED' as SimState,
  shiftId:null as string|null,
  version:0,
  openingCentavos:0,
  expectedCentavos:0,
  countedCentavos:null as number|null,
  pauseReason:null as string|null,
  pausedAtUtc:null as string|null,
  closeReason:null as string|null,
  varianceNote:null as string|null,
  lastClosedSummary:null as Record<string,unknown>|null,
  lastClosingReference:null as string|null,
 };

 function dbState(){
  switch(sim.state){
   case 'ACTIVE': return 'Open';
   case 'PAUSED': return 'Paused';
   case 'CLOSING_BLIND_COUNT': return 'ClosingBlindCount';
   case 'CLOSING_RECONCILIATION': return 'Counted';
   case 'CLOSING_AUTHORIZATION': return 'ClosingAuthorization';
   default: return 'Closed';
  }
 }

 function snapshot(){
  const reveal=sim.state==='CLOSING_RECONCILIATION'||sim.state==='CLOSING_AUTHORIZATION';
  const variance=sim.countedCentavos!==null?sim.countedCentavos-sim.expectedCentavos:null;
  const needsAuth=reveal&&variance!==null&&variance!==0;
  const allowedActions:string[]=
   sim.state==='CLOSED'?['OPEN_SHIFT']:
   sim.state==='ACTIVE'?['PAUSE_SHIFT','INITIATE_CLOSE']:
   sim.state==='PAUSED'?['RESUME_SHIFT','INITIATE_CLOSE']:
   sim.state==='CLOSING_BLIND_COUNT'?['SUBMIT_BLIND_COUNT']:
   sim.state==='CLOSING_RECONCILIATION'?(needsAuth?['REQUEST_VARIANCE_AUTHORIZATION']:['FINALIZE_CLOSE']):
   [];
  const operationalSurface=
   sim.state==='ACTIVE'?'UNLOCKED':
   sim.state==='CLOSED'||sim.state==='PAUSED'?'LOCKED':'PROGRESSIVE_STEP';
  const label=
   sim.state==='ACTIVE'?'Shift Active':
   sim.state==='PAUSED'?'Shift Paused':
   sim.state==='CLOSING_BLIND_COUNT'?'Closing: Blind Cash Count':
   sim.state==='CLOSING_RECONCILIATION'?'Closing: Reconciliation & Review':
   sim.state==='CLOSING_AUTHORIZATION'?'Closing: Variance Authorization':
   'Register Closed';
  const blocked=sim.state==='ACTIVE'?{}:{
   CREATE_ORDER:`CREATE_ORDER: Counter is locked in state ${sim.state}.`,
   RECORD_PAYMENT:`RECORD_PAYMENT: Counter is locked in state ${sim.state}.`,
  };
  return {
   snapshot:{
    lifecycleId:'pos_shift_cash_lifecycle',
    currentState:sim.state,
    stateLabel:label,
    operationalSurface,
    blindPhase:sim.state==='CLOSING_BLIND_COUNT',
    allowedActions,
    blockedOperations:blocked,
    redactedFields:sim.state==='CLOSING_BLIND_COUNT'?['expected_cash_centavos','cash_variance_centavos','total_cash_sales_centavos']:sim.state==='ACTIVE'||sim.state==='PAUSED'?['expected_cash_centavos','cash_variance_centavos']:[],
    data:{
     activeShiftId:sim.shiftId?1:null,
     workstationName:sim.shiftId?'Main Counter #1':null,
     openedByUserId:sim.shiftId?1:null,
     openedAtUtc:sim.shiftId?'2026-12-29T01:00:00Z':null,
     openingFloatCentavos:sim.openingCentavos,
     pauseReason:sim.pauseReason,
     pausedAtUtc:sim.pausedAtUtc,
     closeReason:sim.closeReason,
     countedCashCentavos:sim.countedCentavos,
     expectedCashCentavos:reveal?sim.expectedCentavos:null,
     cashVarianceCentavos:reveal?variance:null,
     retainedFloatCentavos:sim.countedCentavos!==null?0:null,
     remittedCashCentavos:sim.countedCentavos,
     requiresVarianceAuthorization:needsAuth,
     lastClosedSummary:sim.lastClosedSummary,
     suggestedOpeningFloatCentavos:0,
     version:sim.version,
    },
   },
   custody:sim.shiftId?{
    shiftId:sim.shiftId,
    drawerId:drawer,
    terminalId:terminal,
    cashierId:actor,
    epoch:1,
    version:sim.version,
    dbState:dbState(),
    businessDate:'2026-12-29',
    registerLabel:'Main Counter #1',
    countVersion:sim.countedCentavos!==null?sim.version:null,
    varianceNote:sim.varianceNote,
    hasVarianceApproval:false,
    approvalId:null,
    approvalReason:null,
   }:null,
   lastClosedShiftId:sim.lastClosedSummary?'99999999-9999-4999-8999-999999999999':null,
   lastClosingReference:sim.lastClosingReference,
  };
 }

 const ready=context.route('**/*',async route=>{
  const req=route.request(),url=new URL(req.url()),p=url.pathname;
  if(url.hostname!=='client-only.invalid'){await route.abort();return;}
  const json=(value:unknown,status=200)=>route.fulfill({status,contentType:'application/json',body:JSON.stringify(value)});
  if(p.startsWith('/api/')||p.startsWith('/health/')){
   if(p==='/health/live')return json({status:'live'});
   if(p==='/health/ready')return json({status:'ready'});
   if(p==='/api/v1/auth/session')return json({actorId:actor,username:'cashier1',displayName:'Maya Santos',expiresAt:'2099-01-01T00:00:00Z'});
   if(p==='/api/v1/auth/csrf')return json({token:'lifecycle-csrf'});
   if(p==='/api/v1/platform/branches')return json([{branchId:branch,name:'Salryn Cafe Flagship',isOwner:false}]);
   if(p==='/api/v1/platform/branches/'+branch+'/permissions')return json({
    branchId:branch,
    features:[{feature:'sales',available:true,enabled:true},{feature:'erp',available:true,enabled:true},{feature:'platform',available:true,enabled:true}],
    permissions:[
     ...['shift.read','menu.read','orders.read','open','confirm-cart','cash-intent','cash-complete','electronic-confirm','blind-view','count','close','fulfill'].map(action=>({feature:'sales',action})),
     {feature:'platform',action:'device.pair'},
    ],
   });
   if(p==='/api/v1/platform/branches/'+branch+'/devices/current')return json({terminalId:terminal,deviceId:device});
   if(p===business+'/sales/shift-lifecycle')return json(snapshot());
   if(p===business+'/sales/current-shift')return json(sim.shiftId?{shiftId:sim.shiftId,drawerId:drawer,terminalId:terminal,epoch:1,version:sim.version,state:dbState(),businessDate:'2026-12-29',pauseReason:sim.pauseReason,pausedAt:sim.pausedAtUtc,closeReason:sim.closeReason,varianceNote:sim.varianceNote}:null);
   if(p===business+'/sales/registers')return json([{drawerId:drawer,terminalId:terminal,enabled:true,label:'Main Counter #1'}]);
   if(p===business+'/sales/menu')return json([{variantId:variantId,revisionId:revId,description:'Spanish Latte (12oz)',unitCentavos:15000,availableQuantity:25}]);
   if(p===business+'/erp/opening-float-policies')return json([{revisionId:policyRev,drawerId:drawer,amountCentavos:200000,enabled:true,fundingMode:'FixedFloat'}]);
   if(p===business+'/sales/open'&&req.method()==='POST'){
    const body=req.postDataJSON();
    sim.shiftId=body.command.shiftId;
    sim.openingCentavos=body.command.openingCentavos;
    sim.expectedCentavos=body.command.openingCentavos+(simulateVariance?15000:15000);
    sim.version=1;
    sim.state='ACTIVE';
    sim.lastClosedSummary=null;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:1,state:'Open'}});
   }
   if(p===business+'/sales/pause'&&req.method()==='POST'){
    const body=req.postDataJSON();
    sim.state='PAUSED';
    sim.pauseReason=body.command.reason;
    sim.pausedAtUtc='2026-12-29T04:15:00Z';
    sim.version++;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:sim.version,state:'Paused'}});
   }
   if(p===business+'/sales/resume'&&req.method()==='POST'){
    sim.state='ACTIVE';
    sim.pauseReason=null;
    sim.pausedAtUtc=null;
    sim.version++;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:sim.version,state:'Open'}});
   }
   if(p===business+'/sales/initiate-close'&&req.method()==='POST'){
    const body=req.postDataJSON();
    sim.state='CLOSING_BLIND_COUNT';
    sim.closeReason=body.command.reason;
    sim.pauseReason=null;
    sim.version++;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:sim.version,state:'ClosingBlindCount'}});
   }
   if(p===business+'/sales/count'&&req.method()==='POST'){
    const body=req.postDataJSON();
    sim.countedCentavos=body.command.actualCentavos;
    sim.state='CLOSING_RECONCILIATION';
    sim.version++;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:sim.version,state:'Counted'}});
   }
   if(p===business+'/sales/request-variance-authorization'&&req.method()==='POST'){
    const body=req.postDataJSON();
    sim.varianceNote=body.command.varianceNote;
    sim.state='CLOSING_AUTHORIZATION';
    sim.version++;
    return json({replayed:false,result:{shiftId:sim.shiftId,epoch:1,version:sim.version,state:'ClosingAuthorization'}});
   }
   if(p===business+'/sales/close'&&req.method()==='POST'){
    const variance=(sim.countedCentavos??0)-sim.expectedCentavos;
    sim.lastClosingReference='SC-000042';
    sim.lastClosedSummary={
     shiftId:1,
     workstationName:'Main Counter #1',
     openedByUserId:1,
     closedByUserId:1,
     varianceApprovedByUserId:null,
     closeReason:sim.closeReason??'End of shift',
     openingFloatCentavos:sim.openingCentavos,
     countedCashCentavos:sim.countedCentavos??0,
     expectedCashCentavos:sim.expectedCentavos,
     cashVarianceCentavos:variance,
     remittedCashCentavos:sim.countedCentavos??0,
     retainedFloatCentavos:0,
     varianceFlagged:variance!==0,
     metersDeferred:false,
     openedAtUtc:'2026-12-29T01:00:00Z',
     closedAtUtc:'2026-12-29T09:00:00Z',
    };
    const closedId=sim.shiftId;
    sim.shiftId=null;
    sim.state='CLOSED';
    sim.countedCentavos=null;
    sim.closeReason=null;
    sim.varianceNote=null;
    sim.version++;
    return json({replayed:false,result:{shiftId:closedId,epoch:1,version:sim.version,state:'Closed'}});
   }
   return json([]);
  }
  if(req.method()!=='GET'||!(p==='/'||/^\/assets\/[A-Za-z0-9_.-]+$/.test(p))){await route.abort();return;}
  const file=resolve(process.cwd(),'dist-operational',p==='/'?'index.html':p.slice(1));
  const type=p==='/'?'text/html':p.endsWith('.css')?'text/css':'application/javascript';
  await route.fulfill({status:200,contentType:type,body:await readFile(file)});
 });
 return {ready,sim};
}

test('UI-LC-01 to UI-LC-04: Desktop (1440x900) full progressive lifecycle, mid-close reload, variance auth, and post-close re-lock',async({browser},info)=>{
 const context=await browser.newContext({viewport:{width:1440,height:900}});
 try{
  const h=makeLifecycleHarness(context);
  await h.ready;
  const page=await context.newPage();

  // 1. UI-LC-01: CLOSED counter locks menu/cart and presents Open Shift workflow directly
  await page.goto(origin+'/#/pos');
  await expect(page.getByText('Register Closed').first()).toBeVisible();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);
  await page.screenshot({path:join(info.outputDir,'01-desktop-closed-locked.png'),fullPage:true});

  // 2. Open shift progressively
  await page.getByRole('button',{name:'Next: Count opening float →',exact:true}).click();
  await page.getByLabel('Physical opening cash counted (PHP)',{exact:true}).fill('2000.00');
  await page.getByLabel('Opening count note / reference',{exact:true}).fill('Morning drawer count');
  await page.getByRole('button',{name:'Next: Review & open →',exact:true}).click();
  await page.getByRole('button',{name:'Open shift',exact:true}).click();

  // 3. ACTIVE unlocks Menu catalog & Checkout rail
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toBeVisible();
  await expect(page.getByText('Spanish Latte (12oz)')).toBeVisible();
  await page.screenshot({path:join(info.outputDir,'02-desktop-active-unlocked.png'),fullPage:true});

  // 4. Pause locks counter; Resume unlocks counter
  await page.getByRole('button',{name:'Pause Shift',exact:true}).click();
  await page.getByRole('button',{name:'Confirm pause',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Shift paused — counter locked',exact:true})).toBeVisible();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);
  await page.screenshot({path:join(info.outputDir,'03-desktop-paused-locked.png'),fullPage:true});
  await page.getByRole('button',{name:'Resume shift',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toBeVisible();

  // 5. Initiate Close -> CLOSING_BLIND_COUNT (counter locked, expected cash strictly hidden)
  await page.getByRole('button',{name:'Close Shift…',exact:true}).click();
  await page.getByRole('button',{name:'Lock counter & start blind count',exact:true}).click();
  await expect(page.getByText('Blind count confidentiality active',{exact:true})).toBeVisible();
  await expect(page.getByText('Hidden until count submitted')).toBeVisible();
  await expect(page.getByText('2,150.00')).toHaveCount(0);
  await page.screenshot({path:join(info.outputDir,'04-desktop-blind-count.png'),fullPage:true});

  // 6. UI-LC-03: Browser reload mid-close resumes at exact persisted CLOSING_BLIND_COUNT step!
  await page.reload();
  await expect(page.getByText('Blind count confidentiality active',{exact:true})).toBeVisible();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);

  // 7. UI-LC-02: Submit exact blind count (2150.00) -> CLOSING_RECONCILIATION reveals expected/variance
  await page.getByLabel('Actual counted cash (PHP)',{exact:true}).fill('2150.00');
  await page.getByRole('button',{name:'Review blind count →',exact:true}).click();
  await page.getByRole('button',{name:'Submit blind count',exact:true}).click();
  await expect(page.getByText('Exact match — ready to finalize close')).toBeVisible();
  await expect(page.getByText('Expected cash',{exact:true})).toBeVisible();
  await page.screenshot({path:join(info.outputDir,'05-desktop-reconciliation.png'),fullPage:true});

  // 8. Finalize close -> CLOSED summary shown + counter immediately re-locked!
  await page.getByLabel('Close note (balanced count)',{exact:true}).fill('Exact balanced end of shift');
  await page.getByRole('button',{name:'Finalize & close shift',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Shift closed — persisted summary',exact:true})).toBeVisible();
  await expect(page.getByText('SC-000042')).toBeVisible();
  await expect(page.getByText('Register Closed').first()).toBeVisible();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);
  await page.screenshot({path:join(info.outputDir,'06-desktop-closed-summary-relocked.png'),fullPage:true});
 }finally{await context.close();}
});

test('UI-LC-02 & Mobile (390x844): Variance authorization routing & responsive mobile locked/active/closing layout',async({browser},info)=>{
 const context=await browser.newContext({viewport:{width:390,height:844}});
 try{
  const h=makeLifecycleHarness(context,true);
  await h.ready;
  const page=await context.newPage();

  // Mobile CLOSED locked counter (zero horizontal overflow)
  await page.goto(origin+'/#/pos');
  await expect(page.getByText('Register Closed').first()).toBeVisible();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);
  const closedOverflow=await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth);
  expect(closedOverflow).toBe(false);
  await page.screenshot({path:join(info.outputDir,'07-mobile-closed-locked.png'),fullPage:true});

  // Open -> Initiate Close -> Submit Short Count (2100.00 vs 2150.00 expected = -50.00 variance)
  await page.getByRole('button',{name:'Next: Count opening float →',exact:true}).click();
  await page.getByLabel('Physical opening cash counted (PHP)',{exact:true}).fill('2000.00');
  await page.getByLabel('Opening count note / reference',{exact:true}).fill('Mobile float count');
  await page.getByRole('button',{name:'Next: Review & open →',exact:true}).click();
  await page.getByRole('button',{name:'Open shift',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Menu',exact:true})).toBeVisible();
  await page.screenshot({path:join(info.outputDir,'08-mobile-active-counter.png'),fullPage:true});

  await page.getByRole('button',{name:'Close Shift…',exact:true}).click();
  await page.getByRole('button',{name:'Lock counter & start blind count',exact:true}).click();
  await page.getByLabel('Actual counted cash (PHP)',{exact:true}).fill('2100.00');
  await page.getByRole('button',{name:'Review blind count →',exact:true}).click();
  await page.getByRole('button',{name:'Submit blind count',exact:true}).click();

  // Variance revealed -> direct finalize blocked, Request supervisor authorization shown
  await expect(page.getByText(/Cash shortage detected/)).toBeVisible();
  await expect(page.getByRole('button',{name:'Finalize & close shift',exact:true})).toHaveCount(0);
  await page.getByLabel('Variance explanation note',{exact:true}).fill('Recounted drawer twice; 50 PHP short');
  await page.getByRole('button',{name:'Request supervisor authorization',exact:true}).click();

  // CLOSING_AUTHORIZATION persists through browser reload
  await expect(page.getByText('Awaiting independent supervisor authorization')).toBeVisible();
  await page.screenshot({path:join(info.outputDir,'09-mobile-variance-authorization.png'),fullPage:true});
  await page.reload();
  await expect(page.getByText('Awaiting independent supervisor authorization')).toBeVisible();
  const authOverflow=await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth);
  expect(authOverflow).toBe(false);
 }finally{await context.close();}
});
