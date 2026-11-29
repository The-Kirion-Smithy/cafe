import {test,expect,type Browser,type Page} from '../../web/node_modules/@playwright/test';
const base=process.env.CAFE_BROWSER_BASE_URL;
async function login(browser:Browser,user:string|undefined,password:string|undefined){
 if(!base||!user||!password)throw new Error('Real isolated HTTPS fixture and named synthetic credentials are required');
 const url=new URL(base);if(url.protocol!=='https:'||!['localhost','127.0.0.1'].includes(url.hostname))throw new Error('Qualification requires HTTPS loopback');
 const context=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true});const page=await context.newPage();page.on('dialog',d=>void d.accept());
 await page.goto('/#/login');await page.getByLabel('Username',{exact:true}).fill(user);await page.getByLabel('Password',{exact:true}).fill(password);await page.getByRole('button',{name:'Sign in',exact:true}).click();await expect(page.getByRole('button',{name:'Sign out'})).toBeVisible();return {context,page};
}
async function refresh(page:Page){await page.getByRole('button',{name:'Refresh server data'}).click();}
test('actual named cashier, kitchen, manager and owner journey',async({browser},info)=>{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1')throw new Error('Operational browser lane must explicitly require actual business host');
 test.setTimeout(120000);
 const password=process.env.CAFE_TEST_OPERATOR_PASSWORD;
 const sessions:Awaited<ReturnType<typeof login>>[]=[];
 try{
  const cashier=await login(browser,process.env.CAFE_TEST_CASHIER_USERNAME,password);sessions.push(cashier);
  const kitchen=await login(browser,process.env.CAFE_TEST_KITCHEN_USERNAME,password);sessions.push(kitchen);
  const manager=await login(browser,process.env.CAFE_TEST_MANAGER_USERNAME,password);sessions.push(manager);
  const owner=await login(browser,process.env.CAFE_TEST_OWNER_USERNAME,process.env.CAFE_TEST_OWNER_PASSWORD);sessions.push(owner);
  const p=cashier.page;await p.goto('/#/pos');await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();await p.getByLabel('Register',{exact:true}).selectOption({index:1});await p.getByLabel('Opening cash (PHP)').fill('100');await p.getByRole('button',{name:'Open shift',exact:true}).click();
  await expect(p.getByText('Business date',{exact:false})).toBeVisible();
  await p.getByLabel('Search menu').fill('Synthetic coffee');await p.getByRole('button',{name:/Synthetic coffee/}).click();await p.getByLabel('Quantity',{exact:true}).fill('2');await p.getByRole('button',{name:'Confirm server-priced order'}).click();
  await expect(p.getByLabel('Order',{exact:true}).locator('option')).toHaveCount(2);await p.getByLabel('Order',{exact:true}).selectOption({index:1});await expect(p.getByText(/Total ₱200\.00/)).toBeVisible();
  await p.getByLabel('Cash received (PHP)').fill('220');await p.getByRole('button',{name:'Record cash intent'}).click();await expect(p.getByText('Pending cash intent — no second exchange')).toBeVisible();await expect(p.getByText(/Change ₱20\.00/)).toBeVisible();await p.getByRole('button',{name:'Complete existing cash intent'}).click();await expect(p.getByText(/Confirmed payment ₱200\.00/)).toBeVisible();
  for(const width of [320,768,1440]){await p.setViewportSize({width,height:900});expect(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();await p.screenshot({path:info.outputPath('cashier-'+width+'.png'),fullPage:true});}
  const k=kitchen.page;await k.goto('/#/kitchen');await expect(k.getByRole('button',{name:'Accept ticket'})).toBeVisible();await k.getByRole('button',{name:'Accept ticket'}).click();await k.getByRole('button',{name:'Start preparation'}).click();await k.getByRole('button',{name:'Mark ready'}).click();await expect(k.getByText('Awaiting cashier handoff')).toBeVisible();await k.screenshot({path:info.outputPath('kitchen.png'),fullPage:true});
  await refresh(p);await p.getByRole('button',{name:'Confirm handoff'}).click();await expect(p.getByText(/Fulfilled · Total/)).toBeVisible();await p.getByLabel('Actual counted cash (PHP)').fill('299');await p.getByRole('button',{name:'Submit blind count'}).click();await expect(p.getByLabel('Close reason')).toBeVisible();await expect(p.getByText('Expected',{exact:true})).toHaveCount(0);
  const m=manager.page;await m.goto('/#/owner');await expect(m.getByText('Independent count review')).toBeVisible();await expect(m.getByText('₱299.00',{exact:true})).toBeVisible();await m.getByLabel('Approval reason').fill('Synthetic count difference');await m.getByRole('button',{name:'Approve difference'}).click();const approvalStatus=m.getByRole('status').filter({hasText:'approvalId:'});await expect(approvalStatus).toBeVisible();const approval=(await approvalStatus.innerText()).match(/approvalId: ([a-f0-9-]{36})/i)?.[1];expect(approval).toBeTruthy();
  await p.getByLabel('Manager approval reference (if required)').fill(approval!);await p.getByLabel('Close reason').fill('Synthetic count difference');await p.getByRole('button',{name:'Close drawer'}).click();await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();
  const o=owner.page;await o.goto('/#/owner');await expect(o.getByText('Closed drawer reconciliation')).toBeVisible();await expect(o.getByText('₱299.00',{exact:true})).toBeVisible();await o.screenshot({path:info.outputPath('owner-reconciliation.png'),fullPage:true});const branch=await o.getByLabel('Authorized branch').inputValue();const report=await o.request.get('/api/v1/qualification/branches/'+branch+'/sales/report');expect(report.status()).toBe(200);const data=await report.json();expect(data.closedShifts.some((x:{expectedCentavos:number;actualCentavos:number})=>x.expectedCentavos===30000&&x.actualCentavos===29900)).toBe(true);expect(data.journals.length).toBeGreaterThan(0);expect(data.journals.every((x:{debitCentavos:number;creditCentavos:number})=>x.debitCentavos===x.creditCentavos)).toBe(true);
  await o.goto('/#/erp');await expect(o.getByText('Locations and ingredients')).toBeVisible();await o.screenshot({path:info.outputPath('erp.png'),fullPage:true});
 }finally{for(const s of sessions)await s.context.close();}
});
