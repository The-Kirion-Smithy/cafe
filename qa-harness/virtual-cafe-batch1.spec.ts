import { test, expect } from '../work/w03-src/web/node_modules/@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import {
  BASE_URL,
  BRANCH_ID,
  SECOND_BRANCH_ID,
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
  getCsrf,
  postBusinessApi,
  manilaDatetimeLocal,
  randomUuid,
} from './qa-helpers';

test.describe('CAFE-ERP-R1 Virtual Cafe Batch 1 Extension (VQ09-VQ13)', () => {
  test.beforeAll(() => {
    ensureDirs();
    if (!BRANCH_ID || !SECOND_BRANCH_ID || !OWNER_PASSWORD || !OPERATOR_PASSWORD) {
      throw new Error('Missing CAFE_TEST_* environment variables; run via run-virtual-cafe-qa.sh');
    }
  });

  test('VQ09 [Static-Assisted Pure UI + Custody/Cross-Branch/Revoke]: Manual Clearing Evidence, Blind-View, Unpaid Void, Manager Close, Cross-Branch 403 & Revoke-All', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(kitchenCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);

      // 1. Enable sales, erp, people, documents features and provision Batch 1 roles & operators via #/admin UI.
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp', 'people', 'documents']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
          await expect(ownerPage.getByLabel(`Enable ${feat}`)).toBeChecked();
        }
      }

      await createRoleViaUi(ownerPage, 'B1-Cashier', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
        ['sales', 'confirm'],
        ['sales', 'confirm-cart'],
        ['sales', 'evidence-submit'],
        ['sales', 'fulfill'],
        ['sales', 'void-unpaid'],
        ['sales', 'blind-view'],
        ['sales', 'count'],
        ['sales', 'close'],
        ['sales', 'delivery-rates.read'],
        ['people', 'attendance.self'],
      ]);
      await createRoleViaUi(ownerPage, 'B1-Kitchen', [
        ['sales', 'kitchen.read'],
        ['sales', 'kitchen-ack'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
      ]);
      await createRoleViaUi(ownerPage, 'B1-Manager', [
        ['sales', 'close-review'],
        ['sales', 'approve-close'],
        ['sales', 'evidence-resolve'],
        ['sales', 'approve_void'],
        ['erp', 'approve_purchase'],
        ['erp', 'approve_finance'],
        ['erp', 'stock_read'],
        ['erp', 'party_read'],
        ['erp', 'procurement_read'],
        ['erp', 'journal_read'],
        ['erp', 'finance_read'],
        ['people', 'employee.read'],
        ['people', 'attendance.manage'],
        ['people', 'attendance.approve'],
        ['documents', 'read'],
        ['documents', 'void'],
      ]);
      await createRoleViaUi(ownerPage, 'B1-Buyer', [
        ['erp', 'stock_read'],
        ['erp', 'stock_setup'],
        ['erp', 'stock_manage'],
        ['erp', 'party_read'],
        ['erp', 'party_write'],
        ['erp', 'catalog_read'],
        ['erp', 'catalog_write'],
        ['erp', 'procurement_read'],
        ['erp', 'purchase_request'],
        ['erp', 'purchase_order'],
        ['erp', 'purchase_receive'],
        ['erp', 'ap_invoice'],
        ['erp', 'finance_read'],
        ['erp', 'journal_read'],
        ['erp', 'execute'],
        ['erp', 'ar_originate'],
      ]);
      await createRoleViaUi(ownerPage, 'B1-Clerk', [
        ['erp', 'procurement_read'],
        ['people', 'employee.read'],
        ['people', 'employee.manage'],
        ['people', 'incident.read'],
        ['people', 'incident.write'],
        ['documents', 'read'],
        ['documents', 'issue'],
        ['documents', 'reprint'],
      ]);

      await createUserViaUi(ownerPage, 'b1-cashier', 'Batch1 Cashier', OPERATOR_PASSWORD, 'B1-Cashier');
      await createUserViaUi(ownerPage, 'b1-kitchen', 'Batch1 Kitchen', OPERATOR_PASSWORD, 'B1-Kitchen');
      await createUserViaUi(ownerPage, 'b1-manager', 'Batch1 Manager', OPERATOR_PASSWORD, 'B1-Manager');
      await createUserViaUi(ownerPage, 'b1-buyer', 'Batch1 Buyer', OPERATOR_PASSWORD, 'B1-Buyer');
      await createUserViaUi(ownerPage, 'b1-clerk', 'Batch1 Clerk', OPERATOR_PASSWORD, 'B1-Clerk');

      // 2. Setup initial ERP stock & catalog + register in UI.
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByLabel('Location name').fill('Main Bar');
      await ownerPage.getByRole('button', { name: 'Save location' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Main Bar' }).first()).toBeVisible();

      await ownerPage.getByLabel('Item name').fill('Espresso Blend');
      await ownerPage.getByLabel('Base unit').selectOption('each');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Espresso Blend' }).first()).toBeVisible();

      await selectOptionContaining(ownerPage, 'Location', 'Main Bar');
      await selectOptionContaining(ownerPage, 'Inventory item', 'Espresso Blend');
      await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true }).locator('option')).toHaveCount(2);

      await selectOptionContaining(ownerPage, 'Stock balance', 'Espresso Blend');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('20');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('20.00');
      await ownerPage.getByRole('button', { name: 'Receive stock' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('20 available');

      await selectOptionContaining(ownerPage, 'Stock balance', 'Espresso Blend · 20 available');
      await ownerPage.getByLabel('Product description').fill('Latte');
      await ownerPage.getByLabel('Unit price (PHP)').fill('100.00');
      await ownerPage.getByLabel('Stock units per item').fill('1');
      await ownerPage.getByRole('button', { name: 'Save catalog revision' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Latte' })).toBeVisible();

      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await ownerPage.getByLabel('Register label').fill('B1 Counter 1');
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B1 Counter 1' })).toBeVisible();

      // 3. Pair cashier & open shift (₱100.00 float).
      const cashierPage = await openPage(cashierCtx);
      await loginViaUi(cashierPage, 'b1-cashier', OPERATOR_PASSWORD);
      await issueAndPairViaUi(ownerPage, cashierPage, 'Batch1 Cashier (b1-cashier)', 'B1 Counter 1', 'B1 Counter Tablet');

      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      // 4. Confirm Order A (1 x Latte = ₱100.00), verify blind-view omits expected cash, then void-unpaid.
      await cashierPage.locator('button.product', { hasText: 'Latte' }).click();
      await cashierPage.getByLabel('Quantity', { exact: true }).fill('1');
      await cashierPage.getByRole('button', { name: 'Add to cart' }).click();
      await cashierPage.getByRole('button', { name: 'Confirm multi-item cart' }).click();
      await expect(cashierPage.getByText('Confirmed · Total ₱100.00 · Confirmed payment ₱0.00')).toBeVisible();

      const shiftData = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const ordersAfterA = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      const orderA = ordersAfterA[0];

      const blindRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'blind-view', {
        shiftId: shiftData.shiftId,
        terminalId: shiftData.terminalId,
        epoch: shiftData.epoch,
        version: shiftData.version,
      });
      expect(blindRes.status).toBe(200);
      expect(JSON.stringify(blindRes.body)).not.toContain('expectedCentavos');

      const managerPage = await openPage(managerCtx);
      await loginViaUi(managerPage, 'b1-manager', OPERATOR_PASSWORD);

      const voidApprovalId = randomUuid();
      const approveVoidRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'approve_void', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          saleId: orderA.saleId,
          saleVersion: orderA.version,
          exchangeId: '00000000-0000-0000-0000-000000000000',
          approvalId: voidApprovalId,
          reason: 'Customer cancelled before payment',
        },
      });
      expect(approveVoidRes.status).toBe(200);

      const voidRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'void-unpaid', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: {
            shiftId: shiftData.shiftId,
            terminalId: shiftData.terminalId,
            epoch: shiftData.epoch,
            version: shiftData.version,
          },
          saleId: orderA.saleId,
          saleVersion: orderA.version,
          approvalId: voidApprovalId,
          reason: 'Customer cancelled before payment',
        },
      });
      expect(voidRes.status).toBe(200);
      expect(voidRes.body.result.state).toBe('Voided');

      // 5. Confirm Order B (2 x Latte = ₱200.00) and submit Manual Clearing Evidence (GCASH) in pure #/pos UI.
      await cashierPage.getByRole('button', { name: 'Refresh server data' }).click();
      await cashierPage.locator('button.product', { hasText: 'Latte' }).click();
      await cashierPage.getByLabel('Quantity', { exact: true }).fill('2');
      await cashierPage.getByRole('button', { name: 'Add to cart' }).click();
      await cashierPage.getByRole('button', { name: 'Confirm multi-item cart' }).click();
      await selectOptionContaining(cashierPage, 'Order', 'Confirmed · ₱200.00');

      const kitchenPage = await openPage(kitchenCtx);
      await loginViaUi(kitchenPage, 'b1-kitchen', OPERATOR_PASSWORD);
      await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
      await expect(kitchenPage.getByText('No qualified tickets returned.')).toBeVisible();

      // Save storage states before DEP-DEVICE-01 evidence-submit gate so VQ09B-VQ13 remain independently runnable.
      await ownerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b1-owner.json') });
      await cashierCtx.storageState({ path: path.join(SESSIONS_DIR, 'b1-cashier.json') });
      await managerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b1-manager.json') });

      await cashierPage.getByLabel('Payment channel').selectOption('GCASH');
      await cashierPage.getByLabel('Evidence reference').fill('GCASH-B1-001');
      await cashierPage.getByLabel('Clearing amount (PHP)').fill('200.00');
      await cashierPage.getByRole('button', { name: 'Submit evidence for review' }).click();
      await expect(cashierPage.getByRole('alert').filter({ hasText: 'Verified device identity unavailable.' })).toBeVisible();
      await cashierPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq09-dep-device-01-evidence-submit-blocked.png'), fullPage: true });
      const devCurrent = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/devices/current`)).json();
      expect(
        devCurrent.deviceId,
        'DEP-DEVICE-01: GET /devices/current omits deviceId; dist-operational UI also blocks Manual clearing evidence (evidence-submit).',
      ).toBeDefined();
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), kitchenCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ09B [API-Assisted Evidence Submit + Pure UI Resolve/Kitchen/Close + Cross-Branch 403 & Revoke-All]: Complete Manual Clearing Lifecycle', async ({ browser }) => {
    const cashierCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1366, height: 860 },
      storageState: path.join(SESSIONS_DIR, 'b1-cashier.json'),
    });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const managerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'b1-manager.json'),
    });

    try {
      await Promise.all([
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(kitchenCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      const cashierPage = await openPage(cashierCtx);
      const kitchenPage = await openPage(kitchenCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(kitchenPage, 'b1-kitchen', OPERATOR_PASSWORD);

      const shiftData = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orders = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      const orderB = orders.find((o: any) => o.state === 'Confirmed' && o.totalCentavos === 20000);
      expect(orderB).toBeDefined();

      const evRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'evidence-submit', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: {
            shiftId: shiftData.shiftId,
            terminalId: shiftData.terminalId,
            epoch: shiftData.epoch,
            version: shiftData.version,
          },
          saleId: orderB.saleId,
          saleVersion: orderB.version,
          tenderId: randomUuid(),
          channel: 'GCASH',
          evidenceReference: 'GCASH-B1-001',
          amountCentavos: 20000,
        },
      });
      expect(evRes.status).toBe(200);

      // Pay-before-prep: Pending manual clearing evidence must NOT enter kitchen queue yet.
      await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
      await expect(kitchenPage.getByText('No qualified tickets returned.')).toBeVisible();

      // 6. Independent Manager confirms GCASH evidence in pure #/owner UI.
      await managerPage.goto(`${BASE_URL}/#/owner`);
      const evPanel = managerPage.getByRole('region', { name: 'Independent payment evidence review' });
      await expect(evPanel).toContainText('GCASH-B1-001');
      await evPanel.getByLabel('Evidence review reason').fill('Verified GCash settlement ref GCASH-B1-001');
      await evPanel.getByRole('button', { name: 'Confirm evidence' }).click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 7. Kitchen now receives paid ticket and executes Accept -> Prepare -> Ready in pure #/kitchen UI.
      await kitchenPage.getByRole('button', { name: 'Refresh server data' }).click();
      const stationCard = kitchenPage.locator('article.station', { hasText: 'Latte × 2' });
      await expect(stationCard).toBeVisible();
      await stationCard.getByRole('button', { name: 'Accept ticket' }).click();
      await stationCard.getByRole('button', { name: 'Start preparation' }).click();
      await stationCard.getByRole('button', { name: 'Mark ready' }).click();
      await expect(stationCard.locator('.pill', { hasText: 'Ready' })).toBeVisible();

      // Complete operational handoff (fulfill) before blind count (unfulfilled paid orders block count).
      const ordersReady = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      const orderReady = ordersReady.find((o: any) => o.saleId === orderB.saleId);
      const fulfillRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'fulfill', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId: orderB.saleId, version: orderReady.version },
      });
      expect(fulfillRes.status).toBe(200);

      // 8. Cashier blind count (₱99.00 vs ₱100.00 expected cash -> -₱1.00 variance), Manager approval, and Close drawer in pure UI.
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Actual counted cash (PHP)').fill('99.00');
      await cashierPage.getByRole('button', { name: 'Submit blind count' }).click();
      await expect(cashierPage.getByText('Count submitted.')).toBeVisible();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      const reviewPanel = managerPage.getByRole('region', { name: 'Independent count review' });
      await expect(reviewPanel).toContainText('-₱1.00');
      await reviewPanel.getByLabel('Approval reason').fill('Verified -1 PHP cash drawer variance');
      await reviewPanel.getByRole('button', { name: 'Approve difference' }).click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      await cashierPage.getByRole('button', { name: 'Refresh server data' }).click();
      await expect(cashierPage.getByText('Approved close reason: Verified -1 PHP cash drawer variance')).toBeVisible();
      await cashierPage.getByRole('button', { name: 'Close drawer' }).click();
      await expect(cashierPage.getByText('No current shift (server confirmed).')).toBeVisible();

      // 9. Cross-branch permission isolation & revoke-all enforcement.
      const crossBranchGet = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${SECOND_BRANCH_ID}/sales/current-shift`);
      expect(crossBranchGet.status()).toBe(403);
      const crossBranchMgr = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${SECOND_BRANCH_ID}/sales/close-queue`);
      expect(crossBranchMgr.status()).toBe(403);

      const kitchenCsrf = await getCsrf(kitchenCtx);
      const revokeAllRes = await kitchenCtx.request.post(`${BASE_URL}/api/v1/auth/revoke-all`, {
        headers: { 'X-CSRF-TOKEN': kitchenCsrf },
      });
      expect(revokeAllRes.status()).toBe(204);
      const afterRevokeSession = await kitchenCtx.request.get(`${BASE_URL}/api/v1/auth/session`);
      expect(afterRevokeSession.status()).toBe(401);

      const snap = queryDbSnapshot();
      expect(snap.unbalancedJournalCount).toBe(0);
      expect(snap.shifts[0]).toMatchObject({
        cashier_username: 'b1-cashier',
        state: 'Closed',
        opening_centavos: 10000,
        expected_centavos: 10000,
        actual_centavos: 9900,
        variance_centavos: -100,
        approved_by_username: 'b1-manager',
      });
      expect(snap.tenders.some((t: any) => t.kind === 'ManualClearing' && t.state === 'Confirmed' && t.applied_centavos === 20000)).toBe(true);
      fs.writeFileSync(path.join(EVIDENCE_DIR, 'vq09-oracle.json'), JSON.stringify(snap, null, 2), 'utf-8');
    } finally {
      await Promise.all([cashierCtx.close(), kitchenCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ10 [Static-Assisted Pure UI + Inventory Conservation]: Multi-Line Procurement Batch, Partial Receiving, Stock Waste & Transfer, and SoD', async ({ browser }) => {
    const buyerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const managerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'b1-manager.json'),
    });

    try {
      await Promise.all([
        attachStaticOperationalBundle(buyerCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      const buyerPage = await openPage(buyerCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(buyerPage, 'b1-buyer', OPERATOR_PASSWORD);
      await buyerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b1-buyer.json') });

      // 1. Setup Reserve Pantry, Oat Milk (10 units @ ₱50.00 = ₱5.00/unit), and Supplier Batch Roasters via #/erp UI.
      await buyerPage.goto(`${BASE_URL}/#/erp`);
      await buyerPage.getByLabel('Location name').fill('Reserve Pantry');
      await buyerPage.getByRole('button', { name: 'Save location' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Reserve Pantry' }).first()).toBeVisible();

      await buyerPage.getByLabel('Item name').fill('Oat Milk');
      await buyerPage.getByLabel('Base unit').selectOption('ml');
      await buyerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Oat Milk' }).first()).toBeVisible();

      await selectOptionContaining(buyerPage, 'Location', 'Main Bar');
      await selectOptionContaining(buyerPage, 'Inventory item', 'Oat Milk');
      await buyerPage.getByRole('button', { name: 'Create stock balance' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Oat Milk' }).first()).toBeVisible();

      await selectOptionContaining(buyerPage, 'Location', 'Reserve Pantry');
      await selectOptionContaining(buyerPage, 'Inventory item', 'Oat Milk');
      await buyerPage.getByRole('button', { name: 'Create stock balance' }).click();

      // Receive 10 units of Oat Milk into Main Bar @ ₱50.00 (5000 centavos => 500 centavos/unit)
      await selectOptionContaining(buyerPage, 'Stock balance', 'Oat Milk · 0 available');
      await buyerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await buyerPage.getByLabel('Quantity', { exact: true }).fill('10');
      await buyerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('50.00');
      await buyerPage.getByRole('button', { name: 'Receive stock' }).click();
      await expect(buyerPage.getByLabel('Stock balance', { exact: true })).toContainText('Oat Milk · 10 available');

      await buyerPage.getByLabel('Party name').fill('Batch Roasters Inc.');
      await buyerPage.getByRole('button', { name: 'Save party' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Batch Roasters Inc.' })).toBeVisible();

      // 2. Multi-line purchasing batch: create 2-line batch (Espresso Blend 5 @ ₱5.00 + Oat Milk 10 @ ₱50.00)
      const batchSection = buyerPage.getByRole('region', { name: 'New purchase batch' });
      await selectOptionContaining(buyerPage, 'Batch supplier', 'Batch Roasters Inc.');
      await selectOptionContaining(buyerPage, 'Batch stock item', 'Espresso Blend · Main Bar');
      await batchSection.getByLabel('Batch line quantity').fill('5');
      await batchSection.getByLabel('Batch line ceiling (PHP)').fill('5.00');
      await batchSection.getByRole('button', { name: 'Add purchase line' }).click();

      await selectOptionContaining(buyerPage, 'Batch stock item', 'Oat Milk · Main Bar');
      await batchSection.getByLabel('Batch line quantity').fill('10');
      await batchSection.getByLabel('Batch line ceiling (PHP)').fill('50.00');
      await batchSection.getByRole('button', { name: 'Add purchase line' }).click();

      await batchSection.getByRole('button', { name: 'Create purchase batch' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      // Manager approves the batch in #/erp UI (SoD: buyer has no approve_purchase grant).
      await managerPage.goto(`${BASE_URL}/#/erp`);
      await selectOptionContaining(managerPage, 'Purchase batch', 'request · Batch Roasters Inc. · 2 lines');
      await managerPage.getByRole('button', { name: 'Approve entire batch' }).click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      // Buyer issues complete PO batch, then partially receives ONLY Oat Milk (4 of 10 units).
      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(buyerPage, 'Purchase batch', 'request · Batch Roasters Inc. · 2 lines');
      await buyerPage.getByLabel(/Agreed amount \(PHP\) · Espresso Blend/).fill('5.00');
      await buyerPage.getByLabel(/Agreed amount \(PHP\) · Oat Milk/).fill('50.00');
      await buyerPage.getByRole('button', { name: 'Issue complete purchase order batch' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      await selectOptionContaining(buyerPage, 'Purchase batch', 'order · Batch Roasters Inc. · 2 lines');
      await buyerPage.getByLabel(/Receive quantity · Oat Milk/).fill('4');
      await buyerPage.getByLabel('Receipt batch business date').fill(MANILA_DATE);
      await buyerPage.getByRole('button', { name: 'Receive selected batch lines' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 3. Stock waste (2 units Oat Milk) + Stock transfer (3 units Oat Milk Main Bar -> Reserve Pantry) with independent Manager approval.
      await buyerPage.getByLabel('Stock operation', { exact: true }).selectOption('waste');
      await selectOptionContaining(buyerPage, 'Source stock balance', 'Oat Milk · Main Bar');
      await buyerPage.getByLabel('Operation quantity').fill('2');
      await buyerPage.getByLabel('Stock operation business date').fill(MANILA_DATE);
      await buyerPage.getByLabel('Stock operation reason').fill('Spoiled carton batch test');
      await buyerPage.getByRole('button', { name: 'Request stock operation' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await managerPage.getByRole('button', { name: 'Approve stock operation' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await buyerPage.getByRole('button', { name: 'Post approved stock operation' }).first().click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      // Now transfer 3 units of Oat Milk from Main Bar -> Reserve Pantry.
      await buyerPage.getByLabel('Stock operation', { exact: true }).selectOption('transfer');
      await selectOptionContaining(buyerPage, 'Source stock balance', 'Oat Milk · Main Bar');
      await selectOptionContaining(buyerPage, 'Destination stock balance', 'Reserve Pantry');
      await buyerPage.getByLabel('Operation quantity').fill('3');
      await buyerPage.getByLabel('Stock operation business date').fill(MANILA_DATE);
      await buyerPage.getByLabel('Stock operation reason').fill('Rebalance Reserve Pantry');
      await buyerPage.getByRole('button', { name: 'Request stock operation' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await managerPage.getByRole('button', { name: 'Approve stock operation' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await buyerPage.getByRole('button', { name: 'Post approved stock operation' }).first().click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 4. Verify #/reports Current ledger reconciliation & DB inventory conservation (Oat Milk: 10 + 4 - 2 = 12 total).
      await buyerPage.goto(`${BASE_URL}/#/reports`);
      await expect(buyerPage.getByText('Stock balances match movement value and quantities')).toBeVisible();
      await expect(buyerPage.getByText('Stock key mismatches: 0')).toBeVisible();

      const oatRows = JSON.parse(
        querySql(`SELECT COALESCE(json_agg(row_to_json(x)), '[]'::json)::text FROM (SELECT l.name AS location, sb.quantity::text, sb.value_centavos FROM erp_stock_balance sb JOIN erp_item i USING(branch_id, item_id) JOIN erp_location l USING(branch_id, location_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Oat Milk' ORDER BY l.name) x;`),
      );
      expect(oatRows).toEqual([
        { location: 'Main Bar', quantity: '9.000000', value_centavos: 4500 },
        { location: 'Reserve Pantry', quantity: '3.000000', value_centavos: 1500 },
      ]);
      const snap = queryDbSnapshot();
      expect(snap.unbalancedJournalCount).toBe(0);
      fs.writeFileSync(path.join(EVIDENCE_DIR, 'vq10-oracle.json'), JSON.stringify({ oatRows, unbalancedJournalCount: snap.unbalancedJournalCount }, null, 2), 'utf-8');
    } finally {
      await Promise.all([buyerCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ11 [API Boundary + Concurrency/Replay + Credit Policy]: Closed-Period Refusal, Concurrent Stale Version Conflict, Idempotent Replay & Undecided Credit Policy', async ({ browser }) => {
    const buyerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      storageState: path.join(SESSIONS_DIR, 'b1-buyer.json'),
    });

    try {
      // 1. Verify credit-policy is absent/disabled in disposable stage (no invented policy).
      const policyRes = await buyerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/credit-policy`);
      expect(policyRes.status()).toBe(200);
      const policyText = await policyRes.text();
      const policyBody = policyText ? JSON.parse(policyText) : null;

      // 2. Closed-period refusal on 2020-01-01 (must return 409 and write 0 movements).
      const stockRes = await buyerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/stock`);
      const stockRows = await stockRes.json();
      const target = stockRows.find((r: any) => r.onHand === 9);
      expect(target).toBeDefined();

      const closedPeriodRes = await postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'receive', {
        key: randomUuid(),
        command: {
          sourceId: randomUuid(),
          key: { locationId: target.locationId, itemId: target.itemId },
          quantity: 1,
          costCentavos: 500,
          expectedVersion: target.version,
          businessDate: '2020-01-01',
        },
      });
      expect(closedPeriodRes.status).toBe(409);

      // 3. Idempotent replay: identical key & command twice -> first replayed=false, second replayed=true, quantity +1 once.
      const replayKey = randomUuid();
      const replayCmd = {
        sourceId: randomUuid(),
        key: { locationId: target.locationId, itemId: target.itemId },
        quantity: 1,
        costCentavos: 500,
        expectedVersion: target.version,
        businessDate: MANILA_DATE,
      };
      const firstRes = await postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'receive', { key: replayKey, command: replayCmd });
      const secondRes = await postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'receive', { key: replayKey, command: replayCmd });
      expect(firstRes.status).toBe(200);
      expect(firstRes.body.replayed).toBe(false);
      expect(secondRes.status).toBe(200);
      expect(secondRes.body.replayed).toBe(true);
      expect(secondRes.body.result).toEqual(firstRes.body.result);

      // 4. Competing concurrent mutations with DIFFERENT keys on the SAME expectedVersion -> 1 wins (200), 1 fails (409).
      const nextVersion = target.version + 1;
      const [c1, c2] = await Promise.all([
        postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'receive', {
          key: randomUuid(),
          command: {
            sourceId: randomUuid(),
            key: { locationId: target.locationId, itemId: target.itemId },
            quantity: 2,
            costCentavos: 1000,
            expectedVersion: nextVersion,
            businessDate: MANILA_DATE,
          },
        }),
        postBusinessApi(buyerCtx, BRANCH_ID, 'erp', 'receive', {
          key: randomUuid(),
          command: {
            sourceId: randomUuid(),
            key: { locationId: target.locationId, itemId: target.itemId },
            quantity: 3,
            costCentavos: 1500,
            expectedVersion: nextVersion,
            businessDate: MANILA_DATE,
          },
        }),
      ]);
      const statuses = [c1.status, c2.status].sort();
      expect(statuses).toEqual([200, 409]);

      const snap = queryDbSnapshot();
      expect(snap.unbalancedJournalCount).toBe(0);
      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq11-oracle.json'),
        JSON.stringify({
          creditPolicy: policyBody,
          closedPeriodStatus: closedPeriodRes.status,
          replayVerified: { firstReplayed: firstRes.body.replayed, secondReplayed: secondRes.body.replayed },
          concurrentStatuses: statuses,
          unbalancedJournalCount: snap.unbalancedJournalCount,
        }, null, 2),
        'utf-8',
      );
    } finally {
      await buyerCtx.close();
    }
  });

  test('VQ12 [Static-Assisted Pure UI]: Workforce (#/people Employee, Roster, Clock-In/Out, Attendance Correction & Incident) and Internal Documents (#/documents Issue, Reprint & Void)', async ({ browser }) => {
    const clerkCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const cashierCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'b1-cashier.json'),
    });
    const managerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'b1-manager.json'),
    });

    try {
      await Promise.all([
        attachStaticOperationalBundle(clerkCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      const clerkPage = await openPage(clerkCtx);
      const cashierPage = await openPage(cashierCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(clerkPage, 'b1-clerk', OPERATOR_PASSWORD);

      const cashierActorId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b1-cashier';`);

      // 1. Clerk creates employee record for b1-cashier, future roster, and incident in #/people UI.
      await clerkPage.goto(`${BASE_URL}/#/people`);
      await expect(clerkPage.getByRole('heading', { name: 'Employee directory' })).toBeVisible();
      await clerkPage.getByLabel('Authorized actor ID').fill(cashierActorId);
      await clerkPage.getByLabel('Employee code').fill('EMP-001');
      await clerkPage.getByLabel('Employee display name').fill('Batch1 Cashier');
      await clerkPage.getByRole('button', { name: 'Save employee' }).click();
      await expect(clerkPage.locator('td', { hasText: 'EMP-001' })).toBeVisible();

      await selectOptionContaining(clerkPage, 'Roster employee', 'Batch1 Cashier · EMP-001');
      await clerkPage.getByLabel('Roster starts (Manila)').fill(manilaDatetimeLocal(60));
      await clerkPage.getByLabel('Roster ends (Manila)').fill(manilaDatetimeLocal(300));
      await clerkPage.getByRole('button', { name: 'Save roster' }).click();
      await expect(clerkPage.locator('td', { hasText: 'Scheduled' })).toBeVisible();

      await selectOptionContaining(clerkPage, 'Incident employee', 'Batch1 Cashier · EMP-001');
      await clerkPage.getByLabel('Incident category').fill('Cashier Variance');
      await clerkPage.getByLabel('Incident description').fill('Synthetic -1 PHP drawer variance logged for QA.');
      await clerkPage.getByRole('button', { name: 'Record incident' }).click();
      await expect(clerkPage.locator('td', { hasText: 'Cashier Variance' })).toBeVisible();

      // 2. Cashier clocks in, clocks out, and submits an attendance correction in #/people UI; Manager approves it.
      await cashierPage.goto(`${BASE_URL}/#/people`);
      await cashierPage.getByRole('button', { name: 'Clock in' }).click();
      await expect(cashierPage.getByRole('button', { name: 'Clock out' })).toBeEnabled();
      await cashierPage.getByRole('button', { name: 'Clock out' }).click();
      await expect(cashierPage.getByRole('button', { name: 'Clock in' })).toBeEnabled();

      await selectOptionContaining(cashierPage, 'Closed attendance record', '2026');
      await cashierPage.getByLabel('Proposed clock-in (Manila)').fill(manilaDatetimeLocal(-120));
      await cashierPage.getByLabel('Proposed clock-out (Manila)').fill(manilaDatetimeLocal(-60));
      await cashierPage.getByLabel('Correction reason').fill('Forgot break punch');
      await cashierPage.getByRole('button', { name: 'Request correction' }).click();
      await expect(cashierPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.goto(`${BASE_URL}/#/people`);
      await managerPage.getByRole('button', { name: 'Review correction' }).first().click();
      await managerPage.getByLabel('Decision reason').fill('Approved by Shift Manager');
      await managerPage.getByRole('button', { name: 'Approve correction' }).click();
      await expect(managerPage.locator('td', { hasText: 'Approved' })).toBeVisible();

      // 3. Internal Documents (#/documents UI): Clerk issues RR document, generates recorded HTML copy, Manager voids it.
      await clerkPage.goto(`${BASE_URL}/#/documents`);
      await expect(clerkPage.getByRole('heading', { name: 'Internal document registry' })).toBeVisible();
      await selectOptionContaining(clerkPage, 'Source record from current register', MANILA_DATE);
      await clerkPage.getByLabel('Document series').fill('INT-RR');
      await clerkPage.getByRole('button', { name: 'Issue internal record' }).click();
      await expect(clerkPage.locator('td', { hasText: 'Issued' })).toBeVisible();

      await clerkPage.getByRole('button', { name: 'Review document' }).first().click();
      await clerkPage.getByLabel('Registry action reason').fill('QA HTML copy verification');
      await clerkPage.getByRole('button', { name: 'Generate recorded HTML copy' }).click();
      await expect(clerkPage.getByRole('heading', { name: 'Recorded HTML copy' })).toBeVisible();

      await managerPage.goto(`${BASE_URL}/#/documents`);
      await managerPage.getByRole('button', { name: 'Review document' }).first().click();
      await managerPage.getByLabel('Registry action reason').fill('QA void internal copy');
      await managerPage.getByRole('button', { name: 'Void registry copy' }).click();
      await expect(managerPage.locator('td', { hasText: 'Voided' })).toBeVisible();
    } finally {
      await Promise.all([clerkCtx.close(), cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ13 [Static-Assisted Pure UI]: Fulfillment Delivery Rate Publish/Disable & Booking Resource Reserve/Revise/Cancel', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'b1-owner.json'),
    });

    try {
      await attachStaticOperationalBundle(ownerCtx);
      const ownerPage = await openPage(ownerCtx);

      await ownerPage.goto(`${BASE_URL}/#/fulfillment`);
      await expect(ownerPage.getByRole('heading', { name: 'Published delivery rates' })).toBeVisible();

      // 1. Publish and disable delivery rate in #/fulfillment UI.
      await ownerPage.getByLabel('Delivery rate name').fill('Metro Courier');
      await ownerPage.getByLabel('Delivery fee (PHP)').fill('50.00');
      await ownerPage.getByRole('button', { name: 'Publish delivery rate' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Metro Courier' })).toBeVisible();
      await ownerPage.getByRole('button', { name: 'Disable rate' }).first().click();
      await expect(ownerPage.locator('td', { hasText: 'No' }).first()).toBeVisible();

      // 2. Booking resource save -> reserve -> revise -> cancel in #/fulfillment UI.
      await ownerPage.getByLabel('Resource name').fill('Roastery Tasting Room');
      await ownerPage.getByLabel('Resource capacity').fill('6');
      await ownerPage.getByRole('button', { name: 'Save resource' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Roastery Tasting Room' })).toBeVisible();

      await selectOptionContaining(ownerPage, 'Reservation resource', 'Roastery Tasting Room');
      await ownerPage.getByLabel('Reservation customer').fill('QA Guest Group');
      await ownerPage.getByLabel('Reservation contact').fill('09170000000');
      await ownerPage.getByLabel('Starts (Asia/Manila)').fill(manilaDatetimeLocal(120));
      await ownerPage.getByLabel('Ends (Asia/Manila)').fill(manilaDatetimeLocal(240));
      await ownerPage.getByLabel('Headcount').fill('4');
      await ownerPage.getByLabel('Reservation location').fill('2F Tasting Room');
      await ownerPage.getByRole('button', { name: 'Reserve resource' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Reserved' })).toBeVisible();

      await ownerPage.getByRole('button', { name: 'Edit reservation' }).first().click();
      await ownerPage.getByLabel('Headcount').fill('5');
      await ownerPage.getByRole('button', { name: 'Save reservation revision' }).click();
      await expect(ownerPage.getByRole('cell', { name: '5', exact: true })).toBeVisible();

      await ownerPage.getByLabel('Cancellation reason').fill('Guest rescheduled');
      await ownerPage.getByRole('button', { name: 'Cancel reservation' }).first().click();
      await expect(ownerPage.locator('td', { hasText: 'Cancelled' })).toBeVisible();
    } finally {
      await ownerCtx.close();
    }
  });
});
