import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {randomUUID as uid} from 'node:crypto';
import {disposableSql as db} from './disposable-database';
const base='https://localhost:5443';
// Reuse the established host, browser fixture and SQL identity guard. Each test is an operator journey.
async function signIn(browser:any,name:string){const c:BrowserContext=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true,viewport:{width:1366,height:860}});const csrf=async()=>(await(await c.request.get('/api/v1/auth/csrf')).json()).token;const r=await c.request.post('/api/v1/auth/login',{headers:{'X-CSRF-TOKEN':await csrf()},data:{username:name,password:name==='ci-owner'?'Synthetic-CI-owner-2026!':'Synthetic-CI-user-2026!'}});expect(r.status()).toBe(200);return{c,token:await csrf()};}
function api(branch:string){const prefix='/api/v1/qualification/branches/'+branch;return {get:async(a:any,path:string)=>{const r=await a.c.request.get(prefix+path);expect(r.status(),path+' '+await r.text()).toBe(200);return r.json();},post:async(a:any,path:string,body:any,status=200)=>{const r=await a.c.request.post(prefix+path,{headers:{'X-CSRF-TOKEN':a.token},data:body});expect(r.status(),path+' '+await r.text()).toBe(status);return (await r.text())?r.json():null;}};}
const erp=(command:any)=>({key:uid(),command:{sourceId:uid(),...command}});
test('receipt-to-cart barriers retain the exact operation through storage interruption',async({browser},info)=>{
 test.setTimeout(120000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const cashier=await signIn(browser,'ci-cashier');
 try{
 const branch=(await(await cashier.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
 const menu=(await get(cashier,'/sales/menu'))[0];
 const effects=()=>db(`SELECT json_build_array((SELECT count(*) FROM sales_order WHERE branch_id='${branch}'),(SELECT count(*) FROM erp_stock_movement WHERE branch_id='${branch}'),(SELECT count(*) FROM erp_stock_reservation WHERE branch_id='${branch}'),(SELECT count(*) FROM erp_journal WHERE branch_id='${branch}'))`);
 const before=effects(),results=[];
 for(const fault of ['before-ack','before-cart','after-cart','after-stamp','pending-removal','marker-removal','after-retirement','conflict']){
  const draftId=uid(),label='Resume '+draftId.slice(0,6);
  const line={variantId:menu.variantId,revision:menu.revisionId,quantity:3};
  await post(cashier,'/erp/order-draft-park',erp({draftId,expectedVersion:null,channel:'Counter',tableLabel:label,notes:null,lines:[line]}));
  const page=await cashier.c.newPage();
  await page.addInitScript(fault=>{
   if(sessionStorage.getItem('end-fault'))return;
   const set=Storage.prototype.setItem,remove=Storage.prototype.removeItem;
   const interrupt=()=>{(window as any).fault=true;throw Error('Injected storage interruption');};
   Storage.prototype.setItem=function(k,v){
    if(k.endsWith('/awaiting-resume')&&JSON.parse(v).receipt&&fault==='before-ack')interrupt();
    if(k.endsWith('/cart')&&v!=='[]'&&fault==='before-cart')interrupt();
    set.call(this,k,v);
    if(k.endsWith('/cart')&&v!=='[]'&&fault==='after-cart')interrupt();
    if(k.endsWith('/awaiting-resume')&&JSON.parse(v).adopted&&fault==='after-stamp')interrupt();
   };
   Storage.prototype.removeItem=function(k){
    if((k.endsWith('/pending')&&fault==='pending-removal')||(k.endsWith('/awaiting-resume')&&fault==='marker-removal'))interrupt();
    remove.call(this,k);
    if(k.endsWith('/awaiting-resume')&&fault==='after-retirement')interrupt();
   };
  },fault);
  await page.goto('/#/pos/open-orders');
  const packets:string[]=[];
  page.on('request',r=>{if(r.url().endsWith('/erp/order-draft-close'))packets.push(r.postData()!);});
  if(fault==='conflict')await page.route('**/erp/order-draft-close',async route=>{
   const response=await route.fetch();
   await page.evaluate(line=>{
    const marker=Object.keys(sessionStorage).find(k=>k.endsWith('/awaiting-resume'))!;
    sessionStorage.setItem(marker.replace('/awaiting-resume','/cart'),JSON.stringify([{...line,quantity:9,description:'Other cart',unitCentavos:100}]));
   },line);
   await route.fulfill({response});
  },{times:1});
  const sent=page.waitForResponse(r=>r.url().endsWith('/erp/order-draft-close'));
  await page.getByRole('row').filter({hasText:label}).getByText('Resume into cart').click();
  const response=await sent;expect(response.status()).toBe(200);
  expect((await response.json()).result).toMatchObject({draftId,state:'Resumed',version:1});
  if(fault!=='conflict')await page.waitForFunction(()=>(window as any).fault);
  const state=()=>page.evaluate(()=>{
   const read=(suffix:string)=>JSON.parse(Object.entries(sessionStorage).find(([k])=>k.endsWith('/'+suffix))?.[1]??'null');
   return {cart:read('cart')??[],pending:read('pending'),marker:read('awaiting-resume')};
  });
  const recheck=page.getByRole('button',{name:'Recheck exact request'});
  if(fault==='marker-removal'||fault==='after-retirement'){
   await expect(recheck).toHaveCount(0);
   if(fault==='marker-removal')expect((await state()).marker.adopted).toBe(true);
   else expect((await state()).marker).toBeNull();
   await expect.poll(async()=>(await state()).cart).toMatchObject([line]);
   await page.reload();
   await expect(page.getByText('Parked order drafts',{exact:true})).toBeVisible();
  }else{
   await expect(page.getByText('Parked order needs recovery',{exact:true})).toBeVisible();
   const paused=await state();
   expect(JSON.stringify(paused.pending.body)).toBe(packets[0]);
   expect(paused.marker.op).toEqual(paused.pending);
   if(fault==='conflict'){
    expect(paused.cart[0].quantity).toBe(9);
    await expect(page.getByText(/Another cart is present/)).toBeVisible();
   }else if(fault==='before-ack')expect(paused.marker.receipt).toBeUndefined();
   else expect(paused.marker.receipt.result.draftId).toBe(draftId);
   await page.screenshot({path:info.outputPath(fault+'.png')});
   // A real reload starts a new script context. Disable only the injected fault.
   await page.evaluate(()=>sessionStorage.setItem('end-fault','1'));
   await page.reload();await expect(recheck).toBeVisible();
   expect((await state()).pending).toEqual(paused.pending);
   if(fault==='conflict'){
    await expect(recheck).toBeDisabled();
    expect((await state()).cart[0].quantity).toBe(9);
    // Fixture-only removal to exercise retry after separate supervisor reconciliation.
    await page.evaluate(()=>sessionStorage.removeItem(Object.keys(sessionStorage).find(k=>k.endsWith('/cart'))!));
    await page.reload();
   }
   const replay=page.waitForResponse(r=>r.url().endsWith('/erp/order-draft-close'));
   await recheck.click();expect((await (await replay).json()).replayed).toBe(true);
   await expect(recheck).toHaveCount(0);
   expect(packets).toEqual([packets[0],packets[0]]);
  }
  const finished=await state();
  expect(finished.pending).toBeNull();expect(finished.cart).toMatchObject([line]);
  expect(db(`SELECT state||'|'||version FROM sales_order_draft WHERE draft_id='${draftId}'`)).toBe('Resumed|1');
  expect(effects()).toEqual(before);
  results.push({fault,draftId,packets,cart:finished.cart,effects:before});
  await page.close();
 }
 await info.attach('barriers',{body:JSON.stringify(results),contentType:'application/json'});
 }finally{await cashier.c.close();}
});

test('credit confirmation rechecks before polling, unmount and session revocation',async({browser},info)=>{
 test.setTimeout(90000);
 expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const owner=await signIn(browser,'ci-owner'),manager=await signIn(browser,'ci-manager');
 try{
  const branch=(await(await owner.c.request.get('/api/v1/platform/branches')).json())[0].branchId,{get,post}=api(branch);
  const partyId=uid(),revisionId=uid(),path='/erp/party-credit-terms';
  await post(owner,'/erp/party',erp({partyId,name:'Immediate review '+partyId.slice(0,6),customer:true,supplier:false,active:true,expectedVersion:null}));
  const page=await owner.c.newPage();
  const select=()=>page.getByLabel('Credit terms party',{exact:true}).selectOption(partyId);
  const confirm=page.getByText('Confirm credit terms',{exact:true});
  let writes=0;
  page.on('request',r=>{if(r.url().endsWith(path)&&r.method()==='POST')writes++;});
  async function review(){
   await page.goto('/#/owner/accounting');
   await page.getByRole('button',{name:'Credit limits & payroll',exact:true}).click();
   await page.getByRole('button',{name:'Configure party credit terms',exact:true}).click();
   await select();
   for(const [label,v] of [['Credit limit (PHP)','15'],['Grace days','0'],['Payment term days','0'],['Credit terms reason','Review before confirming']])
    await page.getByLabel(label,{exact:true}).fill(v);
   await page.getByRole('button',{name:'Publish credit terms',exact:true}).click();
  }
  await review();
  const read='**/erp/party-credit-terms?*';
  // Commit while the confirmation's GET is paused, before it reaches the backend.
  await page.route(read,async r=>{
   await post(manager,path,erp({sourceId:revisionId,revisionId,partyId,role:'Customer',expectedRevisionId:null,creditLimitCentavos:100,paymentTermsDays:0,gracePeriodDays:0,blockOnOverdue:true,enabled:false,reason:'Concurrent restriction'}));
   await r.continue();
  },{times:1});
  await confirm.click();
  await expect(confirm).not.toBeVisible();expect(writes).toBe(0);
  await page.reload();await review();
  let release!:()=>void;
  const gate=new Promise<void>(resolve=>release=resolve);
  await page.route(read,async r=>{await gate;await r.continue();},{times:1});
  const verifying=page.waitForRequest(r=>r.url().includes(path+'?'));
  await confirm.click();await verifying;
  await page.goto('/#/owner/expenses');
  await expect(page.getByText('Configure expense categories, allowances & register float/closing policies',{exact:true})).toBeVisible();
  const completed=page.waitForResponse(r=>r.url().includes(path+'?'));
  release();expect((await completed).status()).toBe(200);
  await review();expect(writes).toBe(0);
  const original=(await get(owner,path+'?partyId='+partyId))[0];
  expect(original.revisionId).toBe(revisionId);
  await page.route('**/erp/party-credit-terms',async r=>{
   const revoked=await owner.c.request.post('/api/v1/auth/revoke-all',{headers:{'X-CSRF-TOKEN':owner.token}});
   expect(revoked.status()).toBe(204);
   await r.continue();
  },{times:1});
  const denied=page.waitForResponse(r=>r.url().endsWith(path)&&r.request().method()==='POST');
  await confirm.click();const refused=await denied;
  expect([401,403]).toContain(refused.status());expect(writes).toBe(1);
  expect(db(`SELECT count(*) FROM erp_party_credit_terms WHERE branch_id='${branch}' AND party_id='${partyId}'`)).toBe('1');
  await info.attach('policy-preflight',{body:JSON.stringify({partyId,revisionId,staleWrites:0,unmountedWrites:0,revoked:204,refusal:refused.status()}),contentType:'application/json'});
 }finally{await owner.c.close();await manager.c.close();}
});
