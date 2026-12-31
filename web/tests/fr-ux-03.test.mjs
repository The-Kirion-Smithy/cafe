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
      else if(/\.(ts|tsx)$/.test(entry.name)){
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

test('G2 role-first landing routes finance-only, cashier, kitchen, buyer, admin, and owner cleanly', async () => {
  const {landingRouteFrom, SUBROUTE_META} = await loadModule('src/routes.ts');

  const mk = (features, permissions) => ({
    features: features.map(f => ({feature: f, enabled: true, available: true})),
    permissions: permissions.map(([feature, action]) => ({feature, action})),
  });

  // Finance / accountant user without sales module must land in Financial Reports (G2)
  assert.equal(landingRouteFrom(mk(['erp'], [['erp', 'finance_read'], ['erp', 'journal_read']])), 'reports');
  // Inventory / buyer user without sales or finance lands in Inventory & purchasing
  assert.equal(landingRouteFrom(mk(['erp'], [['erp', 'stock_read'], ['erp', 'procurement_read']])), 'erp');
  // Cashier lands in Point of Sale
  assert.equal(landingRouteFrom(mk(['sales'], [['sales', 'shift.read'], ['sales', 'confirm-cart']])), 'pos');
  // Barista / Kitchen lands in Kitchen Board
  assert.equal(landingRouteFrom(mk(['sales'], [['sales', 'kitchen.read'], ['sales', 'prepare']])), 'kitchen');
  // Pure IAM admin without sales/erp lands in Admin
  assert.equal(landingRouteFrom(mk(['iam'], [['iam', 'admin']])), 'admin');
  // Owner / branch manager lands in Owner overview
  assert.equal(landingRouteFrom(mk(['sales', 'erp'], [['sales', 'approve-close'], ['erp', 'finance_read']])), 'owner');

  // Consolidated FR-UX-03B canonical subroutes are registered
  for (const key of ['fulfillment/floor', 'fulfillment/popups', 'pos/sell', 'pos/handoff', 'pos/open-orders', 'pos/history', 'pos/shift', 'pos/shift-records', 'pos/exceptions']) {
    assert.ok(SUBROUTE_META[key]?.title, `Missing SUBROUTE_META for ${key}`);
  }
});

test('UX simplification invariants: all routes have guides, 6 role presets exist, and basis-points jargon is eliminated', async () => {
  const {PRIMARY_ROUTES} = await loadModule('src/routes.ts');
  const guideSource = fs.readFileSync('src/ui/GuideDrawer.tsx', 'utf8');
  for (const r of PRIMARY_ROUTES) {
    assert.match(guideSource, new RegExp(`\\b${r.id}\\s*:\\s*\\{`), `GuideDrawer missing screen guide for route ${r.id}`);
  }

  const adminSource = fs.readFileSync('src/admin.tsx', 'utf8');
  for (const preset of ['Cashier', 'Barista / Kitchen', 'Shift Manager', 'Inventory / Buyer', 'Delivery Driver', 'Accountant / Finance']) {
    assert.ok(adminSource.includes(preset), `admin.tsx missing role preset ${preset}`);
  }

  const govSource = fs.readFileSync('src/features/governance-editors.tsx', 'utf8');
  assert.ok(!/basis points/i.test(govSource), 'governance-editors.tsx must display percentages instead of basis points');

  for (const file of ['src/qualification.tsx', 'src/people-documents.tsx']) {
    const src = fs.readFileSync(file, 'utf8');
    assert.ok(!src.includes('Qualification workspace'), `${file} should not surface internal "Qualification workspace" banner`);
  }
});
