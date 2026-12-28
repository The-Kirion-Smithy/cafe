import {test,expect,type BrowserContext,type Page} from '../../web/node_modules/@playwright/test';
import {randomUUID as uid} from 'node:crypto';
import {disposableSql as db} from './disposable-database';
const base='https://localhost:5443';
// Reuse the established host, browser fixture and SQL identity guard. Each test is an operator journey.
async function signIn(browser:any,name:string){const c:BrowserContext=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true,viewport:{width:1366,height:860}});const csrf=async()=>(await(await c.request.get('/api/v1/auth/csrf')).json()).token;const r=await c.request.post('/api/v1/auth/login',{headers:{'X-CSRF-TOKEN':await csrf()},data:{username:name,password:name==='ci-owner'?'Synthetic-CI-owner-2026!':'Synthetic-CI-user-2026!'}});expect(r.status()).toBe(200);return{c,token:await csrf()};}
function api(branch:string){const prefix='/api/v1/qualification/branches/'+branch;return {get:async(a:any,path:string)=>{const r=await a.c.request.get(prefix+path);expect(r.status(),path+' '+await r.text()).toBe(200);return r.json();},post:async(a:any,path:string,body:any,status=200)=>{const r=await a.c.request.post(prefix+path,{headers:{'X-CSRF-TOKEN':a.token},data:body});expect(r.status(),path+' '+await r.text()).toBe(status);return (await r.text())?r.json():null;}};}
const erp=(command:any)=>({key:uid(),command:{sourceId:uid(),...command}}),sales=(command:any)=>({request:{sourceId:uid(),key:uid()},command});
test('parked resume requires acknowledgement',async({browser},info)=>{
 test.setTimeout(120000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const cashier=await signIn(browser,'ci-cashier');
 try{
 const branch=(await(await cashier.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
 const menu=(await get(cashier,'/sales/menu'))[0],draftId=uid();
 await post(cashier,'/erp/order-draft-park',erp({draftId,expectedVersion:null,channel:'Counter',tableLabel:'Resume '+draftId.slice(0,6),notes:null,lines:[{variantId:menu.variantId,revision:menu.revisionId,quantity:3}]}));
 for(const status of [403,409,0]){
 const page=await cashier.c.newPage();
 await page.goto('/#/pos/open-orders');
 await page.route('**/erp/order-draft-close',r=>status?r.fulfill({status,json:{}}):r.abort('failed'));
 const done=page.waitForEvent(status?'response':'requestfailed',r=>r.url().endsWith('/erp/order-draft-close'));
 await page.getByRole('row').filter({hasText:'Resume '+draftId.slice(0,6)}).getByText('Resume into cart').click();
 await done;
 await page.screenshot({path:info.outputPath('resume-'+status+'.png')});
 const cart=await page.evaluate(()=>Object.entries(sessionStorage).find(([k])=>k.endsWith('/cart'))?.[1]??'[]');
 expect((await get(cashier,'/erp/order-drafts?state=Parked')).some((d:any)=>d.draftId===draftId)).toBe(true);
 console.log(status,page.url(),JSON.parse(cart).length);
 expect(JSON.parse(cart)).toHaveLength(0);
 await page.close();
 }

 // Force the original onto the next bounded page, then lose a committed reply.
 for(let i=0;i<50;i++)await post(cashier,'/erp/order-draft-park',erp({draftId:uid(),expectedVersion:null,channel:'Counter',tableLabel:'Page '+i,notes:null,lines:[{variantId:menu.variantId,revision:menu.revisionId,quantity:1}]}));
 const page=await cashier.c.newPage();await page.goto('/#/pos/open-orders');
 await page.getByText('Next parked orders',{exact:true}).click();
 let packet:any;
 await page.route('**/erp/order-draft-close',async route=>{
  packet=route.request().postDataJSON();
  const committed=await route.fetch();expect(committed.status()).toBe(200);
  await route.abort('failed');
 },{times:1});
 await page.getByRole('row').filter({hasText:'Resume '+draftId.slice(0,6)}).getByText('Resume into cart').click();
 const recheck=page.getByText('Recheck exact request',{exact:true});
 await expect(recheck).toBeVisible();
 const cart=()=>page.evaluate(()=>JSON.parse(Object.entries(sessionStorage).find(([k])=>k.endsWith('/cart'))?.[1]??'[]'));
 expect(await cart()).toHaveLength(0);
 await page.reload();
 const replay=page.waitForResponse(r=>r.url().endsWith('/erp/order-draft-close'));
 await recheck.click();const delivered=await replay;
 expect(delivered.request().postDataJSON()).toEqual(packet);
 expect((await delivered.json()).replayed).toBe(true);
 await expect.poll(cart).toMatchObject([{variantId:menu.variantId,quantity:3}]);
 expect((await get(cashier,'/erp/order-drafts?state=Parked&limit=100')).some((d:any)=>d.draftId===draftId)).toBe(false);
 await info.attach('resume-replay',{body:JSON.stringify({packet,replay:true,cart:await cart()}),contentType:'application/json'});
 }finally{await cashier.c.close();}
});

test('two independent managers cannot rebase category edits before or during confirmation',async({browser},info)=>{
 test.setTimeout(90000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const owner=await signIn(browser,'ci-owner'),manager=await signIn(browser,'ci-manager');
 try{
 const branch=(await(await owner.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
 const category=uid(),other=uid();
 for(const categoryId of [category,other])await post(owner,'/erp/expense-category',erp({sourceId:categoryId,categoryId,name:'Review '+categoryId.slice(0,6)}));
 const first=await owner.c.newPage(),second=await manager.c.newPage();
 for(const page of [first,second]){
  await page.goto('/#/owner/expenses');
  await page.getByText('Configure expense categories, allowances & register float/closing policies',{exact:true}).click();
 }
 await second.getByRole('button',{name:'Authorize additional opening funding',exact:true}).click();
 await expect(second.getByText(/Named staff directory access/)).toBeVisible();
 await second.getByRole('dialog').press('Escape');
 const select=async(page:Page,value:string)=>page.getByLabel('Policy expense category',{exact:true}).selectOption(value);
 const field=(page:Page)=>page.getByLabel('Category risk policy reason',{exact:true});
 const review=(page:Page)=>page.getByText('Review category risk policy',{exact:true});
 let attempts=0;
 first.on('request',r=>{if(r.url().endsWith('/erp/expense-category-risk')&&r.method()==='POST')attempts++;});
 await select(first,other);await field(first).fill('Unrelated edit');await select(first,category);
 await expect(field(first)).toHaveValue('');
 for(const during of [false,true]){
  if(during){await select(first,'');await select(first,category);}
  await field(first).fill('Do not publish');
  if(during){await review(first).click();await expect(first.getByRole('dialog')).toContainText('Do not publish');}
  await select(second,category);
  await second.getByLabel('High-risk category',{exact:true}).setChecked(!during);
  await field(second).fill('Independent review '+during);
  const saved=await confirmed(second,'expense-category-risk','Review category risk policy','Publish risk policy');
  await expect(first.getByText(/This review has expired/)).toBeVisible({timeout:10000});
  await expect(first.getByText('Publish risk policy',{exact:true})).toHaveCount(0);
  expect((await get(owner,'/erp/expense-category-risks')).find((r:any)=>r.categoryId===category)).toMatchObject({revisionId:saved.command.revisionId,highRisk:!during});
  expect(attempts).toBe(0);
  await first.screenshot({path:info.outputPath('risk-expired-'+during+'.png'),fullPage:true});
 }
 await select(first,'');await select(first,category);
 await field(first).fill('Read required');await review(first).click();
 await first.route('**/erp/expense-category-risks',r=>r.fulfill({status:403,json:{}}));
 await first.getByRole('button',{name:'Publish risk policy',exact:true}).click();
 await expect(first.getByRole('button',{name:'Publish risk policy',exact:true})).toHaveCount(0);
 expect(attempts).toBe(0);
 }finally{await owner.c.close();await manager.c.close();}
});

test('disabled credit terms, role isolation and concurrent publication',async({browser},info)=>{
 test.setTimeout(90000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const owner=await signIn(browser,'ci-owner'),manager=await signIn(browser,'ci-manager');
 try{
 const branch=(await(await owner.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
 const party=uid(),other=uid();
 for(const partyId of [party,other])await post(owner,'/erp/party',erp({partyId,name:'Review '+partyId.slice(0,6),supplier:true,customer:true,active:true,expectedVersion:null}));
 let prior:string|null=null;
 async function publish(limit:number){
  const revisionId=uid();
  await post(manager,'/erp/party-credit-terms',erp({sourceId:revisionId,revisionId,partyId:party,role:'Customer',expectedRevisionId:prior,creditLimitCentavos:limit,paymentTermsDays:0,gracePeriodDays:0,blockOnOverdue:false,enabled:false,reason:'Independent restriction '+limit}));
  prior=revisionId;
 }
 await publish(500);
 const page=await owner.c.newPage();
 await page.goto('/#/owner/accounting');await page.getByText('Credit limits & payroll',{exact:true}).click();
 await page.getByText('Configure party credit terms',{exact:true}).click();
 const field=(label:string)=>page.getByLabel(label,{exact:true});
 const select=(id:string)=>field('Credit terms party').selectOption(id);
 await page.route('**/erp/party-credit-terms?*',r=>r.fulfill({status:403,json:{}}));
 await select(party);await expect(page.getByText(/Credit terms unavailable/)).toBeVisible();
 await expect(field('Credit limit (PHP)')).toHaveCount(0);
 await select('');await page.unroute('**/erp/party-credit-terms?*');await select(party);
 const limit=field('Credit limit (PHP)'),reason=field('Credit terms reason'),review=page.getByText('Publish credit terms',{exact:true});
 await expect(limit).toHaveValue('5.00');await expect(field('Enable credit terms')).not.toBeChecked();
 await expect(field('Block new credit when past grace')).not.toBeChecked();
 await reason.fill('No change');await expect(review).toBeDisabled();
 await limit.fill('7');await select(other);await expect(limit).toHaveValue('');await expect(reason).toHaveValue('');
 await select(party);await limit.fill('10');await field('Credit terms role').selectOption('Supplier');await expect(limit).toHaveValue('');
 await field('Credit terms role').selectOption('Customer');
 let attempts=0;page.on('request',r=>{if(r.url().endsWith('/erp/party-credit-terms')&&r.method()==='POST')attempts++;});
 for(const during of [false,true]){
  await expect(limit).toHaveValue(during?'4.00':'5.00');
  await limit.fill('0');await expect(review).toBeDisabled();await reason.fill('Review zero terms');
  if(during){
   await review.click();await expect(page.getByText(/From disabled/)).toContainText('Review zero terms');
   await page.screenshot({path:info.outputPath('credit-review.png')});
  }
  await publish(during?300:400);
  await expect(page.getByText(/This review has expired/)).toBeVisible({timeout:10000});
  await expect(page.getByText('Confirm credit terms',{exact:true})).toHaveCount(0);
  expect(attempts).toBe(0);
  expect((await get(owner,'/erp/party-credit-terms?partyId='+party))[0]).toMatchObject({revisionId:prior,enabled:false});
  await select('');await select(party);
 }
 await expect(limit).toHaveValue('3.00');
 await limit.fill('0');await reason.fill('Keep disabled at zero');await review.click();
 const response=page.waitForResponse(r=>r.url().endsWith('/erp/party-credit-terms')&&r.request().method()==='POST');
 await page.getByText('Confirm credit terms',{exact:true}).click();expect((await response).status()).toBe(200);
 expect((await get(owner,'/erp/party-credit-terms?partyId='+party))[0]).toMatchObject({creditLimitCentavos:0,enabled:false,paymentTermsDays:0,gracePeriodDays:0,blockOnOverdue:false});
 }finally{await owner.c.close();await manager.c.close();}
});

test('split preserves mixed original options across children and rejects a changed parent',async({browser},info)=>{
 test.setTimeout(90000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const owner=await signIn(browser,'ci-owner'),cashier=await signIn(browser,'ci-cashier');
 try{
 const branch=(await(await owner.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
 const menu=(await get(cashier,'/sales/menu'))[0],draftId=uid(),tableId=uid(),groupId=uid(),revisionId=uid();
 const options=['Oat','Whole'].map(name=>({name,optionId:uid(),priceCentavos:0,ingredients:[]}));
 const prior=await get(cashier,'/erp/modifier-choices/'+menu.variantId);
 await post(owner,'/erp/menu-modifiers',erp({sourceId:revisionId,revisionId,variantId:menu.variantId,expectedRevisionId:prior.revisionId,groups:[{groupId,name:'Milk',minimum:1,maximum:1,options}]}));
 const lines=options.map(o=>({variantId:menu.variantId,revision:menu.revisionId,quantity:2,modifierRevisionId:revisionId,modifiers:[{groupId,optionIds:[o.optionId]}]}));
 const name='Mixed '+draftId.slice(0,6);
 const park=(expectedVersion:number|null)=>post(cashier,'/erp/order-draft-park',erp({draftId,expectedVersion,channel:'DineIn',tableLabel:name,notes:null,lines}));
 await park(null);
 await post(owner,'/erp/cafe-table',erp({tableId,expectedVersion:null,label:name,seats:4,enabled:true}));
 const page=await cashier.c.newPage();await page.goto('/#/pos/open-orders');
 const row=page.getByRole('row').filter({has:page.getByRole('cell',{name,exact:true})}).filter({has:page.getByText('Resume into cart')});
 await row.getByRole('button',{name:'Seat parked dine-in order',exact:true}).click();
 await row.getByLabel('Available dining table',{exact:true}).selectOption(tableId);
 await confirmed(page,'cafe-table-status','Review seating','Record seating');
 const dialog=page.getByRole('dialog',{name:'Split parked order',exact:true});
 const review=dialog.getByText('Review order split',{exact:true});
 for(const stale of [true,false]){
  await row.getByRole('button',{name:'Split parked order',exact:true}).click();
  await expect(dialog).toContainText('Milk — Oat');await expect(dialog).toContainText('Milk — Whole');
  await dialog.getByLabel('Number of parked orders').selectOption('3');
  for(const [i,j,n] of [[1,1,1],[1,2,1],[2,1,0],[2,3,2]])await dialog.getByLabel('Item '+i+', order '+j+' quantity').fill(String(n));
  await expect(review).toBeEnabled();
  if(stale){
   await park(0);await expect(review).toBeDisabled({timeout:10000});await page.reload();continue;
  }
  await review.click();
  const confirmation=page.getByRole('dialog',{name:'Split this parked order?'});
  await expect(confirmation).toContainText('Milk — Oat × 2');await expect(confirmation).toContainText('Milk — Whole × 2');
  await page.screenshot({path:info.outputPath('mixed-review.png')});
  const response=page.waitForResponse(r=>r.url().endsWith('/erp/order-draft-split'));
  await confirmation.getByText('Split order',{exact:true}).click();
  const r=await response;expect(r.status()).toBe(200);const packet=r.request().postDataJSON();
  expect(packet.command.expectedParentVersion).toBe(1);
  const children=await get(cashier,'/erp/order-drafts?state=Parked');
  for(const [i,part] of packet.command.parts.entries()){
   const child=children.find((d:any)=>d.draftId===part.childDraftId);
   expect(child.lines).toMatchObject([{...lines[i===2?1:0],quantity:i===2?2:1}]);
  }
  expect(packet.command.parts).toHaveLength(3);
  expect((await post(cashier,'/erp/order-draft-split',packet)).replayed).toBe(true);
  await info.attach('mixed-split',{body:JSON.stringify(packet),contentType:'application/json'});
 }
 }finally{await owner.c.close();await cashier.c.close();}
});
async function confirmed(page:Page,path:string,review:string,confirm:string){await page.getByRole('button',{name:review,exact:true}).click();const response=page.waitForResponse(r=>r.url().endsWith('/erp/'+path)&&r.request().method()==='POST');await page.getByRole('button',{name:confirm,exact:true}).click();const r=await response;expect(r.status(),path+' '+await r.text()).toBe(200);const body=r.request().postDataJSON();await page.getByRole('button',{name:'Done',exact:true}).click();return body;}
