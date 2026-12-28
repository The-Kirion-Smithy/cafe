import test from 'node:test';
import assert from 'node:assert/strict';
import {build} from 'esbuild';

test('cash policy and recipient commands preserve their source-bound identity',async()=>{
  globalThis.location={protocol:'https:',hostname:'localhost'};
  const result=await build({entryPoints:['src/qualification-api.ts'],bundle:true,format:'esm',platform:'browser',write:false,
    define:{'import.meta.env.MODE':'"test"','import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS':'"1"'}});
  const module=await import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
  const revision='11111111-1111-4111-8111-111111111111',ack='22222222-2222-4222-8222-222222222222';
  for(const action of ['expense-allowance','daily-expense-schedule','opening-float-policy','closing-disposition-policy','merchant-settlement-policy','expense-category-risk','discrepancy-policy','discount-governance','credit-prep-policy','company-policy-default','stock-adjustment-policy','procurement-policy','party-credit-terms']){
    const envelope=module.erp(action,{revisionId:revision});
    assert.equal(envelope.body.command.sourceId,revision,action);
  }
  assert.equal(module.erp('drop-recipient-ack',{ackId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('merchant-settlement-prepare',{batchId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('historical-refund-request',{refundId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('return-recovery',{recoveryId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('credit-prep-authorize',{entitlementId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('direct-purchase',{purchaseId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('overdue-exception-approve',{exceptionId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('standard-accounting-provision',{setupId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('monthly-period-open',{periodId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('monthly-period-close',{closeId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('customer-receipt-print',{jobId:ack}).body.command.sourceId,ack);
  assert.equal(module.erp('kitchen-ticket-print',{jobId:ack}).body.command.sourceId,ack);
  assert.notEqual(module.erp('expense-request',{requestId:ack}).body.command.sourceId,ack);
});
