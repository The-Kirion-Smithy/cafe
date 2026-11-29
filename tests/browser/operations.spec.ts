import {test,expect,type Browser,type Page} from '../../web/node_modules/@playwright/test';
const base=process.env.CAFE_BROWSER_BASE_URL;
async function login(browser:Browser,user:string|undefined,password:string|undefined){
 if(!base||!user||!password)throw new Error('Real isolated HTTPS fixture and named synthetic credentials are required');
 const url=new URL(base);if(url.protocol!=='https:'||!['localhost','127.0.0.1'].includes(url.hostname))throw new Error('Qualification requires HTTPS loopback');
 const context=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true});const page=await context.newPage();page.setDefaultTimeout(10000);page.on('dialog',d=>void d.accept());
 await page.goto('/#/login');await page.getByLabel('Username',{exact:true}).fill(user);await page.getByLabel('Password',{exact:true}).fill(password);await page.getByRole('button',{name:'Sign in',exact:true}).click();await expect(page.getByRole('button',{name:'Sign out'})).toBeEnabled();return {context,page};
}
async function refresh(page:Page){await page.getByRole('button',{name:'Refresh server data'}).click();}
test('actual named cashier, kitchen, manager and owner journey',async({browser},info)=>{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1')throw new Error('Operational browser lane must explicitly require actual business host');
 test.setTimeout(180000);
 const password=process.env.CAFE_TEST_OPERATOR_PASSWORD;
 const sessions:Awaited<ReturnType<typeof login>>[]=[];
 try{
  const cashier=await login(browser,process.env.CAFE_TEST_CASHIER_USERNAME,password);sessions.push(cashier);
  const kitchen=await login(browser,process.env.CAFE_TEST_KITCHEN_USERNAME,password);sessions.push(kitchen);
  const manager=await login(browser,process.env.CAFE_TEST_MANAGER_USERNAME,password);sessions.push(manager);
  const owner=await login(browser,process.env.CAFE_TEST_OWNER_USERNAME,process.env.CAFE_TEST_OWNER_PASSWORD);sessions.push(owner);
  const p=cashier.page;await p.goto('/#/pos');await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();await expect(p.getByRole('combobox',{name:'Register',exact:true}).locator('option')).toHaveCount(2);await p.getByRole('combobox',{name:'Register',exact:true}).selectOption({index:1});await p.getByLabel('Opening cash (PHP)').fill('100');await p.getByRole('button',{name:'Open shift',exact:true}).click();
  await expect(p.getByText('Business date',{exact:false})).toBeVisible();
  await p.getByLabel('Search menu').fill('Synthetic coffee');await p.getByRole('button',{name:/Synthetic coffee/}).click();await p.getByLabel('Quantity',{exact:true}).fill('2');await p.getByRole('button',{name:'Confirm server-priced order'}).click();
  await expect(p.getByRole('combobox',{name:'Order',exact:true}).locator('option')).toHaveCount(2);await p.getByRole('combobox',{name:'Order',exact:true}).selectOption({index:1});await expect(p.getByText(/Total ₱200\.00/)).toBeVisible();
  await p.getByLabel('Cash received (PHP)').fill('220');await p.getByRole('button',{name:'Record cash intent'}).click();await expect(p.getByText('Pending cash intent — no second exchange')).toBeVisible();await expect(p.getByText(/Change ₱20\.00/)).toBeVisible();await p.getByRole('button',{name:'Complete existing cash intent'}).click();await expect(p.getByText(/Confirmed payment ₱200\.00/)).toBeVisible();
  for(const width of [320,768,1440]){await p.setViewportSize({width,height:900});expect(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();await p.screenshot({path:info.outputPath('cashier-'+width+'.png'),fullPage:true});}
  const k=kitchen.page;await k.goto('/#/kitchen');await expect(k.getByRole('button',{name:'Accept ticket'})).toBeVisible();await k.getByRole('button',{name:'Accept ticket'}).click();await k.getByRole('button',{name:'Start preparation'}).click();await k.getByRole('button',{name:'Mark ready'}).click();await expect(k.getByText('Awaiting cashier handoff')).toBeVisible();await k.screenshot({path:info.outputPath('kitchen.png'),fullPage:true});
  await refresh(p);await p.getByRole('button',{name:'Confirm handoff'}).click();await expect(p.getByText(/Fulfilled · Total/)).toBeVisible();await p.getByLabel('Actual counted cash (PHP)').fill('299');await p.getByRole('button',{name:'Submit blind count'}).click();await expect(p.getByLabel('Close reason')).toBeVisible();await expect(p.getByText('Expected',{exact:true})).toHaveCount(0);
  const m=manager.page;await m.goto('/#/owner');await expect(m.getByText('Independent count review')).toBeVisible();const managerBranch=await m.getByLabel('Authorized branch').inputValue();const queue=await m.request.get('/api/v1/qualification/branches/'+managerBranch+'/sales/close-queue');expect(queue.status()).toBe(200);const reviews=await queue.json();expect(reviews).toHaveLength(1);expect(reviews[0]).toMatchObject({expectedCentavos:30000,actualCentavos:29900,varianceCentavos:-100});const countRow=m.getByRole('row').filter({has:m.getByRole('cell',{name:'₱299.00',exact:true})});await expect(countRow).toHaveCount(1,{timeout:12000});await expect(countRow.getByRole('cell',{name:'₱300.00',exact:true})).toBeVisible();await expect(countRow.getByRole('cell',{name:'-₱1.00',exact:true})).toBeVisible();await m.screenshot({path:info.outputPath('manager-reconciliation.png'),fullPage:true});await m.getByLabel('Approval reason').fill('Synthetic count difference');await m.getByRole('button',{name:'Approve difference'}).click();const approvalStatus=m.getByRole('status').filter({hasText:'approvalId:'});await expect(approvalStatus).toBeVisible();const approval=(await approvalStatus.innerText()).match(/approvalId: ([a-f0-9-]{36})/i)?.[1];expect(approval).toBeTruthy();
  await p.getByLabel('Manager approval reference (if required)').fill(approval!);await p.getByLabel('Close reason').fill('Synthetic count difference');await p.getByRole('button',{name:'Close drawer'}).click();await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();
  const o=owner.page;await o.goto('/#/owner');await expect(o.getByText('Closed drawer reconciliation')).toBeVisible();await expect(o.getByText('₱299.00',{exact:true})).toBeVisible({timeout:12000});await o.screenshot({path:info.outputPath('owner-reconciliation.png'),fullPage:true});const branch=await o.getByLabel('Authorized branch').inputValue();const report=await o.request.get('/api/v1/qualification/branches/'+branch+'/sales/report');expect(report.status()).toBe(200);const data=await report.json();expect(data.closedShifts.some((x:{expectedCentavos:number;actualCentavos:number})=>x.expectedCentavos===30000&&x.actualCentavos===29900)).toBe(true);expect(data.journals.length).toBeGreaterThan(0);expect(data.journals.every((x:{debitCentavos:number;creditCentavos:number})=>x.debitCentavos===x.creditCentavos)).toBe(true);
  await o.goto('/#/erp');await expect(o.getByText('Locations and ingredients')).toBeVisible();await o.screenshot({path:info.outputPath('erp.png'),fullPage:true});
  await test.step('Retained cart and independent mixed clearing plus remaining cash',async()=>{
   await o.goto('/#/erp');await expect(o.getByRole('heading',{name:'Catalog',exact:true})).toBeVisible();
   const stock=o.getByRole('combobox',{name:'Stock balance',exact:true});await expect(stock.getByRole('option',{name:/Packaged coffee/})).toHaveCount(1);await stock.selectOption({label:await stock.getByRole('option',{name:/Packaged coffee/}).innerText()});
   await o.getByRole('button',{name:'New variant',exact:true}).click();await o.getByLabel('Product description').fill('Browser second coffee');await o.getByLabel('Unit price (PHP)').fill('50');await o.getByLabel('Stock units per item').fill('1');await o.getByRole('button',{name:'Save catalog revision'}).click();await expect(o.getByText('Browser second coffee',{exact:true})).toBeVisible();
   await p.goto('/#/pos');await refresh(p);await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();await p.getByRole('combobox',{name:'Register',exact:true}).selectOption({index:1});await p.getByLabel('Opening cash (PHP)').fill('100');await p.getByRole('button',{name:'Open shift',exact:true}).click();await expect(p.getByText('Business date',{exact:false})).toBeVisible();
   await p.getByLabel('Search menu').fill('Synthetic coffee');await p.getByRole('button',{name:/Synthetic coffee/}).click();await p.getByLabel('Quantity',{exact:true}).fill('1');await p.getByRole('button',{name:'Add to cart',exact:true}).click();
   await p.getByLabel('Search menu').fill('Browser second coffee');await p.getByRole('button',{name:/Browser second coffee/}).click();await p.getByLabel('Quantity',{exact:true}).fill('1');await p.getByRole('button',{name:'Add to cart',exact:true}).click();await expect(p.getByLabel('Quantity for Browser second coffee')).toHaveValue('1');
   await p.reload();await expect(p.getByLabel('Quantity for Synthetic coffee')).toHaveValue('1');await expect(p.getByLabel('Quantity for Browser second coffee')).toHaveValue('1');
   await p.getByRole('button',{name:'Confirm multi-item cart'}).click();await expect(p.getByText(/Total ₱150\.00/)).toBeVisible();await expect(p.getByLabel('Quantity for Browser second coffee')).toHaveCount(0);
   await p.getByLabel('Evidence reference').fill('BROWSER-MIXED-'+Date.now());await p.getByLabel('Clearing amount (PHP)').fill('50');await p.getByRole('button',{name:'Submit evidence for review'}).click();await expect(p.getByRole('cell',{name:'Pending',exact:true})).toBeVisible();await expect(p.getByText(/Confirmed payment ₱0\.00/)).toBeVisible();
   await expect(k.getByRole('button',{name:'Accept ticket'})).toHaveCount(0);
   await expect(m.getByRole('heading',{name:'Independent payment evidence review'})).toBeVisible();const evidenceRow=m.getByRole('row').filter({has:m.getByRole('cell',{name:/BROWSER-MIXED-/})});await expect(evidenceRow.getByRole('cell',{name:'₱50.00',exact:true})).toBeVisible({timeout:12000});await m.getByLabel('Evidence review reason').fill('Synthetic independent evidence verified');await evidenceRow.getByRole('button',{name:'Confirm evidence',exact:true}).click();
   await expect(p.getByText(/Confirmed payment ₱50\.00/)).toBeVisible({timeout:12000});await expect(p.getByText('Remaining balance ₱100.00',{exact:true})).toBeVisible();await expect(k.getByRole('button',{name:'Accept ticket'})).toHaveCount(0);
   await p.getByLabel('Cash received (PHP)').fill('120');await p.getByRole('button',{name:'Record cash intent'}).click();await expect(p.getByText(/Change ₱20\.00/)).toBeVisible();await p.getByRole('button',{name:'Complete existing cash intent'}).click();await expect(p.getByText(/Confirmed payment ₱150\.00/)).toBeVisible();await p.screenshot({path:info.outputPath('mixed-tender.png'),fullPage:true});
   await expect(k.getByRole('button',{name:'Accept ticket'})).toBeVisible({timeout:12000});await k.getByRole('button',{name:'Accept ticket'}).click();await k.getByRole('button',{name:'Start preparation'}).click();await k.getByRole('button',{name:'Mark ready'}).click();await expect(p.getByRole('button',{name:'Confirm handoff'})).toBeVisible({timeout:12000});await p.getByRole('button',{name:'Confirm handoff'}).click();await expect(p.getByText(/Fulfilled · Total/)).toBeVisible();
   await p.getByLabel('Actual counted cash (PHP)').fill('200');await p.getByRole('button',{name:'Submit blind count'}).click();await expect(p.getByLabel('Close reason')).toBeVisible();await p.getByLabel('Manager approval reference (if required)').fill('');await p.getByLabel('Close reason').fill('Synthetic exact count');await p.getByRole('button',{name:'Close drawer'}).click();await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();
   await o.goto('/#/owner');await expect(o.getByRole('heading',{name:'Closed drawer reconciliation'})).toBeVisible();const finalReport=await o.request.get('/api/v1/qualification/branches/'+branch+'/sales/report');expect(finalReport.status()).toBe(200);const result=await finalReport.json();expect(result.closedShifts.some((x:{expectedCentavos:number;actualCentavos:number})=>x.expectedCentavos===20000&&x.actualCentavos===20000)).toBe(true);expect(result.journals.some((x:{postingType:string})=>x.postingType==='tender_clearing')).toBe(true);expect(result.journals.every((x:{debitCentavos:number;creditCentavos:number})=>x.debitCentavos===x.creditCentavos)).toBe(true);
  });

 }finally{await Promise.allSettled(sessions.map(s=>s.context.close()));}
});

test('actual buyer procurement, independent approval and partial AP settlement',async({browser},info)=>{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1')throw new Error('Operational browser lane requires actual business host');
 test.setTimeout(120000);
 const sessions:Awaited<ReturnType<typeof login>>[]=[];
 try{
  const buyer=await login(browser,process.env.CAFE_TEST_BUYER_USERNAME,process.env.CAFE_TEST_OPERATOR_PASSWORD);sessions.push(buyer);
  const owner=await login(browser,process.env.CAFE_TEST_OWNER_USERNAME,process.env.CAFE_TEST_OWNER_PASSWORD);sessions.push(owner);
  const b=buyer.page,o=owner.page;
  const dateParts=new Intl.DateTimeFormat('en-US',{timeZone:'Asia/Manila',year:'numeric',month:'2-digit',day:'2-digit'}).formatToParts(new Date());const part=(type:string)=>dateParts.find(x=>x.type===type)?.value??'';const businessDate=part('year')+'-'+part('month')+'-'+part('day');
  await b.goto('/#/erp');await expect(b.getByRole('heading',{name:'Inventory',exact:true})).toBeVisible();
  const combo=(page:Page,name:string)=>page.getByRole('combobox',{name,exact:true});
  await expect(combo(b,'Stock balance').getByRole('option',{name:/Packaged coffee/})).toHaveCount(1);
  await combo(b,'Stock balance').selectOption({label:await combo(b,'Stock balance').getByRole('option',{name:/Packaged coffee/}).innerText()});
  await b.getByLabel('Business date',{exact:true}).fill(businessDate);await b.getByLabel('Quantity',{exact:true}).fill('4');await b.getByLabel('Total cost / amount (PHP)',{exact:true}).fill('4');
  await combo(b,'Supplier').selectOption({label:'Synthetic supplier'});await b.getByRole('button',{name:'Create purchase request',exact:true}).click();
  await expect(combo(b,'Purchase request').getByRole('option',{name:/requested · 4 · ₱4\.00/})).toHaveCount(1);
  const requested=await combo(b,'Purchase request').getByRole('option',{name:/requested · 4 · ₱4\.00/}).getAttribute('value');expect(requested).toBeTruthy();
  await combo(b,'Purchase request').selectOption(requested!);await expect(b.getByRole('button',{name:'Approve request',exact:true})).toBeDisabled();
  await o.goto('/#/erp');await expect(combo(o,'Purchase request').getByRole('option',{name:/requested · 4 · ₱4\.00/})).toHaveCount(1);
  await combo(o,'Purchase request').selectOption(requested!);await o.getByRole('button',{name:'Approve request',exact:true}).click();
  await expect(combo(o,'Purchase request').getByRole('option',{name:/approved · 4 · ₱4\.00/})).toHaveCount(1);
  await refresh(b);await expect(combo(b,'Purchase request').getByRole('option',{name:/approved · 4 · ₱4\.00/})).toHaveCount(1);
  await b.getByRole('button',{name:'Issue purchase order',exact:true}).click();await expect(combo(b,'Purchase order').getByRole('option',{name:/0 \/ 4 received · ₱4\.00/})).toHaveCount(1);
  await combo(b,'Purchase order').selectOption({label:await combo(b,'Purchase order').getByRole('option',{name:/0 \/ 4 received/}).innerText()});
  await b.getByLabel('Quantity',{exact:true}).fill('2');await b.getByRole('button',{name:'Receive against purchase order',exact:true}).click();
  await expect(combo(b,'Receiving report').getByRole('option',{name:/2 units · ₱2\.00/})).toHaveCount(1);
  await combo(b,'Receiving report').selectOption({label:await combo(b,'Receiving report').getByRole('option',{name:/2 units · ₱2\.00/}).innerText()});
  await b.getByLabel('Supplier invoice reference').fill('BROWSER-'+Date.now());await b.getByLabel('Total cost / amount (PHP)',{exact:true}).fill('2');await b.getByRole('button',{name:'Match supplier invoice',exact:true}).click();
  await expect(combo(b,'Open document').getByRole('option',{name:/AP · ₱2\.00/})).toHaveCount(1);
  const document=await combo(b,'Open document').getByRole('option',{name:/AP · ₱2\.00/}).getAttribute('value');expect(document).toBeTruthy();
  await combo(b,'Open document').selectOption(document!);await b.getByLabel('Total cost / amount (PHP)',{exact:true}).fill('1');await b.getByRole('button',{name:'Record supplier settlement',exact:true}).click();
  await expect(combo(b,'Open document').getByRole('option',{name:/AP · ₱1\.00/})).toHaveCount(1);
  await b.screenshot({path:info.outputPath('buyer-procurement-ap.png'),fullPage:true});
  const branch=await o.getByLabel('Authorized branch').inputValue();
  const result=await o.request.get('/api/v1/qualification/branches/'+branch+'/erp/documents');expect(result.status()).toBe(200);
  const docs=await result.json();expect(docs.some((x:{documentId:string;principalCentavos:number;outstandingCentavos:number})=>x.documentId===document&&x.principalCentavos===200&&x.outstandingCentavos===100)).toBe(true);
 }finally{await Promise.allSettled(sessions.map(s=>s.context.close()));}
});
