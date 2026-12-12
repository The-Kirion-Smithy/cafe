import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {disposableSql as db} from './disposable-database';
import {execFileSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
const base='https://localhost:5443';
async function login(c:BrowserContext,user:string){const csrf=async()=>{const r=await c.request.get('/api/v1/auth/csrf');expect(r.status()).toBe(200);return(await r.json()).token;};const r=await c.request.post('/api/v1/auth/login',{headers:{'X-CSRF-TOKEN':await csrf()},data:{username:user,password:user==='ci-owner'?'Synthetic-CI-owner-2026!':'Synthetic-CI-user-2026!'}});expect(r.status(),await r.text()).toBe(200);return csrf();}
const money=(v:number)=>(v/100).toFixed(2);
test('real seven report families: downloads, exact filters, totals, denial and all-session sign-out',async({browser},info)=>{
 test.setTimeout(180000);expect(db('SELECT current_database()')).toBe('cafe_qualification');
 const contexts:BrowserContext[]=[];const create=async()=>{const c=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true,acceptDownloads:true});contexts.push(c);return c;};
 try{
 const reader=await create(),second=await create(),denied=await create(),anonymous=await create(),owner=await create();const ownerToken=await login(owner,'ci-owner');await login(reader,'ci-buyer');await login(second,'ci-buyer');await login(denied,'ci-cashier');
 const branch=(await(await reader.request.get('/api/v1/platform/branches')).json())[0].branchId,path='/api/v1/qualification/branches/'+branch+'/erp/';
 const get=async(n:string)=>{const r=await reader.request.get(path+n);expect(r.status(),n+' '+await r.text()).toBe(200);return r.json();};
 const day=db("SELECT (now() AT TIME ZONE 'Asia/Manila')::date"),dates='from='+day+'&through='+day;
 const account=db(`SELECT account_id FROM erp_account WHERE branch_id='${branch}' AND code='receipt'`),party=(await get('parties')).find((r:any)=>r.supplier).partyId;
 let page=await reader.newPage();const receipts:any[]=[];
 const families=[
 {name:'trial-balance',route:'trial-balance',query:dates,title:'Trial Balance',csv:true,setup:async()=>{await page.getByLabel('Report period from',{exact:true}).fill(day);await page.getByLabel('Report period through',{exact:true}).fill(day);await page.getByRole('button',{name:'Run authoritative reports',exact:true}).click();}},
 {name:'party-statement',route:'trial-balance',query:'partyId='+party+'&kind=AP&'+dates,title:'AP Statement of Account',csv:false,setup:async()=>{await page.getByLabel('Report period from',{exact:true}).fill(day);await page.getByLabel('Report period through',{exact:true}).fill(day);await page.getByLabel('Statement type',{exact:true}).selectOption('AP');await page.getByLabel('Statement party',{exact:true}).selectOption(party);await page.getByRole('button',{name:'Run authoritative reports',exact:true}).click();}},
 {name:'income-statement',route:'income',query:dates,title:'Income Statement',csv:true,setup:async()=>{await page.getByLabel('Income statement from',{exact:true}).fill(day);await page.getByLabel('Income statement through',{exact:true}).fill(day);}},
 {name:'financial-position',route:'position',query:'asOf='+day,title:'Financial Position',csv:true,setup:async()=>{await page.getByLabel('Financial position as of',{exact:true}).fill(day);}},
 {name:'general-ledger',route:'ledger',query:'accountId='+account+'&'+dates,title:'General Ledger',csv:true,setup:async()=>{await page.getByRole('combobox',{name:'General ledger account',exact:true}).selectOption(account);await page.getByLabel('General ledger from',{exact:true}).fill(day);await page.getByLabel('General ledger through',{exact:true}).fill(day);}},
 {name:'aging',route:'aging',query:'kind=AP&asOf='+day,title:'AP Aging Report',csv:false,setup:async()=>{await page.getByLabel('Aging ledger',{exact:true}).selectOption('AP');await page.getByLabel('Aging as of',{exact:true}).fill(day);}},
 {name:'historical-profitability',route:'margins',query:dates,title:'Historical Profitability',csv:false,setup:async()=>{await page.getByLabel('Profitability from',{exact:true}).fill(day);await page.getByLabel('Profitability through',{exact:true}).fill(day);}}
 ];
 for(const f of families){
  if(f.name==='historical-profitability')page=await owner.newPage();const raw=await (f.name==='historical-profitability'?owner:reader).request.get(path+f.name+'?'+f.query);expect(raw.status()).toBe(200);const data=await raw.json();await page.goto('/#/reports/'+f.route);await f.setup();const controls=page.getByRole('group',{name:'Export '+f.name.replace(/-/g,' '),exact:true});await expect(controls).toBeVisible();expect(await controls.getByRole('button',{name:'CSV',exact:true}).count()).toBe(f.csv?1:0);
  for(const format of f.csv?['pdf','xlsx','csv']:['pdf','xlsx']){
   const url=path+f.name+'.'+format+'?'+f.query;
   expect((await denied.request.get(url)).status(),f.name+' '+format+' denial').toBe(403);expect((await anonymous.request.get(url)).status()).toBe(401);
   const responsePromise=page.waitForResponse(r=>new URL(r.url()).pathname===path+f.name+'.'+format);
   const downloadPromise=page.waitForEvent('download');await controls.getByRole('button',{name:format==='pdf'?'Download PDF':format==='xlsx'?'Download Excel (.xlsx)':'CSV',exact:true}).click();
   const response=await responsePromise;expect(response.status()).toBe(200);const actual=new URL(response.url()).searchParams;for(const [k,v]of new URLSearchParams(f.query))expect(actual.get(k),f.name+' '+k).toBe(v);
   const download=await downloadPromise;expect(await download.failure()).toBeNull();const file=info.outputPath(f.name+'.'+format);await download.saveAs(file);const bytes=readFileSync(file);expect(bytes.length).toBeGreaterThan(50);
   let text='';if(format==='pdf'){expect(bytes.subarray(0,5).toString()).toBe('%PDF-');text=execFileSync('pdftotext',['-layout',file,'-'],{encoding:'utf8'});expect(text).toContain(f.title);expect(text).toContain('INTERNAL NON-FISCAL REPORT');}
   else if(format==='xlsx'){execFileSync('unzip',['-t',file]);text=execFileSync('unzip',['-p',file,'xl/worksheets/sheet1.xml'],{encoding:'utf8'});expect(text).toContain(f.title);expect(text).toContain('INTERNAL NON-FISCAL REPORT');}else text=bytes.toString('utf8');
   expect(text).toContain(day);
   const expected=f.name==='trial-balance'?data.movementDebit:f.name==='financial-position'?data.postedDebitCentavos:f.name==='general-ledger'?data.periodDebitCentavos:f.name==='party-statement'?data.closingCentavos:f.name==='historical-profitability'?data.completeOriginalBillCentavos:f.name==='aging'?data.totalOutstandingCentavos:null;
   if(expected!==null&&expected!==undefined){const amount=format==='csv'?String(expected):money(expected);expect(text.replaceAll(',',''),f.name+' total '+expected).toContain(amount);}
   if(f.name==='income-statement'){for(const a of data.accounts){expect(text).toContain(a.code);const amount=format==='csv'?String(a.movementDebitCentavos):money(a.movementDebitCentavos);expect(text.replaceAll(',','')).toContain(amount);}expect(data.grossMarginCentavos).toBeNull();expect(text).toContain('classification_incomplete');}
   if(format==='xlsx'){
    const rows=JSON.parse(execFileSync('python3',['-c',"import xml.etree.ElementTree as E,json,sys; r=E.fromstring(sys.stdin.read()); n={'m':'http://schemas.openxmlformats.org/spreadsheetml/2006/main'}; print(json.dumps([{c.attrib['r'].rstrip('0123456789'):''.join(c.itertext()) for c in row} for row in r.findall('.//m:row',n)]))"],{input:text,encoding:'utf8'}));
    const row=(label:string)=>{const r=rows.find((r:any)=>Object.values(r).includes(label));expect(r,'spreadsheet row '+label).toBeTruthy();return r;};
    const check=(r:any,cols:string[],values:(number|null)[])=>cols.forEach((c,i)=>expect(r[c]??null,f.name+' '+c).toBe(values[i]===null?null:money(values[i]!)));
    if(f.name==='trial-balance')check(row('TOTAL'),['D','E','F','G','H','I'],[data.openingDebit,data.openingCredit,data.movementDebit,data.movementCredit,data.closingDebit,data.closingCredit]);
    if(f.name==='financial-position')check(row('TOTAL'),['E','F','G'],[data.postedDebitCentavos,data.postedCreditCentavos,data.accountingEquationDifferenceCentavos]);
    if(f.name==='income-statement'){for(const a of data.accounts)check(row(a.code),['E','F','G'],[a.movementDebitCentavos,a.movementCreditCentavos,a.sectionAmountCentavos]);check(row('GROSS_MARGIN'),['G'],[data.grossMarginCentavos]);check(row('NET_OPERATING_RESULT'),['G'],[data.netOperatingResultCentavos]);}
    if(f.name==='general-ledger')check(row('CLOSING_BALANCE'),['F','G','H'],[data.periodDebitCentavos,data.periodCreditCentavos,data.closingBalanceCentavos]);
    if(f.name==='aging')check(row('TOTAL'),['H'],[data.totalOutstandingCentavos]);
    if(f.name==='party-statement')check(row('CLOSING_BALANCE'),['E','F','G'],[data.chargesCentavos,data.settledCentavos,data.closingCentavos]);
    if(f.name==='historical-profitability'){expect(Number(row('Total Orders').B)).toBe(data.totalOrderCount);check(row('Complete Original Bills'),['B'],[data.completeOriginalBillCentavos]);check(row('Complete Net Inventory Cost'),['B'],[data.completeNetInventoryCostCentavos]);check(row('Full Period Bill Minus Inventory Cost'),['B'],[data.fullPeriodBillMinusInventoryCostCentavos]);}
   }
   if(format==='csv'){
    const rows=JSON.parse(execFileSync('python3',['-c',"import csv,json,sys; print(json.dumps(list(csv.DictReader(sys.stdin.read().lstrip('\\ufeff').splitlines()))))"],{input:text,encoding:'utf8'}));
    const total=rows.find((r:any)=>Object.values(r).includes(f.name==='general-ledger'?'CLOSING_BALANCE':f.name==='income-statement'?'NET_OPERATING_RESULT':'TOTAL'));expect(total).toBeTruthy();
    const fields=f.name==='trial-balance'?{movement_debit_centavos:data.movementDebit,movement_credit_centavos:data.movementCredit,closing_debit_centavos:data.closingDebit,closing_credit_centavos:data.closingCredit}:f.name==='financial-position'?{posted_debit_centavos:data.postedDebitCentavos,posted_credit_centavos:data.postedCreditCentavos}:f.name==='general-ledger'?{debit_centavos:data.periodDebitCentavos,credit_centavos:data.periodCreditCentavos,running_signed_debit_centavos:data.closingBalanceCentavos}:{section_amount_centavos:data.netOperatingResultCentavos};
    for(const [field,value]of Object.entries(fields))expect(total[field]).toBe(value===null?'':String(value));
   }
   receipts.push({family:f.name,format,status:200,bytes:bytes.length,query:f.query,totalCentavos:expected,denied:403});
  }
 }
 const tb=await get('trial-balance?'+dates);expect(tb.movementDebit).toBeGreaterThan(0);expect(tb.movementDebit).toBe(tb.movementCredit);expect(tb.movementDebit).toBe(Number(db(`SELECT sum(l.debit_centavos) FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id) WHERE j.branch_id='${branch}' AND j.business_date='${day}'`)));
 const prior='from=2000-01-01&through=2000-01-01';expect((await get('trial-balance?'+prior)).movementDebit).toBe(0);const old=await reader.request.get(path+'trial-balance.csv?'+prior);expect(old.status()).toBe(200);expect(await old.text()).toContain('2000-01-01');expect(await old.text()).not.toContain(day);
 expect((await reader.request.get(path+'trial-balance.pdf?from='+day+'&through=2000-01-01')).status()).toBe(400);
 expect((await reader.request.get('/api/v1/qualification/branches/00000000-0000-4000-8000-000000000001/erp/trial-balance.pdf?'+dates)).status()).toBe(403);
 // Real backend denial after a previously admitted report: retain actionable UI error, never download JSON.
 page=await reader.newPage();await page.goto('/#/reports/income');const group=page.getByRole('group',{name:'Export income statement',exact:true});await expect(group).toBeVisible();
 const admin=(await(await owner.request.get('/api/v1/platform/branches/'+branch+'/iam')).json());const member=admin.members.find((m:any)=>m.username==='ci-buyer'),role=admin.roles.find((r:any)=>r.roleId===member.roleId);const roleUrl='/api/v1/platform/branches/'+branch+'/iam/roles/'+role.roleId;
 expect((await owner.request.put(roleUrl,{headers:{'X-CSRF-TOKEN':ownerToken},data:{name:role.name,permissions:role.permissions.filter((p:any)=>p.action!=='journal_read')}})).status()).toBe(204);
 try{await group.getByRole('button',{name:'Download PDF',exact:true}).click();await expect(page.getByRole('alert').filter({hasText:'Report download unavailable. Access denied.'})).toBeVisible();}finally{expect((await owner.request.put(roleUrl,{headers:{'X-CSRF-TOKEN':ownerToken},data:{name:role.name,permissions:role.permissions}})).status()).toBe(204);}
 expect((await anonymous.request.post('/api/v1/auth/revoke-all')).status()).toBe(401);expect((await reader.request.post('/api/v1/auth/revoke-all')).status()).toBe(400);
 await page.setViewportSize({width:390,height:844});await page.goto('/#/account/security');expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();await page.getByRole('button',{name:'Cancel',exact:true}).click();expect((await second.request.get('/api/v1/auth/session')).status()).toBe(200);
 await page.getByRole('button',{name:'Sign out all sessions',exact:true}).click();const revoked=page.waitForResponse(r=>r.url().endsWith('/auth/revoke-all'));await page.getByRole('button',{name:'Confirm all-session sign-out',exact:true}).click();expect((await revoked).status()).toBe(204);await expect(page.getByRole('status').filter({hasText:'All sessions for this account were signed out by the server.'})).toBeVisible();
 expect((await reader.request.get('/api/v1/auth/session')).status()).toBe(401);expect((await second.request.get('/api/v1/auth/session')).status()).toBe(401);expect((await denied.request.get('/api/v1/auth/session')).status()).toBe(200);await page.screenshot({path:info.outputPath('all-sessions-confirmed.png'),fullPage:true});
 await info.attach('report-and-session-receipt',{body:JSON.stringify({branch,day,receipts,postedDebit:tb.movementDebit,postedCredit:tb.movementCredit,twoSessionsRevoked:true,otherActorUnaffected:true},null,2),contentType:'application/json'});
 }finally{await Promise.all(contexts.map(c=>c.close()));}
});
