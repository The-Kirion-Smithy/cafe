import {randomUUID} from 'node:crypto';
import {test,expect,type Browser} from '../../web/node_modules/@playwright/test';

const base=process.env.CAFE_BROWSER_BASE_URL;

async function login(browser:Browser,user:string|undefined,password:string|undefined){
 if(!base||!user||!password)throw new Error('Real isolated HTTPS fixture and named synthetic credentials are required');
 const url=new URL(base);
 if(url.protocol!=='https:'||!['localhost','127.0.0.1'].includes(url.hostname))throw new Error('Qualification requires HTTPS loopback');
 const context=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true,viewport:{width:1440,height:900}});
 const page=await context.newPage();
 page.setDefaultTimeout(15000);
 await page.goto('/#/login');
 await page.getByLabel('Username',{exact:true}).fill(user);
 await page.getByLabel('Password',{exact:true}).fill(password);
 const response=page.waitForResponse(r=>r.url().endsWith('/api/v1/auth/login')&&r.request().method()==='POST');
 await page.getByRole('button',{name:'Sign in',exact:true}).click();
 const loginResponse=await response;
 expect(loginResponse.status(),`Named synthetic login ${user} must return HTTP 200`).toBe(200);
 await expect(page.getByRole('button',{name:'Sign out'})).toBeEnabled();
 const session=await page.request.get('/api/v1/auth/session');
 expect(session.status()).toBe(200);
 expect((await session.json()).username).toBe(user);
 return {context,page};
}

test('actual pilot HTTPS owner workspaces, settings 58/80mm preview, and mobile zero-overflow',async({browser},info)=>{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1')throw new Error('Operational browser lane must explicitly require actual business host');
 test.setTimeout(180000);
 const owner=await login(browser,process.env.CAFE_TEST_OWNER_USERNAME,process.env.CAFE_TEST_OWNER_PASSWORD);
 try{
  const o=owner.page;
  await o.goto('/#/owner');
  await expect(o.getByRole('heading',{name:'Business overview',exact:true})).toBeVisible();
  await o.screenshot({path:info.outputPath('pilot-owner.png'),fullPage:true});

  // Owner Approvals -> Expenses & float policies must NOT show spurious unpaired current-shift Access denied alerts
  await o.goto('/#/owner/expenses');
  await expect(o.getByRole('heading',{name:'Cashier expenses & branch review',exact:true})).toBeVisible();
  await expect(o.getByText('Access denied. Permissions may have changed.')).toHaveCount(0);

  // Settings: standalone 58mm/80mm live preview toggle works and mobile 390px has zero horizontal overflow
  await o.goto('/#/settings');
  await expect(o.getByText('Live 58mm sample preview')).toBeVisible();
  await o.getByRole('group',{name:'Preview roll width'}).getByRole('button',{name:'80mm',exact:true}).click();
  await expect(o.getByText('Live 80mm sample preview')).toBeVisible();
  await o.setViewportSize({width:390,height:844});
  expect(await o.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth)).toBeTruthy();
  await o.screenshot({path:info.outputPath('pilot-settings-390.png'),fullPage:true});
  await o.setViewportSize({width:1440,height:900});

  // Menu, Inventory & Financial reports load cleanly without Access denied alerts
  for(const hash of ['/#/menu','/#/erp','/#/reports']){
   await o.goto(hash);
   await expect(o.getByText('Access denied. Permissions may have changed.')).toHaveCount(0);
  }
 }finally{
  await owner.context.close();
 }
});

