import test from 'node:test';
import assert from 'node:assert/strict';
import {build} from 'esbuild';

async function loadModule(entry){
  const stubPlugin = {
    name:'stub-mode',
    setup(buildApi){
      buildApi.onResolve({filter:/\.\.?\/.*qualification-mode$/}, args => ({
        path:args.path,
        namespace:'stub-mode',
      }));
      buildApi.onLoad({filter:/.*/, namespace:'stub-mode'}, () => ({
        contents:'export const operational=false; export const operationalBuild=false; export const qualification=true; export const businessEnabled=true;',
        loader:'js',
      }));
    },
  };
  const result = await build({
    entryPoints:[entry],
    bundle:true,
    format:'esm',
    platform:'node',
    plugins:[stubPlugin],
    write:false,
  });
  return import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
}

test('Humanize maps internal enums and separates raw UUIDs into collapsed audit fields', async () => {
  const {humanStatus, humanPosting, shortCode, isUuidLike, splitRecordDetails} = await loadModule('src/ui/Humanize.ts');

  assert.equal(humanStatus('ApprovedShortage'), 'Approved shortage');
  assert.equal(humanStatus('ManualClearing'), 'Electronic / Transfer');
  assert.equal(humanStatus('PendingReview'), 'Awaiting approval');
  assert.equal(humanStatus('Voided'), 'Cancelled');
  assert.equal(humanStatus('Fulfilled'), 'Handed off');
  assert.equal(humanPosting('tender_cash'), 'Cash payment');
  assert.equal(humanPosting('sale_revenue'), 'Sales revenue');
  assert.equal(shortCode('1234abcd-0000-4000-8000-000000000001'), '#1234AB');
  assert.equal(isUuidLike('1234abcd-0000-4000-8000-000000000001'), true);
  assert.equal(isUuidLike('Coffee Shop'), false);

  const split = splitRecordDetails({
    saleId:'11111111-2222-4333-8444-555555555555',
    totalCentavos:12500,
    state:'Fulfilled',
    journalId:'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee',
    businessDate:'2026-12-06',
  });
  assert.equal(split.business.some(x=>x.key==='state'&&x.value==='Handed off'), true);
  assert.equal(split.business.some(x=>x.key==='totalCentavos'&&x.value.includes('125.00')), true);
  assert.equal(split.audit.some(x=>x.key==='saleId'), true);
  assert.equal(split.audit.some(x=>x.key==='journalId'), true);
  assert.equal(split.business.some(x=>x.key==='saleId'||x.key==='journalId'), false);
});

test('Canonical route registry includes settings and unique module hashes', async () => {
  const {PRIMARY_ROUTES, screenMeta, settingsAccessFrom} = await loadModule('src/routes.ts');

  const ids = PRIMARY_ROUTES.map(r=>r.id);
  assert.equal(new Set(ids).size, ids.length, 'Primary route IDs must be unique');
  assert.equal(ids.includes('settings'), true, 'Canonical routes must expose settings');

  const meta = screenMeta('settings', 'receipts');
  assert.match(meta.title, /Receipt/i);
  assert.ok(meta.summary && meta.summary.length > 5);

  assert.equal(settingsAccessFrom(null), false);
  const withErp = {
    features:[{feature:'erp',enabled:true,available:true}],
    permissions:[{feature:'erp',action:'stock_read'}],
  };
  assert.equal(settingsAccessFrom(withErp), true);
  const noAccess = {
    features:[{feature:'sales',enabled:true,available:true}],
    permissions:[{feature:'sales',action:'orders.read'}],
  };
  assert.equal(settingsAccessFrom(noAccess), false);
});
