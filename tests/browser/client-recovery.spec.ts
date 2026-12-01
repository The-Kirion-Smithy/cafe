import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
const origin='https://client-only.invalid', actor='11111111-1111-4111-8111-111111111111',branch='22222222-2222-4222-8222-222222222222',terminal='33333333-3333-4333-8333-333333333333',drawer='44444444-4444-4444-8444-444444444444';
const business='/api/v1/business/branches/'+branch;
// Browser-only fault injection against the actual compiled bundle. No server/DB,
// payment, TLS installation, or business acceptance is inferred from these tests.
async function fixture(context:BrowserContext,mode:'people'|'sales',retryStatus=200){
 const attempts:string[]=[];const unexpected:string[]=[];
 await context.route('**/*',async route=>{
  const req=route.request(),url=new URL(req.url()),p=url.pathname;
  if(url.hostname!=='client-only.invalid'){await route.abort();return;}
  const json=(value:unknown,status=200)=>route.fulfill({status,contentType:'application/json',body:JSON.stringify(value)});
  if(p.startsWith('/api/')||p.startsWith('/health/')){
   if(p==='/health/live')return json({status:'live'});
   if(p==='/health/ready')return json({status:'ready'});
   if(p==='/api/v1/auth/session')return json({actorId:actor,username:'client-test',displayName:'Client test',expiresAt:'2099-01-01T00:00:00Z'});
   if(p==='/api/v1/auth/csrf')return json({token:'client-only-csrf'});
   if(p==='/api/v1/platform/branches')return json([{branchId:branch,name:'Client test branch',isOwner:false}]);
   if(p==='/api/v1/platform/branches/'+branch+'/permissions')return json({branchId:branch,features:[{feature:mode,available:true,enabled:true},{feature:'platform',available:true,enabled:true}],permissions:mode==='people'?[{feature:'people',action:'attendance.self'}]:[{feature:'sales',action:'shift.read'},{feature:'sales',action:'open'},{feature:'platform',action:'device.pair'}]});
   if(p==='/api/v1/platform/branches/'+branch+'/devices/current')return json({terminalId:terminal});
   if(p===business+'/people/my-attendance')return json([]);
   if(p===business+'/sales/current-shift')return json(null);
   if(p===business+'/sales/registers')return json([{drawerId:drawer,terminalId:terminal,label:'Actual terminal identity fixture',enabled:true}]);
   if((p===business+'/people/clock-in'||p===business+'/sales/open')&&req.method()==='POST'){
    expect(req.headers()['x-csrf-token']).toBe('client-only-csrf');
    attempts.push(req.postData()??'');
    if(attempts.length===1)return route.abort('failed');
    if(retryStatus!==200)return json({code:'denied'},retryStatus);
    return json({replayed:true,result:{attendanceId:'55555555-5555-4555-8555-555555555555'}});
   }
   unexpected.push(req.method()+' '+p);return json({code:'not_fixture'},404);
  }
  if(req.method()!=='GET'||!(p==='/'||/^\/assets\/[A-Za-z0-9_.-]+$/.test(p))){await route.abort();return;}
  const file=resolve(process.cwd(),'dist-operational',p==='/'?'index.html':p.slice(1));
  const type=p==='/'?'text/html':p.endsWith('.css')?'text/css':'application/javascript';
  await route.fulfill({status:200,contentType:type,body:await readFile(file)});
 });
 return{attempts,unexpected};
}
test('lost response survives new tab and exact replay',async({context,page})=>{
 const f=await fixture(context,'people');
 await page.goto(origin+'/#/people');
 await expect(page.getByRole('button',{name:'Clock in',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'Clock in',exact:true}).click();
 await expect(page.getByText('Commit status uncertain — new writes blocked.',{exact:true})).toBeVisible();
 expect(f.attempts).toHaveLength(1);
 const other=await context.newPage();await other.goto(origin+'/#/people');
 await expect(other.getByRole('button',{name:'Clock in',exact:true})).toBeDisabled();
 await expect(other.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 await other.getByRole('button',{name:'Recheck exact request'}).click();
 await expect(other.getByText('Existing server receipt',{exact:true})).toBeVisible();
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
 await page.getByLabel('Opening cash (PHP)').fill('100');
 await expect(page.getByRole('button',{name:'Open shift',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'Open shift',exact:true}).click();
 await expect(page.getByRole('button',{name:'Recheck exact request'})).toBeEnabled();
 await page.reload();
 await page.getByRole('button',{name:'Recheck exact request'}).click();
 await expect(page.getByText('Original verified device custody cannot be re-established. Supervisor reconciliation required.',{exact:true})).toBeVisible();
 expect(f.attempts).toHaveLength(1);expect(f.unexpected).toEqual([]);
});
test('operational HTTP refuses before any API request',async({context,page})=>{
 const f=await fixture(context,'people');
 await page.goto('http://client-only.invalid/#/login');
 await expect(page.getByRole('heading',{name:'Secure connection required'})).toBeVisible();
 expect(f.attempts).toEqual([]);expect(f.unexpected).toEqual([]);
});
