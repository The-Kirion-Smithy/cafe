import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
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

test('POS and Inventory domain view-model helpers format orders, tenders, and units accurately', async () => {
  const {
    tryParseCents,
    receiptReference,
    formatOrderShortRef,
    isOrderPaid,
    summarizeOrderItems,
    summarizeConfirmedTenders,
  } = await loadModule('src/features/pos-models.ts');
  const {
    unitText,
    alternateUnits,
    formatBatchHeadline,
  } = await loadModule('src/features/inventory-models.ts');

  assert.equal(tryParseCents(' '), null);
  assert.equal(tryParseCents('125.50'), 12550);
  assert.equal(receiptReference({receipt:{sequenceNumber:42}}), 'RCP-000042');
  assert.equal(receiptReference({}), undefined);
  assert.equal(formatOrderShortRef('abcdef12-0000-4000-8000-000000000001'), '#ABCDEF');
  assert.equal(isOrderPaid({totalCentavos:10000, paidCentavos:10000}), true);
  assert.equal(isOrderPaid({totalCentavos:10000, paidCentavos:5000}), false);

  assert.equal(
    summarizeOrderItems({lines:[{quantity:2, description:'Spanish Latte'}, {quantity:1, description:'Croissant'}]}),
    '2× Spanish Latte, 1× Croissant',
  );
  assert.equal(
    summarizeConfirmedTenders([
      {saleId:'s1', state:'Confirmed', kind:'Cash', amountCentavos:10000},
      {saleId:'s1', state:'Confirmed', kind:'ManualClearing', channel:'GCash', amountCentavos:5000},
      {saleId:'s1', state:'Pending', kind:'ManualClearing', channel:'Maya', amountCentavos:5000},
    ], 's1'),
    'Cash ₱100.00 + GCash ₱50.00',
  );

  assert.equal(unitText('g'), 'g');
  assert.equal(unitText(''), 'base unit unavailable');
  assert.deepEqual(alternateUnits('g'), ['kg']);
  assert.equal(
    formatBatchHeadline({kind:'request', lineIds:['a','b']}, 'Roasters Co'),
    'Purchase request · Roasters Co · 2 lines',
  );
});

test('FR-UX-03 eliminates all native window.confirm() calls across web/src', () => {
  const roots = ['src'];
  const matches = [];
  function walk(dir){
    for(const entry of fs.readdirSync(dir, {withFileTypes:true})){
      const full = path.join(dir, entry.name);
      if(entry.isDirectory()) walk(full);
      else if(/\.(ts|tsx)$/.test(entry.name) && !entry.name.includes('qualification')){
        const text = fs.readFileSync(full, 'utf8')
          .replace(/\/\*[\s\S]*?\*\//g, '')
          .replace(/\/\/.*$/gm, '');
        if(/\bwindow\.confirm\s*\(/.test(text)) matches.push(full);
      }
    }
  }
  roots.forEach(walk);
  assert.deepEqual(matches, [], 'No native window.confirm() calls may remain in presentation code');
});
