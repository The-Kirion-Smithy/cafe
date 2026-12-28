import {test,expect,type BrowserContext,type Page} from '../../web/node_modules/@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve,join} from 'node:path';
const origin='https://client-only.invalid';
const actor='11111111-1111-4111-8111-111111111111',branch='22222222-2222-4222-8222-222222222222',supplier='33333333-3333-4333-8333-333333333333',order='44444444-4444-4444-8444-444444444444',receipt='55555555-5555-4555-8555-555555555555',journal='66666666-6666-4666-8666-666666666666';
// Actual compiled operational UI, synthetic intercepted HTTP only. No real ERP/DB acceptance.
async function fixture(context:BrowserContext,options:{write?:boolean;fault?:'conflict'|'lost';empty?:boolean}={}){
 const attempts:string[]=[],unexpected:string[]=[];let fault=options.fault;const state={readFault:false,hold:null as Promise<void>|null};
 await context.route('**/*',async route=>{
  const req=route.request(),url=new URL(req.url()),p=url.pathname;
  const json=(body:unknown,status=200)=>route.fulfill({status,contentType:'application/json',body:JSON.stringify(body)});
  if(url.origin!==origin)return route.abort();
  if(p==='/'||p.startsWith('/assets/'))return route.fulfill({contentType:p==='/'?'text/html':p.endsWith('.css')?'text/css':p.endsWith('.woff2')?'font/woff2':'application/javascript',body:await readFile(resolve(process.cwd(),'dist-operational',p==='/'?'index.html':p.slice(1)))});
  if(p.startsWith('/health/'))return json({status:'ready'});
  if(p==='/api/v1/auth/session')return json({actorId:actor,username:'fixture-buyer',displayName:'Synthetic buyer',expiresAt:'2099-01-01T00:00:00Z'});
  if(p==='/api/v1/auth/csrf')return json({token:'fixture-csrf'});
  if(p==='/api/v1/platform/branches')return json([{branchId:branch,name:'Synthetic purchasing branch',isOwner:false}]);
  if(p.endsWith('/permissions'))return json({branchId:branch,features:[{feature:'erp',enabled:true,available:true}],permissions:['procurement_read','party_read',...(options.write===false?[]:['ap_invoice'])].map(action=>({feature:'erp',action}))});
  const base='/api/v1/business/branches/'+branch+'/erp/';
  if(p===base+'purchase-orders')return json([{orderId:order,supplierId:supplier,orderedQuantity:5,receivedQuantity:5,totalCentavos:125000,version:2}]);
  if(p===base+'receiving-reports'&&state.readFault)return json({code:'synthetic_read_unavailable'},503);
  if(p===base+'receiving-reports')return json(options.empty?[]:[{receiptId:receipt,orderId:order,supplierId:supplier,quantity:5,costCentavos:125000,businessDate:'2026-12-10'}]);
  if(p===base+'parties')return json([{partyId:supplier,name:'Synthetic Coffee Supplier',active:true,supplier:true}]);
  if(p===base+'purchase-batches'||p===base+'purchase-requests')return json([]);
  if(p===base+'match-invoice-three-way'&&req.method()==='POST'){
   expect(req.headers()['x-csrf-token']).toBe('fixture-csrf');attempts.push(req.postData()!);if(state.hold)await state.hold;
   if(fault==='lost'){fault=undefined;return route.abort('failed');}
   if(fault==='conflict')return json({code:'state_conflict',detail:'Receipt already invoiced or returned'},409);
   return json({result:{effects:[],journalId:journal,costCentavos:0},replayed:attempts.length>1});
  }
  unexpected.push(req.method()+' '+p);return json({code:'unexpected_fixture_request'},404);
 });return {attempts,unexpected,state};
}
async function open(page:Page){await page.goto(origin+'/#/erp/orders');await page.getByRole('button',{name:'Match to order & receipt',exact:true}).focus();await page.keyboard.press('Enter');await expect(page.getByRole('dialog',{name:'Match invoice to order & receipt',exact:true})).toBeVisible();}
async function fill(page:Page){
 await page.getByLabel('Receipt to match',{exact:true}).selectOption(receipt);
 await page.getByLabel('Invoice reference',{exact:true}).fill('INV-2026-12');
 await page.getByLabel('Invoice total (PHP)',{exact:true}).fill('1250.00');
 await page.getByLabel('Invoice business date',{exact:true}).fill('2026-12-10');
 await page.getByLabel('Matching reason',{exact:true}).fill('Invoice agrees with purchase order and received goods.');
}
for(const viewport of [{width:1366,height:860},{width:390,height:844}])test(`exact match review, cancel and outcome ${viewport.width}`,async({page,context},info)=>{
 await page.setViewportSize(viewport);const f=await fixture(context);const errors:string[]=[];page.on('pageerror',e=>errors.push(e.message));
 await open(page);await fill(page);
 const close=await page.getByRole('dialog',{name:'Match invoice to order & receipt',exact:true}).getByRole('button',{name:'Close dialog',exact:true}).boundingBox();expect(close!.width).toBeGreaterThanOrEqual(44);expect(close!.height).toBeGreaterThanOrEqual(44);
 await page.getByLabel('Invoice total (PHP)',{exact:true}).fill('1250.01');
 await expect(page.getByRole('button',{name:'Review matched bill',exact:true})).toBeDisabled();
 await expect(page.getByText(/This flow requires the invoice amount to equal/)).toBeVisible();expect(f.attempts).toHaveLength(0);
 await page.getByLabel('Invoice total (PHP)',{exact:true}).fill('1250.00');
 await page.screenshot({path:join(info.outputDir,`invoice-match-${viewport.width}.png`),fullPage:true});
 expect(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth)).toBe(true);
 await page.getByRole('button',{name:'Review matched bill',exact:true}).click();
 await expect(page.getByRole('dialog',{name:'Post this matched supplier bill?',exact:true})).toBeVisible();expect(f.attempts).toHaveLength(0);
 await page.getByRole('button',{name:'Cancel',exact:true}).click();expect(f.attempts).toHaveLength(0);
 await expect(page.getByLabel('Invoice reference',{exact:true})).toHaveValue('INV-2026-12');
 await page.getByRole('button',{name:'Review matched bill',exact:true}).click();await page.getByRole('button',{name:'Post matched bill',exact:true}).click();
 await expect.poll(()=>f.attempts.length).toBe(1);
 const body=JSON.parse(f.attempts[0]);expect(body.command).toMatchObject({receiptId:receipt,supplierId:supplier,supplierReference:'INV-2026-12',amountCentavos:125000,businessDate:'2026-12-10',varianceAccountId:null,exceptionApprovalId:null});
 for(const value of [body.key,body.command.invoiceId,body.command.sourceId])expect(value).toMatch(/^[a-f0-9-]{36}$/);
 await expect(page.getByRole('dialog',{name:/Match invoice to order & receipt.*completed/i})).toBeVisible();await page.screenshot({path:join(info.outputDir,`invoice-confirmed-${viewport.width}.png`),fullPage:true});expect(f.unexpected).toEqual([]);expect(errors).toEqual([]);
});
test('rejected invoice preserves input without success',async({page,context})=>{
 const f=await fixture(context,{fault:'conflict'});await open(page);await fill(page);
 await page.getByRole('button',{name:'Review matched bill',exact:true}).click();await page.getByRole('button',{name:'Post matched bill',exact:true}).click();
 await expect.poll(()=>f.attempts.length).toBe(1);await expect(page.getByText(/Receipt already invoiced or returned/).first()).toBeVisible();
 await expect(page.getByLabel('Invoice reference',{exact:true})).toHaveValue('INV-2026-12');await expect(page.getByRole('dialog',{name:/completed/i})).toHaveCount(0);expect(f.unexpected).toEqual([]);
});
test('lost response replays exact invoice after reload',async({page,context})=>{
 const f=await fixture(context,{fault:'lost'});await open(page);await fill(page);
 await page.getByRole('button',{name:'Review matched bill',exact:true}).click();await page.getByRole('button',{name:'Post matched bill',exact:true}).click();
 await expect.poll(()=>f.attempts.length).toBe(1);await page.reload();await expect(page.getByRole('button',{name:'Recheck exact request',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'Recheck exact request',exact:true}).click();await expect(page.getByText('Match invoice to order & receipt — already recorded',{exact:true})).toBeVisible();
 expect(f.attempts).toHaveLength(2);expect(f.attempts[1]).toBe(f.attempts[0]);expect(f.unexpected).toEqual([]);
});
test('read-only buyer cannot match',async({page,context})=>{
 const f=await fixture(context,{write:false});await page.goto(origin+'/#/erp/orders');await expect(page.getByRole('heading',{name:'Single-item purchase orders & invoices',exact:true})).toBeVisible();
 await expect(page.getByRole('button',{name:'Match to order & receipt',exact:true})).toHaveCount(0);expect(f.attempts).toHaveLength(0);expect(f.unexpected).toEqual([]);
});
test('empty receipts explain prerequisites and Escape closes drawer',async({page,context})=>{
 const f=await fixture(context,{empty:true});await open(page);await expect(page.getByText(/No receiving reports loaded/)).toBeVisible();await expect(page.getByRole('button',{name:'Review matched bill',exact:true})).toBeDisabled();
 await page.keyboard.press('Escape');await expect(page.getByRole('dialog',{name:'Match invoice to order & receipt',exact:true})).not.toBeVisible();await expect(page.getByRole('button',{name:'Match to order & receipt',exact:true})).toBeFocused();expect(f.attempts).toHaveLength(0);expect(f.unexpected).toEqual([]);
});

test('read failure blocks using the retained receipt snapshot',async({page,context})=>{
 const f=await fixture(context);await open(page);await fill(page);
 await page.keyboard.press('Escape');f.state.readFault=true;
 await page.getByRole('button',{name:'Refresh data',exact:true}).click();
 await page.getByRole('button',{name:'Match to order & receipt',exact:true}).click();
 await expect(page.getByText('Refresh purchasing data before matching.',{exact:true})).toBeVisible();
 await expect(page.getByRole('button',{name:'Review matched bill',exact:true})).toBeDisabled();expect(f.attempts).toHaveLength(0);expect(f.unexpected).toEqual([]);
});
test('pending invoice shows no success and blocks repeat submission',async({page,context})=>{
 const f=await fixture(context);let release!:()=>void;f.state.hold=new Promise<void>(resolve=>{release=resolve;});
 await open(page);await fill(page);await page.getByRole('button',{name:'Review matched bill',exact:true}).click();await page.getByRole('button',{name:'Post matched bill',exact:true}).click();
 await expect.poll(()=>f.attempts.length).toBe(1);await expect(page.getByRole('button',{name:'Review matched bill',exact:true})).toBeDisabled();
 await expect(page.getByRole('dialog',{name:/completed/i})).toHaveCount(0);expect(f.attempts).toHaveLength(1);
 release();await expect(page.getByRole('dialog',{name:/Match invoice to order & receipt.*completed/i})).toBeVisible();expect(f.attempts).toHaveLength(1);expect(f.unexpected).toEqual([]);
});
