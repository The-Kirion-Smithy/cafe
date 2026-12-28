import test from 'node:test';
import assert from 'node:assert/strict';
import {build} from 'esbuild';

test('closing guidance follows the active server policy mode', async () => {
  const result = await build({entryPoints:['src/closing-disposition-guidance.ts'],bundle:true,format:'esm',platform:'browser',write:false});
  const {closingDispositionGuidance: guidance} = await import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
  const retained = guidance('RetainedFloat','₱2,000.00');
  assert.match(retained,/count ₱2,000\.00 remaining cash/);
  assert.doesNotMatch(retained,/count zero cash/);
  assert.match(guidance('FullTurnover','₱2,000.00'),/count zero cash/);
  assert.match(guidance('TreasuryDeposit','₱2,000.00'),/deposit reference/);
  assert.match(guidance('NextShiftTransfer','₱2,000.00'),/transfer of counted cash/);
  assert.match(guidance('Unknown','₱2,000.00'),/manager review/);
});
