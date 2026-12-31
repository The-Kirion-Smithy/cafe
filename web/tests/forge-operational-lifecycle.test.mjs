import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import {build} from 'esbuild';

async function loadPosLifecycle(){
  const result = await build({
    entryPoints:['src/features/pos-lifecycle.ts'],
    bundle:true,
    format:'esm',
    platform:'node',
    write:false,
  });
  return import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
}

test('Vendored @forge/operational-lifecycle matches exact SHA-256 provenance from 967f80736c4bdb0f6ac9b40c80fac667c9f3a77f', () => {
  const vendorRoot = path.resolve(process.cwd(), '..', 'vendor', 'forge-operational-lifecycle');
  const prov = JSON.parse(fs.readFileSync(path.join(vendorRoot, 'PROVENANCE.json'), 'utf8'));
  assert.equal(prov.sourceCommitSha, '967f80736c4bdb0f6ac9b40c80fac667c9f3a77f');
  assert.equal(prov.unmodified, true);
  for (const f of prov.files) {
    const buf = fs.readFileSync(path.join(vendorRoot, f.vendoredPath));
    const sha = crypto.createHash('sha256').update(buf).digest('hex');
    assert.equal(sha, f.sha256, `Hash mismatch for ${f.vendoredPath}`);
  }
});

test('pos-lifecycle consumes @forge/operational-lifecycle across all states and enforces blind barrier fail-closed', async () => {
  const mod = await loadPosLifecycle();
  const {
    buildFallbackLifecycleSnapshot,
    deriveCounterViewModel,
    assertBlindBarrierRespected,
    resolveCloseWorkflowStep,
    canPerformAction,
    getBlockedOperationReason,
  } = mod;

  // 1. CLOSED locks counter and guides to OPEN_SHIFT
  const closed = buildFallbackLifecycleSnapshot(null, true, true, true);
  const closedVm = deriveCounterViewModel(closed);
  assert.equal(closedVm.isOperationalUnlocked, false);
  assert.equal(closedVm.lockBannerTitle, 'Register Closed');
  assert.equal(closedVm.showExpectedCash, false);
  assert.equal(canPerformAction(closed, 'OPEN_SHIFT'), true);
  assert.match(getBlockedOperationReason(closed, 'CREATE_ORDER') ?? '', /locked/i);

  // 2. ACTIVE unlocks counter and hides expected cash
  const active = buildFallbackLifecycleSnapshot({state:'Open', version:1}, true, true, true);
  const activeVm = deriveCounterViewModel(active);
  assert.equal(activeVm.isOperationalUnlocked, true);
  assert.equal(activeVm.showExpectedCash, false);
  assert.equal(assertBlindBarrierRespected(active).ok, true);
  assert.equal(getBlockedOperationReason(active, 'CREATE_ORDER'), null);

  // 3. PAUSED locks counter
  const paused = buildFallbackLifecycleSnapshot({state:'Paused', version:2, pauseReason:'Lunch break'}, true, true, true);
  const pausedVm = deriveCounterViewModel(paused);
  assert.equal(pausedVm.isOperationalUnlocked, false);
  assert.equal(pausedVm.lockBannerTitle, 'Shift Paused');
  assert.equal(canPerformAction(paused, 'RESUME_SHIFT'), true);

  // 4. CLOSING_BLIND_COUNT locks counter and enforces blind barrier
  const blind = buildFallbackLifecycleSnapshot({state:'ClosingBlindCount', version:3, closeReason:'End of shift'}, true, true, true);
  assert.equal(resolveCloseWorkflowStep(blind), 'BLIND_COUNT');
  assert.equal(deriveCounterViewModel(blind).showExpectedCash, false);
  assert.equal(assertBlindBarrierRespected(blind).ok, true);

  // Leaked expectedCashCentavos during blind count MUST fail blind barrier check
  const leaked = {
    ...blind,
    data: {...blind.data, expectedCashCentavos: 25000},
  };
  const leakedCheck = assertBlindBarrierRespected(leaked);
  assert.equal(leakedCheck.ok, false);
  assert.ok(leakedCheck.violations.includes('EXPECTED_CASH_LEAKED_DURING_REDACTED_STATE'));

  // 5. CLOSING_RECONCILIATION reveals expected cash while counter remains locked
  const recon = {
    ...buildFallbackLifecycleSnapshot({state:'Counted', version:4}, true, true, true),
    data: {
      ...buildFallbackLifecycleSnapshot({state:'Counted', version:4}, true, true, true).data,
      countedCashCentavos: 24500,
      expectedCashCentavos: 25000,
      cashVarianceCentavos: -500,
      requiresVarianceAuthorization: true,
    },
  };
  const reconVm = deriveCounterViewModel(recon);
  assert.equal(reconVm.isOperationalUnlocked, false);
  assert.equal(reconVm.showExpectedCash, true);
  assert.equal(resolveCloseWorkflowStep(recon), 'RECONCILIATION');

  // 6. CLOSING_AUTHORIZATION awaits supervisor approval while counter remains locked
  const auth = {
    ...buildFallbackLifecycleSnapshot({state:'ClosingAuthorization', version:5}, true, true, true),
    data: {
      ...recon.data,
      version: 5,
    },
  };
  const authVm = deriveCounterViewModel(auth);
  assert.equal(authVm.isOperationalUnlocked, false);
  assert.equal(authVm.showExpectedCash, true);
  assert.equal(resolveCloseWorkflowStep(auth), 'AUTHORIZATION');
});
