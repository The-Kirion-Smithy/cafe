import {test,expect,type BrowserContext} from '../../web/node_modules/@playwright/test';
import {randomUUID} from 'node:crypto';
import {execFileSync} from 'node:child_process';

// Reuses start-qualification.sh + qualification-http.py --seed-browser.
// Never run against operational/staging hosts or an existing non-disposable database.
const base=process.env.CAFE_BROWSER_BASE_URL;
const uid=()=>randomUUID();
function db(sql:string){
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1'||base!=='https://localhost:5443')throw Error('Explicit disposable loopback qualification required');
 return execFileSync('psql',['-X','-qAt','-h','127.0.0.1','-U','cafe','-d','cafe_qualification','-v','ON_ERROR_STOP=1','-c',sql],{env:{...process.env,PGPASSWORD:'synthetic_ci_only'},encoding:'utf8'}).trim();
}
async function login(context:BrowserContext,user:string,password:string){
 const csrf=async()=>{const r=await context.request.get('/api/v1/auth/csrf');expect(r.status()).toBe(200);return (await r.json()).token as string;};
 const r=await context.request.post('/api/v1/auth/login',{headers:{'X-CSRF-TOKEN':await csrf()},data:{username:user,password}});expect(r.status()).toBe(200);
 return await csrf();
}
test('real invoices and receiving: authorization, accounting, tolerances, replay and ledger integrity',async({browser},info)=>{
 test.setTimeout(180000);
 if(base!=='https://localhost:5443'||process.env.CAFE_REQUIRE_BUSINESS!=='1')throw Error('Use the existing synthetic qualification fixture');
 expect(db('SELECT current_database()')).toBe('cafe_qualification');expect(Number(db('SHOW server_version_num'))).toBeGreaterThanOrEqual(170000);
 const contexts:BrowserContext[]=[];
 const create=async()=>{const c=await browser.newContext({baseURL:base,ignoreHTTPSErrors:true,viewport:{width:1366,height:860}});contexts.push(c);return c;};
 try{
  const buyer=await create(),manager=await create(),denied=await create(),anonymous=await create();
  const buyerToken=await login(buyer,'ci-buyer','Synthetic-CI-user-2026!');
  const managerToken=await login(manager,'ci-manager','Synthetic-CI-user-2026!');
  const deniedToken=await login(denied,'ci-cashier','Synthetic-CI-user-2026!');
  const branches=await (await buyer.request.get('/api/v1/platform/branches')).json();expect(branches).toHaveLength(1);expect(branches[0].name).toBe('CI Branch');
  const branch=branches[0].branchId as string;expect(branch).toMatch(/^[a-f0-9-]{36}$/);
  const path='/api/v1/qualification/branches/'+branch+'/erp/';
  const get=async(name:string)=>{const r=await buyer.request.get(path+name);expect(r.status()).toBe(200);return await r.json();};
  const envelope=(command:Record<string,unknown>):{key:string;command:Record<string,unknown>&{sourceId:string}}=>({key:uid(),command:{...command,sourceId:uid()}});
  const post=async(c:BrowserContext,token:string,name:string,body:unknown,status=200)=>{const r=await c.request.post(path+name,{headers:{'X-CSRF-TOKEN':token},data:body});expect(r.status(),name+' response '+await r.text()).toBe(status);return (await r.text())?await r.json():null;};
  const parties=await get('parties'),stock=await get('stock');const supplier=parties.find((r:any)=>r.supplier&&r.active),balance=stock[0];expect(supplier).toBeTruthy();expect(balance).toBeTruthy();
  const day=db("SELECT (now() AT TIME ZONE 'Asia/Manila')::date");const requestId=uid(),orderId=uid(),receiptId=uid();
  await post(buyer,buyerToken,'purchase-request',envelope({requestId,supplierId:supplier.partyId,key:{itemId:balance.itemId,locationId:balance.locationId},quantity:5,approvedCeilingCentavos:5000}));
  await post(manager,managerToken,'approve-purchase',envelope({requestId,expectedVersion:0}));
  await post(buyer,buyerToken,'purchase-order',envelope({orderId,requestId,expectedRequestVersion:1,agreedTotalCentavos:5000}));
  await post(buyer,buyerToken,'receiving-report',envelope({receiptId,orderId,quantity:5,expectedOrderVersion:0,expectedStockVersion:balance.version,businessDate:day}));
  const invoice=()=>envelope({invoiceId:uid(),receiptId,supplierId:supplier.partyId,supplierReference:'C02-'+uid().slice(0,8),amountCentavos:5000,businessDate:day,varianceAccountId:null,exceptionApprovalId:null,reason:'Synthetic exact-cost verification'});
  const financialSnapshot=()=>db(`SELECT json_build_array((SELECT count(*) FROM erp_open_document WHERE branch_id='${branch}'),(SELECT count(*) FROM erp_journal WHERE branch_id='${branch}'),(SELECT count(*) FROM erp_three_way_match WHERE branch_id='${branch}'))`);const financialBefore=financialSnapshot();
  const before=db(`SELECT count(*) FROM erp_three_way_match WHERE branch_id='${branch}' AND receipt_id='${receiptId}'`);expect(before).toBe('0');
  expect((await anonymous.request.post(path+'match-invoice-three-way',{data:invoice()})).status()).toBe(401);
  await post(denied,deniedToken,'match-invoice-three-way',invoice(),403);
  const map=db(`SELECT debit_account_id FROM erp_posting_map WHERE branch_id='${branch}' AND posting_type='ap_invoice'`);expect(map).toMatch(/^[a-f0-9-]{36}$/);
  db(`UPDATE erp_posting_map SET policy_approved=false WHERE branch_id='${branch}' AND posting_type='ap_invoice'`);
  try{expect((await post(buyer,buyerToken,'match-invoice-three-way',invoice(),409)).code).toBe('state_conflict');}
  finally{db(`UPDATE erp_posting_map SET policy_approved=true WHERE branch_id='${branch}' AND posting_type='ap_invoice'`);}
  const oldDate=invoice();oldDate.command.businessDate='2000-01-01';expect((await post(buyer,buyerToken,'match-invoice-three-way',oldDate,409)).code).toBe('state_conflict');
  const period=db(`SELECT period_id FROM erp_period WHERE branch_id='${branch}' AND '${day}'::date BETWEEN start_date AND end_date AND NOT locked`);expect(period).toMatch(/^[a-f0-9-]{36}$/);
  db(`UPDATE erp_period SET locked=true WHERE branch_id='${branch}' AND period_id='${period}'`);
  try{expect((await post(buyer,buyerToken,'match-invoice-three-way',invoice(),409)).code).toBe('state_conflict');}
  finally{db(`UPDATE erp_period SET locked=false WHERE branch_id='${branch}' AND period_id='${period}'`);}
  expect(db(`SELECT count(*) FROM erp_three_way_match WHERE branch_id='${branch}' AND receipt_id='${receiptId}'`)).toBe('0');
  expect(financialSnapshot()).toBe(financialBefore);
  const page=await buyer.newPage();await page.goto('/#/erp/orders');
  await page.getByRole('button',{name:'Match to order & receipt',exact:true}).click();
  await page.getByLabel('Receipt to match',{exact:true}).selectOption(receiptId);
  await page.getByLabel('Invoice reference',{exact:true}).fill('C02-BROWSER-'+receiptId.slice(0,8));
  await page.getByLabel('Invoice total (PHP)',{exact:true}).fill('50.00');
  await page.getByLabel('Invoice business date',{exact:true}).fill(day);
  await page.getByLabel('Matching reason',{exact:true}).fill('Supplier invoice agrees with original receipt and order.');
  await page.screenshot({path:info.outputPath('real-invoice-review.png'),fullPage:true});
  await page.getByRole('button',{name:'Review matched bill',exact:true}).click();
  const response=page.waitForResponse(r=>r.url().endsWith('/erp/match-invoice-three-way')&&r.request().method()==='POST');
  await page.getByRole('button',{name:'Post matched bill',exact:true}).click();
  const saved=await response;expect(saved.status()).toBe(200);const result=await saved.json();expect(result.replayed).toBe(false);expect(result.result.journalId).toMatch(/^[a-f0-9-]{36}$/);
  await expect(page.getByRole('dialog',{name:'Match invoice to order & receipt completed',exact:true})).toBeVisible();
  await page.screenshot({path:info.outputPath('real-invoice-confirmed.png'),fullPage:true});
  const original=saved.request().postDataJSON();
  const replay=await post(buyer,buyerToken,'match-invoice-three-way',original);expect(replay.replayed).toBe(true);expect(replay.result).toEqual(result.result);
  const changed=structuredClone(original);changed.command.reason='Changed replay must be rejected';expect((await post(buyer,buyerToken,'match-invoice-three-way',changed,409)).code).toBe('mutation_conflict');
  expect((await post(buyer,buyerToken,'match-invoice-three-way',invoice(),409)).detail).toMatch(/already invoiced or returned/i);
  await post(buyer,buyerToken,'match-invoice',envelope({invoiceId:uid(),receiptId,supplierId:supplier.partyId,supplierReference:'C02-DUPLICATE',amountCentavos:5000,businessDate:day}),409);
  const invoiceId=original.command.invoiceId,journalId=result.result.journalId;
  expect(db(`SELECT count(*) FROM erp_three_way_match WHERE branch_id='${branch}' AND receipt_id='${receiptId}' AND invoice_id='${invoiceId}' AND variance_centavos=0 AND NOT exceeded_tolerance AND journal_id='${journalId}'`)).toBe('1');
  expect(db(`SELECT count(*) FROM erp_open_document WHERE branch_id='${branch}' AND document_id='${invoiceId}' AND kind='AP' AND principal_centavos=5000 AND outstanding_centavos=5000 AND journal_id='${journalId}' AND party_id='${supplier.partyId}'`)).toBe('1');
  expect(db(`SELECT sum(debit_centavos)||'|'||sum(credit_centavos)||'|'||count(*) FROM erp_journal_line WHERE branch_id='${branch}' AND journal_id='${journalId}'`)).toBe('5000|5000|2');
  expect(db(`SELECT debit_centavos FROM erp_journal_line WHERE branch_id='${branch}' AND journal_id='${journalId}' AND account_id='${map}'`)).toBe('5000');
  expect(db(`SELECT count(*) FROM erp_journal WHERE branch_id='${branch}' AND subject_id='${invoiceId}' AND posting_type='ap_invoice'`)).toBe('1');
  const documents=await get('documents');expect(documents.find((r:any)=>r.documentId===invoiceId)).toMatchObject({kind:'AP',principalCentavos:5000,outstandingCentavos:5000});
  // Next supported slice: actual-cost receiving within server-controlled tolerances.
  const policies=await get('procurement-policies');const prior=policies.find((p:any)=>p.supplierId===supplier.partyId),revisionId=uid();
  const policy=envelope({revisionId,expectedRevisionId:prior?.revisionId??null,supplierId:supplier.partyId,directPurchaseLimitCentavos:0,receivingQtyToleranceBps:0,receivingPriceToleranceBps:1000,threeWayMatchMode:'Strict',invoiceVarianceToleranceCentavos:0,enabled:true,reason:'Synthetic 10 percent receiving tolerance'});policy.command.sourceId=revisionId;
  await post(manager,managerToken,'procurement-policy',policy);
  const nextRequest=uid(),nextOrder=uid();
  await post(buyer,buyerToken,'purchase-request',envelope({requestId:nextRequest,supplierId:supplier.partyId,key:{itemId:balance.itemId,locationId:balance.locationId},quantity:5,approvedCeilingCentavos:5000}));
  await post(manager,managerToken,'approve-purchase',envelope({requestId:nextRequest,expectedVersion:0}));
  await post(buyer,buyerToken,'purchase-order',envelope({orderId:nextOrder,requestId:nextRequest,expectedRequestVersion:1,agreedTotalCentavos:5000}));
  const fresh=(await get('stock')).find((r:any)=>r.itemId===balance.itemId&&r.locationId===balance.locationId);
  const excess=envelope({orderId:nextOrder,receiptId:uid(),actualQuantity:5,actualCostCentavos:10000,expectedOrderVersion:0,expectedStockVersion:fresh.version,businessDate:day,varianceApprovalId:null});
  await post(denied,deniedToken,'receive-order-variance',excess,403);
  expect((await post(buyer,buyerToken,'receive-order-variance',excess,409)).detail).toMatch(/independent approval required/i);
  expect((await get('stock')).find((r:any)=>r.itemId===balance.itemId&&r.locationId===balance.locationId)).toEqual(fresh);
  expect(db(`SELECT count(*) FROM erp_receiving_report WHERE branch_id='${branch}' AND order_id='${nextOrder}'`)).toBe('0');
  const stale=structuredClone(excess);stale.key=uid();stale.command.sourceId=uid();stale.command.actualCostCentavos=5500;stale.command.expectedOrderVersion=99;
  expect((await post(buyer,buyerToken,'receive-order-variance',stale,409)).detail).toMatch(/version conflict/i);
  await page.reload();await page.setViewportSize({width:390,height:844});await page.getByRole('region',{name:'Single-item purchase orders & invoices',exact:true}).getByRole('button',{name:/^3\. Receive/}).click();
  const receiving=page.getByRole('dialog',{name:'3. Receive against purchase order',exact:true});
  await receiving.getByLabel('Purchase order',{exact:true}).selectOption(nextOrder);
  await receiving.getByLabel('Receiving quantity',{exact:true}).fill('5');
  await receiving.getByRole('checkbox',{name:'Record actual delivery quantity and cost',exact:true}).check();
  await expect(receiving.getByRole('button',{name:'Confirm PO receipt',exact:true})).toBeDisabled();
  await receiving.getByLabel('Actual delivery cost (PHP)',{exact:true}).fill('55.00');await receiving.getByLabel('Receiving date',{exact:true}).fill(day);
  expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
  await page.screenshot({path:info.outputPath('real-actual-cost-review-mobile.png'),fullPage:true});
  await receiving.getByRole('button',{name:'Confirm PO receipt',exact:true}).click();
  await expect(page.getByRole('dialog',{name:'Record this purchase order delivery?',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Cancel',exact:true}).click();expect(db(`SELECT count(*) FROM erp_receiving_report WHERE branch_id='${branch}' AND order_id='${nextOrder}'`)).toBe('0');
  await receiving.getByRole('button',{name:'Confirm PO receipt',exact:true}).click();
  const received=page.waitForResponse(r=>r.url().endsWith('/erp/receive-order-variance')&&r.request().method()==='POST');
  await page.getByRole('button',{name:'Record delivery',exact:true}).click();const delivery=await received;expect(delivery.status()).toBe(200);
  const deliveryResult=await delivery.json();expect(deliveryResult.replayed).toBe(false);expect(deliveryResult.result.costCentavos).toBe(5500);
  await expect(page.getByRole('dialog',{name:'Receive documented delivery completed',exact:true})).toBeVisible();
  await page.screenshot({path:info.outputPath('real-actual-cost-receipt.png'),fullPage:true});
  const originalDelivery=delivery.request().postDataJSON();const deliveryReplay=await post(buyer,buyerToken,'receive-order-variance',originalDelivery);expect(deliveryReplay.replayed).toBe(true);expect(deliveryReplay.result).toEqual(deliveryResult.result);
  expect(db(`SELECT total_centavos||'|'||received_centavos||'|'||received_qty FROM erp_purchase_order WHERE branch_id='${branch}' AND order_id='${nextOrder}'`)).toBe('5000|5500|5.000000');
  expect(db(`SELECT count(*) FROM erp_receiving_variance WHERE branch_id='${branch}' AND order_id='${nextOrder}' AND actual_cost_centavos=5500 AND NOT exceeded_tolerance AND approval_id IS NULL`)).toBe('1');
  expect(db(`SELECT sum(debit_centavos)||'|'||sum(credit_centavos) FROM erp_journal_line WHERE branch_id='${branch}' AND journal_id='${deliveryResult.result.journalId}'`)).toBe('5500|5500');
  const stockAfter=(await get('stock')).find((r:any)=>r.itemId===balance.itemId&&r.locationId===balance.locationId);expect(stockAfter.onHand).toBe(fresh.onHand+5);expect(stockAfter.valueCentavos).toBe(fresh.valueCentavos+5500);expect(stockAfter.version).toBe(fresh.version+1);
  await info.attach('backend-receipt',{body:JSON.stringify({branch,requestId,orderId,receiptId,invoiceId,journalId,denied:403,missingMapping:409,outsidePeriod:409,closedPeriod:409,duplicate:409,exactReplay:true,receiving:{orderId:nextOrder,receiptId:originalDelivery.command.receiptId,journalId:deliveryResult.result.journalId,actualCostCentavos:5500,unapprovedExcessStatus:409,exactReplay:true},payable:5000,journalDebit:5000,journalCredit:5000},null,2),contentType:'application/json'});
 }finally{await Promise.all(contexts.map(c=>c.close()));}
});
