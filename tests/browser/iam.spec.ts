import {test,expect} from '../../web/node_modules/@playwright/test';
const base=process.env.CAFE_BROWSER_BASE_URL;
const owner=process.env.CAFE_TEST_OWNER_USERNAME;
const password=process.env.CAFE_TEST_OWNER_PASSWORD;
test('actual HTTPS IAM: login, create role and user, deny nonowner, logout',async({page,browser},info)=>{
 if(!base){if(process.env.CAFE_REQUIRE_IAM==='1')throw new Error('Required real HTTPS host missing');test.skip(true,'Requires W04 real HTTPS host; not an IAM qualification');return;}
 if(!owner||!password)throw new Error('Synthetic owner credentials required');
 expect(new URL(base).protocol).toBe('https:');
 const suffix=Date.now().toString(36),name='QA '+suffix,user='qa-'+suffix,secret='SyntheticQA!'+suffix+'-only';
 await page.goto('/#/login');
 await page.getByLabel('Username',{exact:true}).fill(owner);await page.getByLabel('Password',{exact:true}).fill(password);
 await page.getByRole('button',{name:'Sign in',exact:true}).click();
 await expect(page.getByRole('button',{name:'Sign out'})).toBeVisible();
 await expect(page.getByRole('link',{name:/Users & roles/})).toBeVisible();
 for(const width of [320,768,1440]){
  await page.setViewportSize({width,height:900});await page.goto('/#/owner');
  await expect(page.getByRole('heading',{name:/^(Business overview|Dashboard & approvals|Overview & approvals)$/})).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();
  await page.screenshot({path:info.outputPath('owner-'+width+'.png'),fullPage:true});
 }
 await page.goto('/#/admin');
 await page.getByRole('tab',{name:/Roles & permissions/}).click();
 await expect(page.getByRole('heading',{name:'Branch roles',exact:true})).toBeVisible();
 await page.getByLabel('Role name').fill(name);
 await page.locator('details summary',{hasText:'Terminal Pairing & Platform'}).click();
 await page.getByLabel('View platform event log').check();
 await page.getByRole('button',{name:'Create role',exact:true}).click();
 await page.getByRole('dialog').getByRole('button',{name:'Create role',exact:true}).click();
 await expect(page.getByRole('tabpanel').getByText(name,{exact:true})).toBeVisible();
 await page.getByRole('tab',{name:/Staff accounts/}).click();
 await page.getByRole('button',{name:'+ Add staff member'}).click();
 const addDialog=page.getByRole('dialog');
 await addDialog.getByLabel(/Full name/).fill('QA cashier '+suffix);
 await addDialog.getByLabel(/Username/).fill(user);
 const roleSelect=addDialog.getByRole('combobox',{name:'Role',exact:true});
 await expect(roleSelect.getByRole('option',{name,exact:true})).toHaveCount(1);
 await roleSelect.selectOption({label:name});
 await addDialog.getByLabel(/Initial password/).fill(secret);
 await addDialog.getByRole('button',{name:'Create staff account'}).click();
 await expect(page.getByText('QA cashier '+suffix,{exact:true})).toBeVisible();
 const branches=await (await page.request.get('/api/v1/platform/branches')).json();
 const branch=branches[0].branchId;
 expect((await page.request.put('/api/v1/platform/branches/'+branch+'/iam/features/platform',{data:{enabled:false}})).status()).toBe(400);
 const csrf=await (await page.request.get('/api/v1/auth/csrf')).json();
 const forbidden=await page.request.put('/api/v1/platform/branches/'+branch+'/iam/features/sales',{headers:{'X-CSRF-TOKEN':csrf.token},data:{enabled:true}});expect(forbidden.status()).toBe(409);
 const ownerData=await (await page.request.get('/api/v1/platform/branches/'+branch+'/iam')).json();const protectedOwner=ownerData.members.find((m:{isOwner:boolean})=>m.isOwner);const createdRole=ownerData.roles.find((r:{name:string})=>r.name===name);expect(protectedOwner).toBeTruthy();expect(createdRole).toBeTruthy();
 expect((await page.request.put('/api/v1/platform/branches/'+branch+'/iam/members/'+protectedOwner.actorId+'/role',{headers:{'X-CSRF-TOKEN':csrf.token},data:{roleId:createdRole.roleId}})).status()).toBe(403);
 const ctx=await browser.newContext({baseURL:base,ignoreHTTPSErrors:new URL(base).hostname==='localhost'});try{
  const cashier=await ctx.newPage();await cashier.goto('/#/login');await cashier.getByLabel('Username',{exact:true}).fill(user);await cashier.getByLabel('Password',{exact:true}).fill(secret);await cashier.getByRole('button',{name:'Sign in',exact:true}).click();await expect(cashier.getByRole('button',{name:'Sign out'})).toBeEnabled();
  await cashier.goto('/#/admin');await expect(cashier).toHaveURL(/#\/admin$/);await expect(cashier.getByText('Access denied',{exact:true})).toBeVisible();await expect(cashier.getByText('Role permissions')).toHaveCount(0);
  expect((await ctx.request.get('/api/v1/platform/branches/'+branch+'/iam')).status()).toBe(403);
  await cashier.getByRole('button',{name:'Sign out'}).click();await expect(cashier.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
  expect((await ctx.request.get('/api/v1/auth/session')).status()).toBe(401);
 }finally{await ctx.close();}
 await page.getByRole('button',{name:'Sign out'}).click();await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
 expect((await page.request.get('/api/v1/auth/session')).status()).toBe(401);
});