test('actual pilot HTTPS unpaired POS guard, terminal pairing, FORGE shift lifecycle, sale, KDS, variance close, and re-lock',async({browser},info)=>{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1')throw new Error('Operational browser lane must explicitly require actual business host');
 test.setTimeout(240000);
 const password=process.env.CAFE_TEST_OPERATOR_PASSWORD;
 const sessions:Awaited<ReturnType<typeof login>>[]=[];
 try{
  const owner=await login(browser,process.env.CAFE_TEST_OWNER_USERNAME,process.env.CAFE_TEST_OWNER_PASSWORD);sessions.push(owner);
  const cashier=await login(browser,process.env.CAFE_TEST_CASHIER_USERNAME,password);sessions.push(cashier);
  const kitchen=await login(browser,process.env.CAFE_TEST_KITCHEN_USERNAME,password);sessions.push(kitchen);
  const manager=await login(browser,process.env.CAFE_TEST_MANAGER_USERNAME,password);sessions.push(manager);

  const o=owner.page,p=cashier.page,k=kitchen.page,m=manager.page;

  // 1. Owner publishes an enabled ₱100.00 FixedFloat opening-float policy for Front counter and issues a 5-minute pairing code for ci-cashier.
  // Issuing a device row disables the CAFE_QUALIFICATION_TERMINAL fallback so ci-cashier genuinely exercises the unpaired 403 guard first.
  const branches=await (await o.request.get('/api/v1/platform/branches')).json();
  const branchId:string=branches[0].branchId;
  const openRegs=await (await o.request.get('/api/v1/qualification/branches/'+branchId+'/erp/opening-registers')).json();
  const frontDrawerId:string=openRegs.find((r:{enabled:boolean})=>r.enabled).drawerId;
  const csrfToken=(await (await o.request.get('/api/v1/auth/csrf')).json()).token;
  const policyRevisionId=randomUUID();
  const policyRes=await o.request.post('/api/v1/qualification/branches/'+branchId+'/erp/opening-float-policy',{
   headers:{'X-CSRF-TOKEN':csrfToken},
   data:{
    key:randomUUID(),
    command:{
     sourceId:policyRevisionId,
     revisionId:policyRevisionId,
     drawerId:frontDrawerId,
     expectedRevisionId:null,
     amountCentavos:10000,
     enabled:true,
     reason:'Pilot qualification opening float policy',
     fundingMode:'FixedFloat',
     allowAdditionalFunding:false,
    },
   },
  });
  expect(policyRes.status()).toBe(200);

  await o.goto('/#/devices');
  await expect(o.getByRole('heading',{name:'Issue a 5-minute pairing code (Branch Owner)',exact:true})).toBeVisible();
  await o.getByRole('combobox',{name:'Staff member (cashier)',exact:true}).selectOption({label:'ci-cashier (@ci-cashier)'});
  await o.getByRole('combobox',{name:'Counter register',exact:true}).selectOption({index:1});
  await o.getByLabel(/Device name/).fill('Pilot Counter Terminal');
  await o.getByRole('button',{name:'Issue 5-minute pairing code',exact:true}).click();
  const issuedInput=o.getByLabel('Issued pairing credential');
  await expect(issuedInput).toBeVisible();
  const pairingCode=await issuedInput.inputValue();
  expect(pairingCode).toMatch(/^[a-f0-9-]{36}\.[a-f0-9]{64}$/i);

  // 2. Unpaired cashier POS shows clean pairing guidance, zero stacked Access denied alerts, no no-op Open Shift button, and zero mobile overflow
  await p.goto('/#/pos');
  await expect(p.getByText('Counter pairing required',{exact:true})).toBeVisible({timeout:15000});
  await expect(p.getByText('This browser is not paired to a counter register',{exact:true})).toBeVisible();
  await expect(p.getByText('Access denied. Permissions may have changed.')).toHaveCount(0);
  await expect(p.getByRole('button',{name:'Open Shift',exact:true})).toHaveCount(0);
  await p.setViewportSize({width:390,height:844});
  expect(await p.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth)).toBeTruthy();
  await p.screenshot({path:info.outputPath('pilot-pos-unpaired-390.png'),fullPage:true});
  await p.setViewportSize({width:1440,height:900});

  // 3. Cashier pairs inline right from POS -> locked Register Closed Open Shift wizard appears
  await p.getByLabel('One-time pairing credential').fill(pairingCode);
  await p.getByRole('button',{name:'Pair this browser',exact:true}).click();
  await expect(p.getByText('Register Closed').first()).toBeVisible({timeout:15000});
  await expect(p.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);

  // 4. Cashier completes progressive 3-step Open Shift wizard -> counter unlocks
  await p.getByRole('button',{name:'Next: Count opening float →',exact:true}).click();
  await p.getByLabel('Physical opening cash counted (PHP)',{exact:true}).fill('100.00');
  await p.getByLabel('Opening count note / reference',{exact:true}).fill('Pilot opening float count');
  await p.getByRole('button',{name:'Next: Review & open →',exact:true}).click();
  await p.getByRole('button',{name:'Open shift',exact:true}).click();
  await expect(p.getByRole('heading',{name:'Menu',exact:true})).toBeVisible({timeout:15000});
  await expect(p.getByText('Synthetic coffee')).toBeVisible();
  await p.screenshot({path:info.outputPath('pilot-pos-active.png'),fullPage:true});

  // 5. Cashier rings up Synthetic coffee (₱100.00) and completes cash payment (₱120.00 received -> ₱20.00 change)
  await p.getByRole('button',{name:/Synthetic coffee/}).click();
  await p.getByRole('button',{name:/^Confirm order/}).click();
  await expect(p.getByLabel('Cash received (PHP)',{exact:true})).toBeVisible({timeout:15000});
  await p.getByLabel('Cash received (PHP)',{exact:true}).fill('120.00');
  await p.getByRole('button',{name:/^Record cash payment/}).click();
  const confirmCashBtn=p.getByRole('button',{name:/^Confirm cash received/});
  await expect(confirmCashBtn).toBeVisible({timeout:15000});
  await confirmCashBtn.click();
  await expect(p.getByText('PAYMENT SUCCESSFUL')).toBeVisible({timeout:15000});
  await p.getByRole('button',{name:'No, Continue',exact:true}).click();

  // 6. Kitchen accepts, prepares, and marks ticket ready
  await k.goto('/#/kitchen');
  await expect(k.getByRole('button',{name:'Accept ticket'})).toBeVisible({timeout:15000});
  await k.getByRole('button',{name:'Accept ticket'}).click();
  await expect(k.getByRole('button',{name:'Start preparation'})).toBeVisible({timeout:15000});
  await k.getByRole('button',{name:'Start preparation'}).click();
  await expect(k.getByRole('button',{name:'Mark ready'})).toBeVisible({timeout:15000});
  await k.getByRole('button',{name:'Mark ready'}).click();
  await expect(k.getByText('Awaiting cashier handoff')).toBeVisible({timeout:15000});
  await k.screenshot({path:info.outputPath('pilot-kitchen.png'),fullPage:true});

  // 7. Cashier hands off ready order
  await p.goto('/#/pos/handoff');
  await expect(p.getByRole('button',{name:'Confirm handoff'})).toBeVisible({timeout:15000});
  await p.getByRole('button',{name:'Confirm handoff'}).click();
  await expect(p.getByRole('button',{name:'Confirm handoff'})).toHaveCount(0,{timeout:15000});

  // 8. Cashier starts guided Close Shift -> Blind count (₱199.00 vs ₱200.00 expected = -₱1.00 variance) -> Request supervisor authorization
  await p.getByRole('button',{name:'Close Shift…',exact:true}).click();
  await p.getByRole('button',{name:'Lock counter & start blind count',exact:true}).click();
  await expect(p.getByText('Blind count confidentiality active',{exact:true})).toBeVisible({timeout:15000});
  await expect(p.getByText('Hidden until count submitted')).toBeVisible();
  await p.getByLabel('Actual counted cash (PHP)',{exact:true}).fill('199.00');
  await p.getByRole('button',{name:'Review blind count →',exact:true}).click();
  await p.getByRole('button',{name:'Submit blind count',exact:true}).click();
  await expect(p.getByText('Expected cash',{exact:true})).toBeVisible({timeout:15000});
  await p.getByLabel('Variance explanation note',{exact:true}).fill('1 PHP coin short during pilot verification');
  await p.getByRole('button',{name:'Request supervisor authorization',exact:true}).click();
  await expect(p.getByText('Awaiting independent supervisor authorization',{exact:true})).toBeVisible({timeout:15000});

  // 9. Independent Manager authorizes variance and closes shift atomically
  await m.goto('/#/owner/approvals');
  await expect(m.getByText(/Counted ₱199\.00/)).toBeVisible({timeout:15000});
  await m.getByRole('button',{name:'Review',exact:true}).first().click();
  await m.getByLabel('Approval reason',{exact:true}).fill('Verified 1 PHP coin shortage');
  await m.getByRole('button',{name:/^Authorize & close shift \(/}).click();
  await m.getByRole('button',{name:'Authorize & close shift',exact:true}).click();
  await expect(m.getByText(/Counted ₱199\.00/)).toHaveCount(0,{timeout:15000});
  await m.screenshot({path:info.outputPath('pilot-manager-close.png'),fullPage:true});

  // 10. Cashier counter is immediately re-locked in Register Closed state
  await p.goto('/#/pos');
  await expect(p.getByText('Register Closed').first()).toBeVisible({timeout:15000});
  await expect(p.getByRole('heading',{name:'Menu',exact:true})).toHaveCount(0);
 }finally{
  for(const s of sessions)await s.context.close().catch(()=>{});
 }
});
