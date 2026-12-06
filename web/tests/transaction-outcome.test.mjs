import test from 'node:test';
import assert from 'node:assert/strict';
import {build} from 'esbuild';

async function loadOutcomeModule(){
  const stubPlugin = {
    name:'stub-ui',
    setup(buildApi){
      buildApi.onResolve({filter:/^(react|react\/jsx-runtime|\.\.?\/.*Dialog|\.\.?\/.*qualification-mode)$/}, args => ({
        path:args.path,
        namespace:args.path.includes('qualification-mode')?'stub-mode':'stub-ui',
      }));
      buildApi.onLoad({filter:/.*/, namespace:'stub-ui'}, () => ({
        contents:'export const jsx=()=>{}; export const jsxs=()=>{}; export const Dialog=()=>null; export default {};',
        loader:'js',
      }));
      buildApi.onLoad({filter:/.*/, namespace:'stub-mode'}, () => ({
        contents:'export const operational=true; export const operationalBuild=true; export const qualification=false; export const businessEnabled=true;',
        loader:'js',
      }));
    },
  };
  const result = await build({
    entryPoints:['src/ui/TransactionOutcome.tsx'],
    bundle:true,
    format:'esm',
    platform:'browser',
    jsx:'automatic',
    plugins:[stubPlugin],
    write:false,
  });
  return import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
}

const UUID_RE=/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

test('translateFailure translates raw ERP resource errors into onboarding/accounting guidance', async () => {
  const {translateFailure} = await loadOutcomeModule();
  const res = translateFailure('Missing or ambiguous ERP resource');
  assert.match(res.headline, /Prerequisite setup required/i);
  assert.match(res.guidance, /bookkeeping/i);
  assert.match(res.guidance, /open accounting month/i);
  assert.equal(res.technical, 'Missing or ambiguous ERP resource');

  const conflict = translateFailure('ERP version or state conflict');
  assert.match(conflict.headline, /Record changed/i);
  assert.match(conflict.guidance, /inputs have been preserved/i);

  const lost = translateFailure('Connection lost — outcome uncertain');
  assert.match(lost.headline, /outcome uncertain/i);
  assert.match(lost.guidance, /Recheck exact request/i);
});

test('formatTransactionOutcome returns plain-language confirmations with no raw JSON or full UUIDs in message text', async () => {
  const {formatTransactionOutcome, describeOperation} = await loadOutcomeModule();

  assert.equal(describeOperation({module:'erp',path:'receive',method:'POST',body:{}}), 'Receive stock');
  assert.equal(describeOperation({module:'erp',path:'standard-accounting-provision',method:'POST',body:{}}), 'Initialize café bookkeeping');

  const receiveOutcome = formatTransactionOutcome(
    {
      module:'erp',
      path:'receive',
      method:'POST',
      body:{command:{quantity:10,costCentavos:125000}},
    },
    {
      result:{
        movementId:'11111111-2222-4333-8444-555555555555',
        journalId:'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee',
      },
      replayed:false,
    }
  );
  assert.equal(receiveOutcome.title, 'Stock received successfully');
  assert.match(receiveOutcome.message, /10 units/);
  assert.doesNotMatch(receiveOutcome.message, /"movementId"|journalId|Saved to server/i);
  assert.doesNotMatch(receiveOutcome.message, UUID_RE);
  assert.doesNotMatch(receiveOutcome.title, UUID_RE);
  assert.match(receiveOutcome.auditRef ?? '', /Journal AAAAAAAA/);

  const monthOutcome = formatTransactionOutcome(
    {module:'erp',path:'monthly-period-open',method:'POST',body:{command:{year:2026,month:12}}},
    {result:{periodId:'22222222-2222-4333-8444-555555555555'},replayed:true}
  );
  assert.match(monthOutcome.title, /December 2026/);
  assert.match(monthOutcome.message, /already recorded earlier/i);
  assert.doesNotMatch(monthOutcome.message, UUID_RE);

  const acctOutcome = formatTransactionOutcome(
    {module:'erp',path:'standard-accounting-provision',method:'POST',body:{command:{}}},
    {result:{activeAccountCount:24,approvedPostingMapCount:18},replayed:false}
  );
  assert.equal(acctOutcome.title, 'Café bookkeeping initialized');
  assert.match(acctOutcome.message, /24 accounts, 18 posting rules/);

  const cashIntent = formatTransactionOutcome(
    {module:'sales',path:'cash-intent',method:'POST',body:{}},
    {result:{receivedCentavos:10000,changeCentavos:0,appliedCentavos:10000},replayed:false}
  );
  assert.equal(cashIntent.title, 'Cash exchange started');
  assert.match(cashIntent.message, /Confirm cash received/);

  const cashDone = formatTransactionOutcome(
    {module:'sales',path:'cash-complete',method:'POST',body:{}},
    {result:{state:'Confirmed',journalId:'11111111-2222-4333-8444-555555555555'},replayed:false}
  );
  assert.equal(cashDone.title, 'Payment completed');
  assert.doesNotMatch(cashDone.message, UUID_RE);

  const elecFull = formatTransactionOutcome(
    {module:'sales',path:'electronic-confirm',method:'POST',body:{}},
    {result:{state:'Confirmed',fullyPaid:true,remainingCentavos:0},replayed:false}
  );
  assert.equal(elecFull.title, 'Payment completed');
  assert.doesNotMatch(elecFull.message, UUID_RE);

  const elecPartial = formatTransactionOutcome(
    {module:'sales',path:'electronic-confirm',method:'POST',body:{}},
    {result:{state:'Confirmed',fullyPaid:false,remainingCentavos:7000},replayed:false}
  );
  assert.equal(elecPartial.title, 'Electronic tender recorded');
  assert.match(elecPartial.message, /70\.00/);

  const voided = formatTransactionOutcome(
    {module:'sales',path:'void-unpaid',method:'POST',body:{}},
    {result:{state:'Voided'},replayed:false}
  );
  assert.equal(voided.title, 'Order cancelled');
});

test('Cashier role preset matches real IamPolicy payment grants (cash-intent, cash-complete, electronic-confirm, void-unpaid, fulfill) without manager approvals', async () => {
  const fs = await import('node:fs/promises');
  const adminSrc = await fs.readFile('src/admin.tsx', 'utf8');
  assert.match(adminSrc, /CASHIER_SALES_ACTIONS.*cash-intent.*cash-complete.*electronic-confirm.*fulfill.*void-unpaid/);
  const cashierLine = adminSrc.split(/\r?\n/).find(l => l.includes('CASHIER_SALES_ACTIONS=')) ?? '';
  assert.doesNotMatch(cashierLine, /evidence-resolve|approve_void|approve-close/);
  assert.doesNotMatch(adminSrc, /cash-exchange|tender-record/);
});
