import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';

const origin='https://client-only.invalid';
const ownerBranch='11111111-1111-4111-8111-111111111111';
const secondBranch='22222222-2222-4222-8222-222222222222';

async function fixture(context:BrowserContext,principal:'owner'|'cashier'='owner'){
 const requests:string[]=[];
 await context.route('**/*',async route=>{
  const request=route.request(),url=new URL(request.url()),path=url.pathname;
  if(url.hostname!==new URL(origin).hostname){await route.abort();return;}
  if(request.method()==='GET'&&(path==='/'||path.startsWith('/assets/'))){
   const file=resolve(process.cwd(),'dist-operational',path==='/'?'index.html':path.slice(1));
   return route.fulfill({status:200,contentType:path==='/'?'text/html':path.endsWith('.css')?'text/css':'application/javascript',body:await readFile(file)});
  }
  const json=(body:unknown)=>route.fulfill({status:200,contentType:'application/json',body:JSON.stringify(body)});
  if(path==='/health/live')return json({status:'live'});
  if(path==='/health/ready')return json({status:'ready'});
  if(path==='/api/v1/auth/session'){
   if(!principal)return route.fulfill({status:401,contentType:'application/json',body:JSON.stringify({code:'unauthenticated'})});
   return json({actorId:principal,username:principal,displayName:principal==='owner'?'Makati Owner':'Counter Cashier',expiresAt:'2099-01-01T00:00:00Z'});
  }
  if(path==='/api/v1/auth/csrf')return json({token:'fixture-csrf'});
  if(path==='/api/v1/auth/login'&&request.method()==='POST')return json({actorId:principal,username:principal,displayName:'Test operator',expiresAt:'2099-01-01T00:00:00Z'});
  if(path==='/api/v1/auth/logout'&&request.method()==='POST'){principal='';return route.fulfill({status:204});}
  if(path==='/api/v1/platform/branches')return json([{branchId:ownerBranch,name:'Makati Flagship',isOwner:true},{branchId:secondBranch,name:'BGC Counter',isOwner:true}]);
  if(path.endsWith('/permissions')){
   const branch=path.includes(secondBranch)?secondBranch:ownerBranch;
   if(principal==='owner')return json({branchId:branch,features:[{feature:'iam',available:true,enabled:true},{feature:'sales',available:true,enabled:true},{feature:'erp',available:true,enabled:true}],permissions:[{feature:'iam',action:'admin'},{feature:'sales',action:'report.read'},{feature:'sales',action:'shift.read'},{feature:'erp',action:'stock_read'}]});
   return json({branchId:branch,features:[{feature:'sales',available:true,enabled:true}],permissions:[{feature:'sales',action:'shift.read'},{feature:'sales',action:'cash-intent'}]});
  }
  if(request.method()==='GET'&&/^\/api\/v1\/platform\/branches\/[^/]+\/iam$/.test(path))return json({roles:[],members:[],permissionCatalog:[],features:[{feature:'sales',available:true,enabled:true},{feature:'erp',available:true,enabled:true}]});
  if(request.method()==='GET'&&path.endsWith('/sales/report'))return json({closedShifts:[],stock:[],journals:[]});
  if(request.method()==='GET'&&path.endsWith('/sales/current-shift'))return json(null);
  if(request.method()==='GET'&&path.endsWith('/sales/shift-lifecycle'))return json({snapshot:{lifecycleId:'pos_shift_cash_lifecycle',currentState:'CLOSED',stateLabel:'Register Closed',operationalSurface:'LOCKED',blindPhase:false,allowedActions:['OPEN_SHIFT'],blockedOperations:{CREATE_ORDER:'CREATE_ORDER: Counter is locked because no shift is active. Start a shift first.'},redactedFields:[],data:{activeShiftId:null,workstationName:null,openingFloatCentavos:0,pauseReason:null,closeReason:null,requiresVarianceAuthorization:false,lastClosedSummary:null,suggestedOpeningFloatCentavos:0,version:0}},custody:null,lastClosedShiftId:null,lastClosingReference:null});
  if(request.method()==='GET'&&path.endsWith('/erp/setup-readiness'))return json({configurationReady:false,checks:[]});
  if(request.method()==='GET'&&['/erp/items','/erp/locations','/erp/stock','/erp/opening-float-policies','/erp/closing-disposition-policies','/erp/closing-daily-expenses','/erp/opening-additional-fundings','/erp/shift-cash-transfers','/erp/shift-obligation-handovers','/erp/printer-configs','/sales/registers'].some(suffix=>path.endsWith(suffix)))return json([]);
  requests.push(request.method()+' '+path);
  await route.fulfill({status:404,contentType:'application/json',body:JSON.stringify({code:'fixture_unexpected'})});
 });
 return{requests};
}

test('CX06 role-first branch selection, context, and keyboard route focus',async({browser},info)=>{
 const context=await browser.newContext({baseURL:origin,viewport:{width:1440,height:900}});
 try{
  const page=await context.newPage(),f=await fixture(context);
  page.on('dialog',dialog=>void dialog.accept());
  await page.goto('/#/owner');
  await expect(page.getByLabel('Choose authorized branch')).toBeVisible();
  await page.getByLabel('Choose authorized branch').selectOption(ownerBranch);
  await expect(page.getByRole('heading',{name:'Business overview',exact:true})).toBeVisible();
  await expect(page.getByLabel('Workspace branch')).toHaveValue(ownerBranch);
  await expect(page.getByRole('heading',{name:'Branch performance overview',exact:true})).toBeVisible();
  await page.screenshot({path:join(info.outputDir,'cx06-owner-role-entry-desktop.png'),fullPage:true});

  const main=page.locator('#main');
  await page.goto('/#/setup');
  await expect(page.getByRole('heading',{name:'Guided setup',exact:true})).toBeVisible();
  await expect(main).toBeFocused();
  await page.getByLabel('Workspace branch').selectOption(secondBranch);
  await expect(page.getByLabel('Workspace branch')).toHaveValue(secondBranch);

  expect(f.requests).toEqual([]);
  await context.close();
  const cashierContext=await browser.newContext({baseURL:origin,viewport:{width:768,height:1024}});
  try{
   const cashierPage=await cashierContext.newPage();
   await fixture(cashierContext,'cashier');
   await cashierPage.goto('/#/login');
   await expect(cashierPage.getByLabel('Choose authorized branch')).toBeVisible();
   await cashierPage.getByLabel('Choose authorized branch').selectOption(ownerBranch);
   await expect(cashierPage.getByRole('heading',{name:'Point of sale',exact:true})).toBeVisible();
   await expect(cashierPage.getByRole('link',{name:/Users & roles/})).toHaveCount(0);
   await cashierPage.screenshot({path:join(info.outputDir,'cx06-cashier-role-entry-tablet.png'),fullPage:true});
  }finally{await cashierContext.close();}
 }finally{await context.close().catch(()=>{});}
});
