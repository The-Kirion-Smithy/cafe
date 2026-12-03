import { test, expect } from '../work/w03-src/web/node_modules/@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import {
  BASE_URL,
  BRANCH_ID,
  MANILA_DATE,
  OWNER_USER,
  OWNER_PASSWORD,
  OPERATOR_PASSWORD,
  EVIDENCE_DIR,
  SESSIONS_DIR,
  ensureDirs,
  queryDbSnapshot,
  querySql,
  attachStaticOperationalBundle,
  openPage,
  loginViaUi,
  selectOptionContaining,
  createRoleViaUi,
  createUserViaUi,
  issueAndPairViaUi,
  postBusinessApi,
  randomUuid,
} from './qa-helpers';

test.describe('CAFE-ERP-R1 Virtual Cafe Batch 3 Extension (VQ19-VQ24)', () => {
  test.beforeAll(() => {
    ensureDirs();
    if (!BRANCH_ID || !OWNER_PASSWORD || !OPERATOR_PASSWORD) {
      throw new Error('Missing CAFE_TEST_* environment variables; run via run-virtual-cafe-qa.sh');
    }
  });

  test('VQ19 [API Cash/Void/DrawerComplete + UI Setup/Approve]: Paid-Order Void Intent/Complete & Drawer CashIn Completion with Stock/Journal Oracles', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);

      // 1. Enable sales, erp, people features and provision Batch 3 roles & users.
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp', 'people']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      await createRoleViaUi(ownerPage, 'B3-Cashier', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
        ['sales', 'confirm'],
        ['sales', 'confirm-cart'],
        ['sales', 'confirm-delivery'],
        ['sales', 'delivery-rates.read'],
        ['sales', 'cash-intent'],
        ['sales', 'cash-complete'],
        ['sales', 'evidence-submit'],
        ['sales', 'void-intent'],
        ['sales', 'void-complete'],
        ['sales', 'drawer-operation-intent'],
        ['sales', 'drawer-operation-complete'],
        ['sales', 'mixed-reversal-intent'],
        ['sales', 'mixed-reversal-complete'],
        ['sales', 'fulfill'],
        ['sales', 'count'],
        ['sales', 'close'],
        ['people', 'attendance.self'],
      ]);
      await createRoleViaUi(ownerPage, 'B3-Kitchen', [
        ['sales', 'kitchen.read'],
        ['sales', 'kitchen-ack'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
      ]);
      await createRoleViaUi(ownerPage, 'B3-Driver', [
        ['sales', 'delivery.read'],
        ['sales', 'delivery-dispatch'],
        ['sales', 'delivery-deliver'],
        ['sales', 'delivery-fail'],
      ]);
      await createRoleViaUi(ownerPage, 'B3-Manager', [
        ['sales', 'close-review'],
        ['sales', 'approve-close'],
        ['sales', 'approve_void'],
        ['sales', 'evidence-resolve'],
        ['sales', 'approve-cash-operation'],
        ['sales', 'delivery.read'],
        ['sales', 'delivery-assign'],
        ['erp', 'approve_finance'],
        ['erp', 'journal_read'],
        ['erp', 'finance_read'],
        ['erp', 'party_read'],
        ['people', 'employee.read'],
        ['people', 'attendance.manage'],
        ['people', 'attendance.approve'],
      ]);
      await createRoleViaUi(ownerPage, 'B3-Buyer', [
        ['erp', 'stock_read'],
        ['erp', 'stock_setup'],
        ['erp', 'party_read'],
        ['erp', 'party_write'],
        ['erp', 'catalog_read'],
        ['erp', 'catalog_write'],
        ['erp', 'execute'],
        ['erp', 'finance_read'],
        ['erp', 'journal_read'],
        ['erp', 'ar_originate'],
        ['erp', 'settle_document'],
      ]);

      await createUserViaUi(ownerPage, 'b3-cashier', 'B3 Cashier', OPERATOR_PASSWORD, 'B3-Cashier');
      await createUserViaUi(ownerPage, 'b3-kitchen', 'B3 Kitchen', OPERATOR_PASSWORD, 'B3-Kitchen');
      await createUserViaUi(ownerPage, 'b3-driver', 'B3 Driver', OPERATOR_PASSWORD, 'B3-Driver');
      await createUserViaUi(ownerPage, 'b3-manager', 'B3 Manager', OPERATOR_PASSWORD, 'B3-Manager');
      await createUserViaUi(ownerPage, 'b3-buyer', 'B3 Buyer', OPERATOR_PASSWORD, 'B3-Buyer');

      // 2. Setup stock & catalog + register in UI.
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByLabel('Location name').fill('B3 Main');
      await ownerPage.getByRole('button', { name: 'Save location' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B3 Main' }).first()).toBeVisible();

      await ownerPage.getByLabel('Item name').fill('Coffee Beans');
      await ownerPage.getByLabel('Base unit').selectOption('each');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Coffee Beans' }).first()).toBeVisible();

      await selectOptionContaining(ownerPage, 'Location', 'B3 Main');
      await selectOptionContaining(ownerPage, 'Inventory item', 'Coffee Beans');
      await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true }).locator('option')).toHaveCount(2);

      await selectOptionContaining(ownerPage, 'Stock balance', 'Coffee Beans');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('20');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('20.00');
      await ownerPage.getByRole('button', { name: 'Receive stock' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('20 available');

      await selectOptionContaining(ownerPage, 'Stock balance', 'Coffee Beans · 20 available');
      await ownerPage.getByLabel('Product description').fill('Americano');
      await ownerPage.getByLabel('Unit price (PHP)').fill('100.00');
      await ownerPage.getByLabel('Stock units per item').fill('1');
      await ownerPage.getByRole('button', { name: 'Save catalog revision' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Americano' })).toBeVisible();

      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await expect(ownerPage.getByRole('heading', { name: 'Register configuration' })).toBeVisible();
      await ownerPage.getByLabel('Register label').fill('B3 Counter 1');
      await expect(ownerPage.getByRole('button', { name: 'Create register' })).toBeEnabled();
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B3 Counter 1' })).toBeVisible({ timeout: 10_000 });

      const cashierPage = await openPage(cashierCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(cashierPage, 'b3-cashier', OPERATOR_PASSWORD);
      await loginViaUi(managerPage, 'b3-manager', OPERATOR_PASSWORD);
      await issueAndPairViaUi(ownerPage, cashierPage, 'B3 Cashier (b3-cashier)', 'B3 Counter 1', 'B3 Tablet');

      await ownerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b3-owner.json') });
      await cashierCtx.storageState({ path: path.join(SESSIONS_DIR, 'b3-cashier.json') });
      await managerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b3-manager.json') });

      // 3. Open shift (₱100.00), confirm Order 1 (₱100.00), settle cash, then execute paid-order void-intent + void-complete.
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      const menu = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = menu.find((m: any) => m.description === 'Americano');
      const s1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const sale1Id = randomUuid();
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s1.shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version },
          saleId: sale1Id,
          variantId: americano.variantId,
          revision: americano.revisionId,
          quantity: 1,
        },
      });

      const s2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o1 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale1Id);
      const ex1Id = randomUuid();
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s2.shiftId, terminalId: s2.terminalId, epoch: s2.epoch, version: s2.version },
          saleId: sale1Id,
          saleVersion: o1.version,
          exchangeId: ex1Id,
          receivedCentavos: 10000,
        },
      });
      const s3 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o1b = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale1Id);
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s3.shiftId, terminalId: s3.terminalId, epoch: s3.epoch, version: s3.version },
          saleId: sale1Id,
          saleVersion: o1b.version,
          exchangeId: ex1Id,
        },
      });

      // Manager approves paid void -> Cashier executes void-intent -> Cashier executes void-complete.
      const s4 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o1c = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale1Id);
      const voidExId = randomUuid();
      const voidAppId = randomUuid();
      const appVoid = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'approve_void', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId: sale1Id, saleVersion: o1c.version, exchangeId: voidExId, approvalId: voidAppId, reason: 'Paid pre-prep refund' },
      });
      expect(appVoid.status).toBe(200);

      const vIntent = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'void-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s4.shiftId, terminalId: s4.terminalId, epoch: s4.epoch, version: s4.version },
          saleId: sale1Id,
          saleVersion: o1c.version,
          exchangeId: voidExId,
          approvalId: voidAppId,
          reason: 'Paid pre-prep refund',
        },
      });
      expect(vIntent.status).toBe(200);

      const s5 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o1d = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale1Id);
      const vComp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'void-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s5.shiftId, terminalId: s5.terminalId, epoch: s5.epoch, version: s5.version },
          saleId: sale1Id,
          saleVersion: o1d.version,
          exchangeId: voidExId,
          approvalId: voidAppId,
          reason: 'Paid pre-prep refund',
        },
      });
      expect(vComp.status).toBe(200);
      expect(vComp.body.result.state).toBe('Voided');

      // 4. Manager approves CashIn ₱50.00 in #/owner UI -> Cashier executes drawer-operation-intent + drawer-operation-complete.
      await managerPage.goto(`${BASE_URL}/#/owner`);
      const drawerRev = managerPage.getByRole('region', { name: 'Independent drawer movement review' });
      await drawerRev.getByLabel('Movement kind').selectOption('CashIn');
      await drawerRev.getByLabel('Movement amount (PHP)').fill('50.00');
      await drawerRev.getByLabel('Movement review reason').fill('Mid-shift change float');
      await drawerRev.getByRole('button', { name: 'Approve movement' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      const approvals = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/approvals`)).json();
      const opApp = approvals.find((a: any) => a.action === 'cash-operation');
      const s6 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const dIntent = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'drawer-operation-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s6.shiftId, terminalId: s6.terminalId, epoch: s6.epoch, version: s6.version },
          operationId: opApp.operationId,
          kind: 'CashIn',
          amountCentavos: 5000,
          approvalId: opApp.approvalId,
          reason: 'Mid-shift change float',
        },
      });
      expect(dIntent.status).toBe(200);

      const s7 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const dComp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'drawer-operation-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s7.shiftId, terminalId: s7.terminalId, epoch: s7.epoch, version: s7.version },
          operationId: opApp.operationId,
        },
      });
      expect(dComp.status).toBe(200);
      expect(dComp.body.result.state).toBe('Applied');

      expect(querySql(`SELECT quantity::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('20.000000');
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND posting_type='drawer_cash_in';`)).toBe('1');
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ20 [Corrected Clearing-First Mixed Settlement + Pure UI ApproveMixedReversal + Order-Scoped Financial Oracles]: GCash ₱80 First -> Cash ₱120 (Receive ₱150 / Change ₱30) -> Full Pre-Prep Mixed Reversal', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 }, storageState: path.join(SESSIONS_DIR, 'b3-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b3-manager.json') });

    try {
      await Promise.all([attachStaticOperationalBundle(cashierCtx), attachStaticOperationalBundle(managerCtx)]);
      const managerPage = await openPage(managerCtx);

      // Baseline drawer cash movements before this order (for exact net-zero delta check after full reversal).
      const menuRes = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`);
      expect(menuRes.status()).toBe(200);
      const menu = await menuRes.json();
      const americano = menu.find((m: any) => m.description === 'Americano');
      expect(americano).toBeTruthy();

      const s1Res = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`);
      expect(s1Res.status()).toBe(200);
      const s1 = await s1Res.json();
      const shiftId = s1.shiftId;
      const netCashBefore = Number(querySql(`SELECT COALESCE(SUM(direction * amount_centavos),0) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}' AND shift_id='${shiftId}';`));

      // 1. Confirm Order 2 (2 x Americano = ₱200.00 = 20000 centavos) via sales/confirm.
      const sale2Id = randomUuid();
      const confirmRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s1.shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version },
          saleId: sale2Id,
          variantId: americano.variantId,
          revision: americano.revisionId,
          quantity: 2,
        },
      });
      expect(confirmRes.status).toBe(200);
      expect(confirmRes.body.replayed).toBe(false);
      expect(querySql(`SELECT reserved::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('2.000000');

      // 2. CLEARING FIRST: Submit ₱80.00 (8000 centavos) GCash manual clearing evidence -> Pending, paid 0, remaining 20000, no ticket/journal/drawer delta.
      const s2Res = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`);
      expect(s2Res.status()).toBe(200);
      const s2 = await s2Res.json();
      const orders2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      const o2a = orders2.find((o: any) => o.saleId === sale2Id);
      expect(o2a).toBeTruthy();

      const clearingTenderId = randomUuid();
      const evSubmit = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'evidence-submit', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s2.shiftId, terminalId: s2.terminalId, epoch: s2.epoch, version: s2.version },
          saleId: sale2Id,
          saleVersion: o2a.version,
          tenderId: clearingTenderId,
          channel: 'GCASH',
          evidenceReference: 'GCASH-MIX-001',
          amountCentavos: 8000,
        },
      });
      expect(evSubmit.status).toBe(200);
      expect(evSubmit.body.result.state).toBe('Pending');
      expect(evSubmit.body.result.paidCentavos).toBe(0);
      expect(evSubmit.body.result.remainingCentavos).toBe(20000);
      expect(evSubmit.body.result.fullyPaid).toBe(false);
      expect(querySql(`SELECT count(*) FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}';`)).toBe('0');
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND subject_id='${sale2Id}';`)).toBe('0');

      // 3. Independent Manager confirms ₱80.00 GCash evidence in pure #/owner UI -> paid 8000, remaining 12000, 1 clearing journal, still no ticket/cash movement.
      await managerPage.goto(`${BASE_URL}/#/owner`);
      const evPanel = managerPage.getByRole('region', { name: 'Independent payment evidence review' });
      await expect(evPanel).toContainText('GCASH-MIX-001');
      await evPanel.getByLabel('Evidence review reason').fill('Confirmed split GCash 80 PHP');
      const [evResolveResp] = await Promise.all([
        managerPage.waitForResponse((r) => r.url().includes('/sales/evidence-resolve') && r.request().method() === 'POST'),
        evPanel.getByRole('button', { name: 'Confirm evidence' }).click(),
      ]);
      expect(evResolveResp.status()).toBe(200);
      const evResolveBody = await evResolveResp.json();
      expect(evResolveBody.result.paidCentavos).toBe(8000);
      expect(evResolveBody.result.remainingCentavos).toBe(12000);
      expect(evResolveBody.result.fullyPaid).toBe(false);
      await expect(evPanel.getByText('No records returned.')).toBeVisible();
      expect(querySql(`SELECT count(*) FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}';`)).toBe('0');
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND subject_id='${sale2Id}';`)).toBe('1');

      // 4. REMAINING CASH SECOND: Submit cash-intent with receivedCentavos=15000 (₱150 tendered -> ₱30 change, ₱120 applied) -> attest cash-complete.
      const s3Res = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`);
      expect(s3Res.status()).toBe(200);
      const s3 = await s3Res.json();
      const o2b = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale2Id);
      const ex2Id = randomUuid();
      const cashIntent = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s3.shiftId, terminalId: s3.terminalId, epoch: s3.epoch, version: s3.version },
          saleId: sale2Id,
          saleVersion: o2b.version,
          exchangeId: ex2Id,
          receivedCentavos: 15000,
        },
      });
      expect(cashIntent.status).toBe(200);
      expect(cashIntent.body.result.exchangeId).toBe(ex2Id);
      expect(cashIntent.body.result.receivedCentavos).toBe(15000);
      expect(cashIntent.body.result.appliedCentavos).toBe(12000);
      expect(cashIntent.body.result.changeCentavos).toBe(3000);
      expect(querySql(`SELECT state FROM sales_exchange WHERE branch_id='${BRANCH_ID}' AND exchange_id='${ex2Id}';`)).toBe('Pending');
      expect(querySql(`SELECT count(*) FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}';`)).toBe('0');

      const s4Res = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`);
      expect(s4Res.status()).toBe(200);
      const s4 = await s4Res.json();
      const o2c = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale2Id);
      const cashComp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s4.shiftId, terminalId: s4.terminalId, epoch: s4.epoch, version: s4.version },
          saleId: sale2Id,
          saleVersion: o2c.version,
          exchangeId: ex2Id,
        },
      });
      expect(cashComp.status).toBe(200);

      // Verify full settlement before reversal: both tenders applied (8000 + 12000 = 20000), 2 original journals, 1 kitchen ticket, +12000 drawer delta.
      const origTenders = JSON.parse(querySql(`SELECT COALESCE(json_agg(row_to_json(t)),'[]'::json)::text FROM (SELECT tender_id, kind, state, applied_centavos, received_centavos FROM sales_tender WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}' ORDER BY applied_centavos) t;`));
      expect(origTenders.length).toBe(2);
      expect(origTenders.map((t: any) => Number(t.applied_centavos)).sort((a: number, b: number) => a - b)).toEqual([8000, 12000]);
      expect(querySql(`SELECT count(*) FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}';`)).toBe('1');
      const netCashAfterPay = Number(querySql(`SELECT COALESCE(SUM(direction * amount_centavos),0) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}' AND shift_id='${shiftId}';`));
      expect(netCashAfterPay - netCashBefore).toBe(12000);

      const origJournals = JSON.parse(querySql(`SELECT COALESCE(json_agg(row_to_json(j)),'[]'::json)::text FROM (SELECT ej.journal_id, ej.posting_type, SUM(ejl.debit_centavos) AS debit_centavos, SUM(ejl.credit_centavos) AS credit_centavos FROM erp_journal ej JOIN erp_journal_line ejl USING(branch_id, journal_id) WHERE ej.branch_id='${BRANCH_ID}' AND ej.subject_id='${sale2Id}' AND ej.reversal_of IS NULL GROUP BY ej.journal_id, ej.posting_type, ej.created_at ORDER BY ej.created_at) j;`));
      expect(origJournals.length).toBe(2);
      const origJournalIds = origJournals.map((j: any) => j.journal_id).sort();
      expect(origJournals.reduce((s: number, j: any) => s + Number(j.debit_centavos), 0)).toBe(20000);
      expect(origJournals.every((j: any) => Number(j.debit_centavos) === Number(j.credit_centavos))).toBe(true);

      // 5. Manager approves full pre-preparation mixed reversal in pure #/owner UI!
      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      const mixedPanel = managerPage.getByRole('region', { name: 'Full pre-preparation reversal review' });
      await selectOptionContaining(managerPage, 'Order eligible for reversal', sale2Id.slice(0, 8));
      await mixedPanel.getByLabel(/Refund reference/).fill('GCASH-REFUND-001');
      await mixedPanel.getByLabel('Full reversal reason').fill('Mixed tender pre-prep reversal QA');
      await mixedPanel.getByRole('checkbox').check();
      const [approveRevResp] = await Promise.all([
        managerPage.waitForResponse((r) => r.url().includes('/erp/approve-mixed-reversal') && r.request().method() === 'POST'),
        mixedPanel.getByRole('button', { name: 'Approve full reversal' }).click(),
      ]);
      expect(approveRevResp.status()).toBe(200);
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 6. Select exact approval matching sale2Id (never mixedApprovals[0]) and execute mixed-reversal-intent + mixed-reversal-complete.
      const mixedApprovalsRes = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/mixed-reversal-approvals`);
      expect(mixedApprovalsRes.status()).toBe(200);
      const mixedApprovals = await mixedApprovalsRes.json();
      const matchedApproval = mixedApprovals.find((a: any) => a.command?.saleId === sale2Id);
      expect(matchedApproval).toBeTruthy();
      const revCmd = matchedApproval.command;
      expect(revCmd.lines.length).toBe(2);
      expect(revCmd.lines.map((l: any) => Number(l.amountCentavos)).sort((a: number, b: number) => a - b)).toEqual([8000, 12000]);

      const s5 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const mIntent = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'mixed-reversal-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s5.shiftId, terminalId: s5.terminalId, epoch: s5.epoch, version: s5.version },
          reversal: revCmd,
        },
      });
      expect(mIntent.status).toBe(200);
      expect(mIntent.body.result.state).toBe('Pending');

      const s6 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const compSource = randomUuid();
      const compKey = randomUuid();
      const compPayload = {
        request: { sourceId: compSource, key: compKey },
        command: {
          custody: { shiftId: s6.shiftId, terminalId: s6.terminalId, epoch: s6.epoch, version: s6.version },
          reversal: revCmd,
        },
      };
      const mComp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'mixed-reversal-complete', compPayload);
      expect(mComp.status).toBe(200);
      expect(mComp.body.replayed).toBe(false);
      expect(mComp.body.result.state).toBe('Applied');
      expect(mComp.body.result.cashCentavos).toBe(12000);
      expect(mComp.body.result.clearingCentavos).toBe(8000);

      // 7. Exact order-scoped reversal, drawer delta, journal lineage, and stock reservation release oracles.
      expect(querySql(`SELECT state FROM sales_order WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale2Id}';`)).toBe('Voided');
      expect(querySql(`SELECT quantity::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('20.000000');
      expect(querySql(`SELECT reserved::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('0.000000');

      const revJournals = JSON.parse(querySql(`SELECT COALESCE(json_agg(row_to_json(j)),'[]'::json)::text FROM (SELECT ej.journal_id, ej.posting_type, ej.reversal_of, SUM(ejl.debit_centavos) AS debit_centavos, SUM(ejl.credit_centavos) AS credit_centavos FROM erp_journal ej JOIN erp_journal_line ejl USING(branch_id, journal_id) WHERE ej.branch_id='${BRANCH_ID}' AND ej.subject_id='${sale2Id}' AND ej.reversal_of IS NOT NULL GROUP BY ej.journal_id, ej.posting_type, ej.reversal_of, ej.created_at ORDER BY ej.created_at) j;`));
      expect(revJournals.length).toBe(2);
      expect(revJournals.map((j: any) => j.reversal_of).sort()).toEqual(origJournalIds);
      expect(revJournals.reduce((s: number, j: any) => s + Number(j.debit_centavos), 0)).toBe(20000);
      expect(revJournals.every((j: any) => Number(j.debit_centavos) === Number(j.credit_centavos))).toBe(true);

      const netCashAfterRev = Number(querySql(`SELECT COALESCE(SUM(direction * amount_centavos),0) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}' AND shift_id='${shiftId}';`));
      expect(netCashAfterRev - netCashBefore).toBe(0);

      // 8. Exact idempotent replay of mixed-reversal-complete -> same receipt, zero additional financial/drawer delta.
      const mCompReplay = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'mixed-reversal-complete', compPayload);
      expect(mCompReplay.status).toBe(200);
      expect(mCompReplay.body.replayed).toBe(true);
      expect(mCompReplay.body.result.approvalId).toBe(mComp.body.result.approvalId);
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND subject_id='${sale2Id}' AND reversal_of IS NOT NULL;`)).toBe('2');
      const netCashAfterReplay = Number(querySql(`SELECT COALESCE(SUM(direction * amount_centavos),0) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}' AND shift_id='${shiftId}';`));
      expect(netCashAfterReplay - netCashBefore).toBe(0);

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq20-mixed-settlement-reversal-oracle.json'),
        JSON.stringify({
          saleId: sale2Id,
          shiftId,
          clearingTenderId,
          cashExchangeId: ex2Id,
          approvalId: mComp.body.result.approvalId,
          originalTenders: origTenders,
          originalJournals: origJournals,
          reversalJournals: revJournals,
          netCashBefore,
          netCashAfterPay,
          netCashAfterRev,
          netCashAfterReplay,
          replayConfirmed: mCompReplay.body.replayed,
        }, null, 2),
        'utf-8',
      );
    } finally {
      await Promise.all([cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ21 [Successful Delivery Completion + Shift Close]: Publish Rate, Confirm Delivery, Kitchen Ready, Assign, Dispatch, Deliver & Close', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, storageState: path.join(SESSIONS_DIR, 'b3-owner.json') });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 }, storageState: path.join(SESSIONS_DIR, 'b3-cashier.json') });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b3-manager.json') });
    const driverCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(kitchenCtx),
        attachStaticOperationalBundle(managerCtx),
        attachStaticOperationalBundle(driverCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      const cashierPage = await openPage(cashierCtx);
      const kitchenPage = await openPage(kitchenCtx);
      const managerPage = await openPage(managerCtx);
      const driverPage = await openPage(driverCtx);

      await loginViaUi(kitchenPage, 'b3-kitchen', OPERATOR_PASSWORD);
      await loginViaUi(driverPage, 'b3-driver', OPERATOR_PASSWORD);

      await ownerPage.goto(`${BASE_URL}/#/fulfillment`);
      await ownerPage.getByLabel('Delivery rate name').fill('Standard Delivery');
      await ownerPage.getByLabel('Delivery fee (PHP)').fill('25.00');
      await ownerPage.getByRole('button', { name: 'Publish delivery rate' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Standard Delivery' })).toBeVisible();

      const rates = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/delivery-rates`)).json();
      const rate = rates.find((r: any) => r.description === 'Standard Delivery');
      const menu = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = menu.find((m: any) => m.description === 'Americano');
      const s1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const sale3Id = randomUuid();

      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-delivery', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s1.shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version },
          saleId: sale3Id,
          lines: [{ variantId: americano.variantId, revision: americano.revisionId, quantity: 1 }],
          rateRevisionId: rate.revisionId,
          recipient: 'B3 Delivery Customer',
          contact: '09180001111',
          address: '456 Roast Blvd',
        },
      });

      const s2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o3 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale3Id);
      const ex3Id = randomUuid();
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s2.shiftId, terminalId: s2.terminalId, epoch: s2.epoch, version: s2.version },
          saleId: sale3Id,
          saleVersion: o3.version,
          exchangeId: ex3Id,
          receivedCentavos: 12500,
        },
      });
      const s3 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o3b = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === sale3Id);
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s3.shiftId, terminalId: s3.terminalId, epoch: s3.epoch, version: s3.version },
          saleId: sale3Id,
          saleVersion: o3b.version,
          exchangeId: ex3Id,
        },
      });

      await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
      const kCard = kitchenPage.locator('article.station', { hasText: 'Americano × 1' }).first();
      await kCard.getByRole('button', { name: 'Accept ticket' }).click();
      await kCard.getByRole('button', { name: 'Start preparation' }).click();
      await kCard.getByRole('button', { name: 'Mark ready' }).click();
      await expect(kCard.locator('.pill', { hasText: 'Ready' })).toBeVisible();

      await managerPage.goto(`${BASE_URL}/#/fulfillment`);
      await selectOptionContaining(managerPage, 'Delivery assignee', 'B3 Driver (b3-driver)');
      await managerPage.getByLabel('Delivery action reason').fill('Assign Standard Delivery');
      await managerPage.getByRole('button', { name: 'Assign delivery' }).first().click();
      await managerPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(managerPage.getByText('Assigned · Order Ready')).toBeVisible();

      await driverPage.goto(`${BASE_URL}/#/fulfillment`);
      await driverPage.getByLabel('Delivery action reason').fill('Out for delivery');
      await driverPage.getByRole('button', { name: 'Dispatch order' }).click();
      await driverPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(driverPage.getByText('Dispatched · Order Ready')).toBeVisible();

      const delivRow = (await (await driverCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === sale3Id);
      const delivRes = await postBusinessApi(driverCtx, BRANCH_ID, 'sales', 'delivery-deliver', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId: sale3Id, version: delivRow.version, saleVersion: delivRow.saleVersion, reason: 'Delivered cleanly' },
      });
      expect(delivRes.status).toBe(200);
      expect(querySql(`SELECT state FROM sales_delivery WHERE branch_id='${BRANCH_ID}' AND sale_id='${sale3Id}';`)).toBe('Delivered');

      // Close shift: expected = ₱100 float + ₱50 CashIn + ₱125 delivery = ₱275.00
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Actual counted cash (PHP)').fill('275.00');
      await cashierPage.getByRole('button', { name: 'Submit blind count' }).click();
      await expect(cashierPage.getByText('Count submitted.')).toBeVisible();
      await cashierPage.getByLabel('Close reason').fill('Exact close after delivery & void tests');
      await cashierPage.getByRole('button', { name: 'Close drawer' }).click();
      await expect(cashierPage.getByText('No current shift (server confirmed).')).toBeVisible();
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), kitchenCtx.close(), managerCtx.close(), driverCtx.close()]);
    }
  });

  test('VQ22 [Pure UI AR Lifecycle Under Authorized Synthetic Credit Policy]: Request, Approve, Originate, Allocate, Limit Refusal, Trial Balance & Party Statement', async ({ browser }) => {
    const buyerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b3-manager.json') });

    try {
      await Promise.all([attachStaticOperationalBundle(buyerCtx), attachStaticOperationalBundle(managerCtx)]);
      const buyerPage = await openPage(buyerCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(buyerPage, 'b3-buyer', OPERATOR_PASSWORD);

      // Seed explicitly authorized synthetic credit policy (limit ₱500.00 = 50000 centavos) for Batch 3 AR testing.
      const ownerId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='${OWNER_USER}';`);
      querySql(`INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES('${BRANCH_ID}',true,50000,1,'QA-SYNTH-AR-POLICY-1','${ownerId}',now());`);

      // 1. Create AR Customer in #/erp UI.
      await buyerPage.goto(`${BASE_URL}/#/erp`);
      await buyerPage.getByLabel('Party name').fill('AR Cafe Client');
      await buyerPage.getByRole('checkbox', { name: 'Supplier' }).uncheck();
      await buyerPage.getByRole('checkbox', { name: 'Customer' }).check();
      await buyerPage.getByRole('button', { name: 'Save party' }).click();
      await expect(buyerPage.locator('td', { hasText: 'AR Cafe Client' })).toBeVisible();

      // 2. Request -> Approve -> Originate ₱300.00 receivable in pure #/erp UI.
      await selectOptionContaining(buyerPage, 'AR customer', 'AR Cafe Client');
      await buyerPage.getByLabel('AR document reference').fill('AR-INV-001');
      await buyerPage.getByLabel('AR amount (PHP)').fill('300.00');
      await buyerPage.getByLabel('AR business date').fill(MANILA_DATE);
      await buyerPage.getByLabel('AR reason').fill('Approved corporate coffee tab');
      await buyerPage.getByRole('button', { name: 'Request receivable approval' }).click();
      await expect(buyerPage.locator('td', { hasText: 'AR-INV-001' }).first()).toBeVisible();

      await managerPage.goto(`${BASE_URL}/#/owner`);
      const qPanel = managerPage.getByRole('region', { name: 'Independent credit approval queue' });
      await expect(qPanel).toContainText('AR-INV-001');
      await qPanel.getByRole('button', { name: 'Approve receivable' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await buyerPage.getByRole('button', { name: 'Originate approved receivable' }).first().click();
      await expect(buyerPage.getByRole('region', { name: 'Receivable invoices' })).toContainText('AR-INV-001');

      // 3. Record ₱120.00 AR collection in #/erp UI (outstanding becomes ₱180.00 = 18000 centavos).
      await selectOptionContaining(buyerPage, 'AR open document', 'AR Cafe Client · ₱300.00');
      await buyerPage.getByLabel('AR collection amount (PHP)').fill('120.00');
      await buyerPage.getByLabel('Actual AR paid date').fill(MANILA_DATE);
      await buyerPage.getByRole('button', { name: 'Record AR allocation' }).click();
      await expect(buyerPage.getByRole('region', { name: 'Receivable invoices' })).toContainText('₱180.00');

      // 4. Verify credit limit refusal (₱180 outstanding + ₱400 request = ₱580 > ₱500 limit -> 409).
      const customers = await (await buyerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/parties`)).json();
      const arCust = customers.find((p: any) => p.name === 'AR Cafe Client');
      const overLimit = await postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'request-receivable', {
        sourceId: randomUuid(),
        command: {
          sourceId: randomUuid(),
          documentId: randomUuid(),
          customerId: arCust.partyId,
          reference: 'AR-INV-OVERLIMIT',
          amountCentavos: 40000,
          expectedPolicyVersion: 1,
          approvalId: randomUuid(),
          reason: 'Over policy limit test',
          businessDate: MANILA_DATE,
        },
      });
      expect([400, 409]).toContain(overLimit.status);

      // 5. Run Authoritative Trial Balance & Party Statement in #/reports UI.
      await buyerPage.goto(`${BASE_URL}/#/reports`);
      await buyerPage.getByLabel('Report period from').fill(MANILA_DATE);
      await buyerPage.getByLabel('Report period through').fill(MANILA_DATE);
      await selectOptionContaining(buyerPage, 'Statement party', 'AR Cafe Client');
      await buyerPage.getByRole('button', { name: 'Run authoritative reports' }).click();
      await expect(buyerPage.getByText('Server period totals balanced')).toBeVisible();
      await expect(buyerPage.getByTestId('party-statement-summary')).toContainText('₱180.00');
    } finally {
      await Promise.all([buyerCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ23 [Authorization Boundary Matrix]: Attendance & Correction Negative Permissions + Manager Rejection', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b3-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b3-manager.json') });
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b3-owner.json') });

    try {
      // 1. Cashier (attendance.self only) MUST receive 403 on all employee/roster/manage/approve/incident routes.
      for (const pathSeg of ['employees', 'rosters', 'attendance', 'corrections', 'incidents']) {
        const res = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/people/${pathSeg}`);
        expect(res.status(), `GET /people/${pathSeg} should be 403 for attendance.self only`).toBe(403);
      }

      const cashierActorId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b3-cashier';`);
      const selfEmp = await postBusinessApi(cashierCtx, BRANCH_ID, 'people', 'employee-save', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { employeeId: randomUuid(), actorId: cashierActorId, employeeCode: 'EMP-B3', displayName: 'B3 Cashier', active: true, expectedVersion: null },
      });
      expect(selfEmp.status).toBe(403);

      // 2. Owner registers b3-cashier as employee -> b3-cashier clocks in/out & requests correction -> b3-manager reads attendance & corrections and REJECTS correction.
      const empRes = await postBusinessApi(ownerCtx, BRANCH_ID, 'people', 'employee-save', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { employeeId: randomUuid(), actorId: cashierActorId, employeeCode: 'EMP-B3', displayName: 'B3 Cashier', active: true, expectedVersion: null },
      });
      expect(empRes.status).toBe(200);

      const attId = randomUuid();
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'people', 'clock-in', { sourceId: randomUuid(), key: randomUuid(), command: { attendanceId: attId } })).status).toBe(200);
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'people', 'clock-out', { sourceId: randomUuid(), key: randomUuid(), command: { attendanceId: attId } })).status).toBe(200);

      const corrId = randomUuid();
      const twoHrsAgo = new Date(Date.now() - 120 * 60_000).toISOString();
      const oneHrAgo = new Date(Date.now() - 60 * 60_000).toISOString();
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'people', 'correction-request', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { correctionId: corrId, attendanceId: attId, proposedIn: twoHrsAgo, proposedOut: oneHrAgo, reason: 'Unverified punch' },
      })).status).toBe(200);

      expect((await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/people/attendance`)).status()).toBe(200);
      expect((await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/people/corrections`)).status()).toBe(200);

      const rejectRes = await postBusinessApi(managerCtx, BRANCH_ID, 'people', 'correction-decide', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { correctionId: corrId, approved: false, reason: 'Rejected unverified correction' },
      });
      expect(rejectRes.status).toBe(200);
    } finally {
      await Promise.all([cashierCtx.close(), managerCtx.close(), ownerCtx.close()]);
    }
  });

  test('VQ24 [DEF-STAGE-ROLE-01 — SalesRecoveryV2 Staging Privilege Probe]: Verify delivery-custody-review & drawer-recovery-intent Under Nonowner Runtime', async ({ browser }) => {
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b3-manager.json') });

    try {
      const deliv = (await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json())[0];
      const reviewRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'delivery-custody-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          reviewId: randomUuid(),
          saleId: deliv.saleId,
          deliveryVersion: deliv.version,
          saleVersion: deliv.saleVersion,
          originalAssigneeId: deliv.assigneeId,
          observation: 'ReturnedOriginalSuitable',
          evidenceReference: 'RECOVERY-V2-001',
          reason: 'Probe SalesRecoveryV2 privilege gate',
        },
      });

      const drawerIntentRes = await managerCtx.request.get(
        `${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/drawer-recovery-intent/${randomUuid()}/${randomUuid()}?expectedVersion=0`,
      );

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq24-recovery-v2-probe.json'),
        JSON.stringify({
          deliveryCustodyReviewStatus: reviewRes.status,
          drawerRecoveryIntentStatus: drawerIntentRes.status(),
          note: 'CAFE_SALES_RECOVERY_V2 is qualification-only and excluded from CafeOperationalStaging in Cafe.Api.csproj; routes return 404 in OperationalStaging.',
        }, null, 2),
        'utf-8',
      );

      expect(reviewRes.status).toBe(404);
      expect(drawerIntentRes.status()).toBe(404);
    } finally {
      await managerCtx.close();
    }
  });
});
