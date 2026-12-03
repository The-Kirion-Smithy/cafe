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

test.describe('CAFE-ERP-R1 Virtual Cafe Batch 2 Extension (VQ14-VQ18)', () => {
  test.beforeAll(() => {
    ensureDirs();
    if (!BRANCH_ID || !OWNER_PASSWORD || !OPERATOR_PASSWORD) {
      throw new Error('Missing CAFE_TEST_* environment variables; run via run-virtual-cafe-qa.sh');
    }
  });

  test('VQ14 [Static-Assisted Pure UI Setup/Bind/Kitchen + API Cash/Fulfill]: Recipe Versioning, Product Binding, Immutability & Recipe-Linked COGS Oracle', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(kitchenCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);

      // 1. Enable sales, erp, people features and provision Batch 2 roles & users.
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp', 'people']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      await createRoleViaUi(ownerPage, 'B2-Cashier', [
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
        ['sales', 'fulfill'],
        ['sales', 'drawer-operation-intent'],
        ['sales', 'exchange-cancel'],
        ['sales', 'void-unpaid'],
        ['sales', 'count'],
        ['sales', 'close'],
      ]);
      await createRoleViaUi(ownerPage, 'B2-Kitchen', [
        ['sales', 'kitchen.read'],
        ['sales', 'kitchen-ack'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
      ]);
      await createRoleViaUi(ownerPage, 'B2-Driver', [
        ['sales', 'delivery.read'],
        ['sales', 'delivery-dispatch'],
        ['sales', 'delivery-fail'],
        ['sales', 'delivery-deliver'],
      ]);
      await createRoleViaUi(ownerPage, 'B2-Manager', [
        ['sales', 'close-review'],
        ['sales', 'approve-close'],
        ['sales', 'approve-cash-operation'],
        ['sales', 'drawer-operation-cancel'],
        ['sales', 'approve-exchange-cancel'],
        ['sales', 'approve_void'],
        ['sales', 'delivery.read'],
        ['sales', 'delivery-assign'],
        ['sales', 'delivery-recover'],
        ['erp', 'approve_purchase'],
        ['erp', 'approve_finance'],
        ['erp', 'stock_read'],
        ['erp', 'party_read'],
        ['erp', 'procurement_read'],
      ]);
      await createRoleViaUi(ownerPage, 'B2-Buyer', [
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
        ['erp', 'execute'],
        ['erp', 'journal_read'],
      ]);
      await createRoleViaUi(ownerPage, 'B2-Combo', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
        ['sales', 'confirm-cart'],
        ['sales', 'evidence-submit'],
        ['sales', 'evidence-resolve'],
        ['sales', 'approve-cash-operation'],
        ['sales', 'count'],
        ['sales', 'close-review'],
        ['sales', 'approve-close'],
        ['erp', 'stock_read'],
        ['erp', 'stock_manage'],
        ['erp', 'procurement_read'],
        ['erp', 'purchase_request'],
        ['erp', 'approve_purchase'],
        ['erp', 'approve_finance'],
        ['people', 'employee.read'],
        ['people', 'employee.manage'],
        ['people', 'attendance.self'],
        ['people', 'attendance.approve'],
      ]);

      await createUserViaUi(ownerPage, 'b2-cashier', 'B2 Cashier', OPERATOR_PASSWORD, 'B2-Cashier');
      await createUserViaUi(ownerPage, 'b2-kitchen', 'B2 Kitchen', OPERATOR_PASSWORD, 'B2-Kitchen');
      await createUserViaUi(ownerPage, 'b2-driver', 'B2 Driver', OPERATOR_PASSWORD, 'B2-Driver');
      await createUserViaUi(ownerPage, 'b2-manager', 'B2 Manager', OPERATOR_PASSWORD, 'B2-Manager');
      await createUserViaUi(ownerPage, 'b2-buyer', 'B2 Buyer', OPERATOR_PASSWORD, 'B2-Buyer');
      await createUserViaUi(ownerPage, 'b2-combo', 'B2 Combo', OPERATOR_PASSWORD, 'B2-Combo');

      // 2. Setup Main Bar, Matcha Powder (100 g @ ₱100.00 = 100 centavos/g), immutable Recipe v1 (10 g) & v2 (12 g), and bind Matcha Latte to v1.
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByLabel('Location name').fill('Main Bar');
      await ownerPage.getByRole('button', { name: 'Save location' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Main Bar' }).first()).toBeVisible();

      await ownerPage.getByLabel('Item name').fill('Matcha Powder');
      await ownerPage.getByLabel('Base unit').selectOption('g');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Matcha Powder' }).first()).toBeVisible();

      await selectOptionContaining(ownerPage, 'Location', 'Main Bar');
      await selectOptionContaining(ownerPage, 'Inventory item', 'Matcha Powder');
      await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true }).locator('option')).toHaveCount(2);

      await selectOptionContaining(ownerPage, 'Stock balance', 'Matcha Powder');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('100');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('100.00');
      await ownerPage.getByRole('button', { name: 'Receive stock' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('100 available');

      // Publish immutable Recipe v1 (10 g Matcha Powder)
      await ownerPage.getByLabel('Recipe name').fill('Matcha Latte Recipe');
      await ownerPage.getByLabel('Yield', { exact: true }).fill('1');
      await ownerPage.getByLabel('Minimum sale increment').fill('1');
      await selectOptionContaining(ownerPage, 'Ingredient', 'Matcha Powder');
      await ownerPage.getByLabel('Ingredient quantity').fill('10');
      await ownerPage.getByRole('button', { name: 'Add ingredient' }).click();
      await ownerPage.getByRole('button', { name: 'Publish immutable recipe version' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Matcha Latte Recipe' }).first()).toBeVisible();

      // Create Matcha Latte catalog variant (₱120.00)
      await selectOptionContaining(ownerPage, 'Stock balance', 'Matcha Powder · 100 available');
      await ownerPage.getByLabel('Product description').fill('Matcha Latte');
      await ownerPage.getByLabel('Unit price (PHP)').fill('120.00');
      await ownerPage.getByLabel('Stock units per item').fill('1');
      await ownerPage.getByRole('button', { name: 'Save catalog revision' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Matcha Latte' })).toBeVisible();

      // Bind Matcha Latte to Recipe v1 in #/owner UI
      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await expect(ownerPage.getByRole('heading', { name: 'Register configuration' })).toBeVisible();
      await ownerPage.getByLabel('Register label').fill('B2 Counter 1');
      await expect(ownerPage.getByRole('button', { name: 'Create register' })).toBeEnabled();
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B2 Counter 1' })).toBeVisible({ timeout: 10_000 });

      await selectOptionContaining(ownerPage, 'Menu variant', 'Matcha Latte');
      await selectOptionContaining(ownerPage, 'Recipe version', 'Matcha Latte Recipe');
      await ownerPage.getByRole('button', { name: 'Publish menu binding revision' }).click();
      await expect(ownerPage.getByText('Server-confirmed operation')).toBeVisible();

      // Publish Recipe v2 (12 g) without re-binding -> verify catalog remains pinned to v1!
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByRole('button', { name: 'New version' }).first().click();
      await ownerPage.locator('.panel-head button', { hasText: 'Remove' }).first().click();
      await selectOptionContaining(ownerPage, 'Ingredient', 'Matcha Powder');
      await ownerPage.getByLabel('Ingredient quantity').fill('12');
      await ownerPage.getByRole('button', { name: 'Add ingredient' }).click();
      await ownerPage.getByRole('button', { name: 'Publish immutable recipe version' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Matcha Latte Recipe' })).toHaveCount(2);

      // 3. Pair b2-cashier, open shift, sell 1 x Matcha Latte (₱120.00), fulfill, verify 10 g consumed (not 12 g!).
      const cashierPage = await openPage(cashierCtx);
      await loginViaUi(cashierPage, 'b2-cashier', OPERATOR_PASSWORD);
      await issueAndPairViaUi(ownerPage, cashierPage, 'B2 Cashier (b2-cashier)', 'B2 Counter 1', 'B2 Tablet');

      await ownerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b2-owner.json') });
      await cashierCtx.storageState({ path: path.join(SESSIONS_DIR, 'b2-cashier.json') });

      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      await cashierPage.locator('button.product', { hasText: 'Matcha Latte' }).click();
      await cashierPage.getByLabel('Quantity', { exact: true }).fill('1');
      await cashierPage.getByRole('button', { name: 'Add to cart' }).click();
      await cashierPage.getByRole('button', { name: 'Confirm multi-item cart' }).click();
      await expect(cashierPage.getByText('Confirmed · Total ₱120.00 · Confirmed payment ₱0.00')).toBeVisible();

      const shiftData = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orders = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      const order = orders[0];
      const exchangeId = randomUuid();

      const intentRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shiftData.shiftId, terminalId: shiftData.terminalId, epoch: shiftData.epoch, version: shiftData.version },
          saleId: order.saleId,
          saleVersion: order.version,
          exchangeId,
          receivedCentavos: 12000,
        },
      });
      expect(intentRes.status).toBe(200);

      const shiftDuring = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orderDuring = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json())[0];
      const compRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shiftDuring.shiftId, terminalId: shiftDuring.terminalId, epoch: shiftDuring.epoch, version: shiftDuring.version },
          saleId: order.saleId,
          saleVersion: orderDuring.version,
          exchangeId,
        },
      });
      expect(compRes.status).toBe(200);

      const kitchenPage = await openPage(kitchenCtx);
      await loginViaUi(kitchenPage, 'b2-kitchen', OPERATOR_PASSWORD);
      await kitchenCtx.storageState({ path: path.join(SESSIONS_DIR, 'b2-kitchen.json') });
      await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
      const card = kitchenPage.locator('article.station', { hasText: 'Matcha Latte × 1' });
      await expect(card).toBeVisible();
      await card.getByRole('button', { name: 'Accept ticket' }).click();
      await card.getByRole('button', { name: 'Start preparation' }).click();
      await card.getByRole('button', { name: 'Mark ready' }).click();
      await expect(card.locator('.pill', { hasText: 'Ready' })).toBeVisible();

      const orderReady = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json())[0];
      const fulfillRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'fulfill', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId: order.saleId, version: orderReady.version },
      });
      expect(fulfillRes.status).toBe(200);

      // Verify exactly 10 g consumed (90 g left, 9000 centavos) and COGS = 1000 centavos.
      const matchaBalance = JSON.parse(querySql(`SELECT row_to_json(x)::text FROM (SELECT quantity::text, value_centavos FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Matcha Powder') x;`));
      expect(matchaBalance).toEqual({ quantity: '90.000000', value_centavos: 9000 });
      const cogs = querySql(`SELECT sum(l.debit_centavos) FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id) WHERE j.branch_id='${BRANCH_ID}' AND j.posting_type='cost_of_goods';`);
      expect(cogs).toBe('1000');
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), kitchenCtx.close()]);
    }
  });

  test('VQ16 [Static-Assisted Pure UI]: Stock Count (Loss) & Original Supplier Return with Inventory Conservation', async ({ browser }) => {
    const buyerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([attachStaticOperationalBundle(buyerCtx), attachStaticOperationalBundle(managerCtx)]);
      const buyerPage = await openPage(buyerCtx);
      const managerPage = await openPage(managerCtx);
      await loginViaUi(buyerPage, 'b2-buyer', OPERATOR_PASSWORD);
      await loginViaUi(managerPage, 'b2-manager', OPERATOR_PASSWORD);
      await managerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b2-manager.json') });
      await buyerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b2-buyer.json') });

      await buyerPage.goto(`${BASE_URL}/#/erp`);

      // 1. Physical stock count loss on Matcha Powder (90 -> 88 g; 100 initial - 10 sold in VQ14 = 90).
      await buyerPage.getByLabel('Stock operation', { exact: true }).selectOption('count');
      await selectOptionContaining(buyerPage, 'Source stock balance', 'Matcha Powder · Main Bar');
      await buyerPage.getByLabel('Actual counted quantity').fill('88');
      await buyerPage.getByLabel('Stock operation business date').fill(MANILA_DATE);
      await buyerPage.getByLabel('Stock operation reason').fill('Cycle count loss 2g');
      await buyerPage.getByRole('button', { name: 'Request stock operation' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.goto(`${BASE_URL}/#/erp`);
      await managerPage.getByRole('button', { name: 'Approve stock operation' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await buyerPage.getByRole('button', { name: 'Post approved stock operation' }).first().click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 2. Receive 5 units of Paper Cup via PO -> Receiving Report (uninvoiced), then execute full Original Supplier Return in #/erp UI.
      await buyerPage.getByLabel('Item name').fill('Paper Cup');
      await buyerPage.getByLabel('Base unit').selectOption('each');
      await buyerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Paper Cup' }).first()).toBeVisible();

      await selectOptionContaining(buyerPage, 'Location', 'Main Bar');
      await selectOptionContaining(buyerPage, 'Inventory item', 'Paper Cup');
      await buyerPage.getByRole('button', { name: 'Create stock balance' }).click();

      await buyerPage.getByLabel('Party name').fill('Cup Wholesaler');
      await buyerPage.getByRole('button', { name: 'Save party' }).click();
      await expect(buyerPage.locator('td', { hasText: 'Cup Wholesaler' })).toBeVisible();

      await selectOptionContaining(buyerPage, 'Stock balance', 'Paper Cup · 0 available');
      await buyerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await buyerPage.getByLabel('Quantity', { exact: true }).fill('5');
      await buyerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('25.00');
      await selectOptionContaining(buyerPage, 'Supplier', 'Cup Wholesaler');
      await buyerPage.getByRole('button', { name: 'Create purchase request' }).click();

      await selectOptionContaining(buyerPage, 'Purchase request', 'requested · 5');
      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(managerPage, 'Purchase request', 'requested · 5');
      await managerPage.getByRole('button', { name: 'Approve request' }).click();
      await expect(managerPage.getByRole('button', { name: 'Approve request' })).toBeDisabled();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(buyerPage, 'Purchase request', 'approved · 5');
      await buyerPage.getByRole('button', { name: 'Issue purchase order' }).click();

      await selectOptionContaining(buyerPage, 'Purchase order', '0 / 5 received');
      await buyerPage.getByRole('button', { name: 'Receive against purchase order' }).click();
      await expect(buyerPage.getByLabel('Stock balance', { exact: true })).toContainText('Paper Cup · 5 available');

      await buyerPage.getByLabel('Stock operation', { exact: true }).selectOption('supplier_return');
      await selectOptionContaining(buyerPage, 'Source stock balance', 'Paper Cup · Main Bar');
      await selectOptionContaining(buyerPage, 'Original receiving report', '5 units');
      await buyerPage.getByLabel('Stock operation business date').fill(MANILA_DATE);
      await buyerPage.getByLabel('Stock operation reason').fill('Damaged cup sleeve return');
      await buyerPage.getByRole('button', { name: 'Request stock operation' }).click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await managerPage.getByRole('button', { name: 'Approve stock operation' }).first().click();

      await buyerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await buyerPage.getByRole('button', { name: 'Post approved stock operation' }).first().click();
      await expect(buyerPage.getByText('Server-confirmed operation')).toBeVisible();

      const cupQty = querySql(`SELECT quantity::text||'|'||value_centavos FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Paper Cup';`);
      expect(cupQty).toBe('0.000000|0');
      const lossCount = querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND posting_type='stock_count_loss';`);
      expect(lossCount).toBe('1');
    } finally {
      await Promise.all([buyerCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ17 [Pure UI Manager Cancel/Approve + API Drawer Intent & Exchange Cancel]: Drawer Operation Intent/Cancel, Exchange Cancel/Approval & Shift Close', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 }, storageState: path.join(SESSIONS_DIR, 'b2-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b2-manager.json') });

    try {
      await Promise.all([attachStaticOperationalBundle(cashierCtx), attachStaticOperationalBundle(managerCtx)]);
      const cashierPage = await openPage(cashierCtx);
      const managerPage = await openPage(managerCtx);

      // 1. Manager approves Drop ₱20.00 in #/owner UI -> Cashier records drawer-operation-intent -> Manager cancels pending movement in #/owner UI.
      await managerPage.goto(`${BASE_URL}/#/owner`);
      const drawerRev = managerPage.getByRole('region', { name: 'Independent drawer movement review' });
      await drawerRev.getByLabel('Movement kind').selectOption('Drop');
      await drawerRev.getByLabel('Movement amount (PHP)').fill('20.00');
      await drawerRev.getByLabel('Movement review reason').fill('Safe drop test');
      await drawerRev.getByRole('button', { name: 'Approve movement' }).first().click();
      await expect(managerPage.getByText('Server-confirmed operation')).toBeVisible();

      const approvals = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/approvals`)).json();
      const opApproval = approvals.find((a: any) => a.action === 'cash-operation');
      const shift1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();

      const intentOp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'drawer-operation-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift1.shiftId, terminalId: shift1.terminalId, epoch: shift1.epoch, version: shift1.version },
          operationId: opApproval.operationId,
          kind: 'Drop',
          amountCentavos: 2000,
          approvalId: opApproval.approvalId,
          reason: 'Safe drop test',
        },
      });
      expect(intentOp.status).toBe(200);

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await drawerRev.getByLabel('Movement review reason').fill('No cash moved');
      await drawerRev.getByRole('button', { name: 'Cancel pending movement' }).click();
      await expect(drawerRev.getByRole('button', { name: 'Cancel pending movement' })).toBeHidden();

      // 2. Confirm order, begin cash-intent (Pending), approve-exchange-cancel -> exchange-cancel -> approve_void -> void-unpaid -> close shift.
      const menu = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const latte = menu.find((m: any) => m.description === 'Matcha Latte');
      const shift2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const saleId = randomUuid();
      const confCart = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-cart', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift2.shiftId, terminalId: shift2.terminalId, epoch: shift2.epoch, version: shift2.version },
          saleId,
          lines: [{ variantId: latte.variantId, revision: latte.revisionId, quantity: 1 }],
        },
      });
      expect(confCart.status).toBe(200);

      const shift3 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orderRow = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const exId = randomUuid();
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift3.shiftId, terminalId: shift3.terminalId, epoch: shift3.epoch, version: shift3.version },
          saleId,
          saleVersion: orderRow.version,
          exchangeId: exId,
          receivedCentavos: 15000,
        },
      });

      const cancelAppId = randomUuid();
      const appCancel = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'approve-exchange-cancel', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { shiftId: shift3.shiftId, saleId, exchangeId: exId, approvalId: cancelAppId, reason: 'No cash collected' },
      });
      expect(appCancel.status).toBe(200);

      const shift4 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const execCancel = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'exchange-cancel', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift4.shiftId, terminalId: shift4.terminalId, epoch: shift4.epoch, version: shift4.version },
          saleId,
          saleVersion: orderRow.version,
          exchangeId: exId,
          approvalId: cancelAppId,
          reason: 'No cash collected',
        },
      });
      expect(execCancel.status).toBe(200);

      const voidAppId = randomUuid();
      const orderAfterCancel = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'approve_void', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId, saleVersion: orderAfterCancel.version, exchangeId: '00000000-0000-0000-0000-000000000000', approvalId: voidAppId, reason: 'Cancel unpaid order' },
      });
      const shift5 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const voidUnpaid = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'void-unpaid', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift5.shiftId, terminalId: shift5.terminalId, epoch: shift5.epoch, version: shift5.version },
          saleId,
          saleVersion: orderAfterCancel.version,
          approvalId: voidAppId,
          reason: 'Cancel unpaid order',
        },
      });
      expect(voidUnpaid.status).toBe(200);

      // Expected drawer cash = ₱100 float + ₱120 (VQ14) = ₱220.00
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Actual counted cash (PHP)').fill('220.00');
      await cashierPage.getByRole('button', { name: 'Submit blind count' }).click();
      await expect(cashierPage.getByText('Count submitted.')).toBeVisible();
      await cashierPage.getByLabel('Close reason').fill('Exact count close after cancelled drop & exchange');
      await cashierPage.getByRole('button', { name: 'Close drawer' }).click();
      await expect(cashierPage.getByText('No current shift (server confirmed).')).toBeVisible();
    } finally {
      await Promise.all([cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ18 [API Security/SoD Matrix]: Self-Approval & Same-Session Refusals Across Sales, ERP, and Workforce', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b2-owner.json') });
    const comboCtx = await browser.newContext({ ignoreHTTPSErrors: true });

    try {
      await attachStaticOperationalBundle(ownerCtx);
      await attachStaticOperationalBundle(comboCtx);
      const ownerPage = await openPage(ownerCtx);
      const comboPage = await openPage(comboCtx);

      await loginViaUi(comboPage, 'b2-combo', OPERATOR_PASSWORD);

      // Revoke prior terminal credential (shift is closed) and pair b2-combo on B2 Counter 1.
      await ownerPage.goto(`${BASE_URL}/#/devices`);
      await expect(ownerPage.getByRole('heading', { name: 'Issue named device' })).toBeVisible();
      await expect(ownerPage.getByText('Loading device records…')).toBeHidden();
      const revokeBtns = ownerPage.getByRole('button', { name: 'Revoke device' });
      while ((await revokeBtns.count()) > 0) {
        await revokeBtns.first().click();
        await expect(ownerPage.getByText('Device revoked by server.')).toBeVisible();
      }
      await issueAndPairViaUi(ownerPage, comboPage, 'B2 Combo (b2-combo)', 'B2 Counter 1', 'Combo Device');

      const regs = await (await comboCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/registers`)).json();
      const reg = regs[0];
      const shiftId = randomUuid();
      await postBusinessApi(comboCtx, BRANCH_ID, 'sales', 'open', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { shiftId, drawerId: reg.drawerId, terminalId: reg.terminalId, openingCentavos: 10000 },
      });

      // 1. Self-approval refusal on approve-cash-operation on own shift
      const s1 = await (await comboCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const selfCashOp = await postBusinessApi(comboCtx, BRANCH_ID, 'sales', 'approve-cash-operation', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { shiftId, shiftVersion: s1.version, operationId: randomUuid(), kind: 'Drop', amountCentavos: 1000, approvalId: randomUuid(), reason: 'Self approve' },
      });
      expect([403, 409]).toContain(selfCashOp.status);

      // 2. Self-approval refusal on approve-close on own shift count
      await postBusinessApi(comboCtx, BRANCH_ID, 'sales', 'count', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { custody: { shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version }, actualCentavos: 9900 },
      });
      const s2 = await (await comboCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const selfApproveClose = await postBusinessApi(comboCtx, BRANCH_ID, 'sales', 'approve-close', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { shiftId, countVersion: s2.version, approvalId: randomUuid(), reason: 'Self close approval' },
      });
      expect([403, 409]).toContain(selfApproveClose.status);

      // 3. Self-approval refusal on ERP approve-purchase
      const stockRows = await (await comboCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/stock`)).json();
      const parties = await (await ownerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/parties`)).json();
      const prId = randomUuid();
      await postBusinessApi(comboCtx, BRANCH_ID, 'erp', 'purchase-request', {
        key: randomUuid(),
        command: {
          sourceId: randomUuid(),
          requestId: prId,
          supplierId: parties[0].partyId,
          key: { locationId: stockRows[0].locationId, itemId: stockRows[0].itemId },
          quantity: 1,
          approvedCeilingCentavos: 100,
        },
      });
      const selfApprovePr = await postBusinessApi(comboCtx, BRANCH_ID, 'erp', 'approve-purchase', {
        key: randomUuid(),
        command: { sourceId: randomUuid(), requestId: prId, expectedVersion: 0 },
      });
      expect([403, 409]).toContain(selfApprovePr.status);

      // 4. Self-approval refusal on ERP approve-stock-operation
      const stockOpId = randomUuid();
      await postBusinessApi(comboCtx, BRANCH_ID, 'erp', 'request-stock-operation', {
        key: randomUuid(),
        command: {
          sourceId: randomUuid(),
          requestId: stockOpId,
          approvalId: randomUuid(),
          kind: 'waste',
          key: { locationId: stockRows[0].locationId, itemId: stockRows[0].itemId },
          expectedVersion: stockRows[0].version,
          quantity: 1,
          destinationLocationId: null,
          expectedDestinationVersion: null,
          receiptId: null,
          businessDate: MANILA_DATE,
          reason: 'Self waste test',
        },
      });
      const selfApproveStock = await postBusinessApi(comboCtx, BRANCH_ID, 'erp', 'approve-stock-operation', {
        key: randomUuid(),
        command: {
          sourceId: randomUuid(),
          requesterId: querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b2-combo';`),
          command: {
            sourceId: randomUuid(),
            requestId: stockOpId,
            approvalId: randomUuid(),
            kind: 'waste',
            key: { locationId: stockRows[0].locationId, itemId: stockRows[0].itemId },
            expectedVersion: stockRows[0].version,
            quantity: 1,
            destinationLocationId: null,
            expectedDestinationVersion: null,
            receiptId: null,
            businessDate: MANILA_DATE,
            reason: 'Self waste test',
          },
        },
      });
      expect([403, 409]).toContain(selfApproveStock.status);

      // 5. Self-approval refusal on People correction-decide
      const comboActorId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b2-combo';`);
      await postBusinessApi(comboCtx, BRANCH_ID, 'people', 'employee-save', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { employeeId: randomUuid(), actorId: comboActorId, employeeCode: 'EMP-COMBO', displayName: 'B2 Combo', active: true, expectedVersion: null },
      });
      const attId = randomUuid();
      await postBusinessApi(comboCtx, BRANCH_ID, 'people', 'clock-in', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { attendanceId: attId },
      });
      await postBusinessApi(comboCtx, BRANCH_ID, 'people', 'clock-out', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { attendanceId: attId },
      });
      const corrId = randomUuid();
      const twoHrsAgo = new Date(Date.now() - 120 * 60_000).toISOString();
      const oneHrAgo = new Date(Date.now() - 60 * 60_000).toISOString();
      await postBusinessApi(comboCtx, BRANCH_ID, 'people', 'correction-request', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { correctionId: corrId, attendanceId: attId, proposedIn: twoHrsAgo, proposedOut: oneHrAgo, reason: 'Self correction' },
      });
      const selfApproveCorr = await postBusinessApi(comboCtx, BRANCH_ID, 'people', 'correction-decide', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { correctionId: corrId, approved: true, reason: 'Self approve' },
      });
      expect([403, 409]).toContain(selfApproveCorr.status);

      const snap = queryDbSnapshot();
      expect(snap.unbalancedJournalCount).toBe(0);
      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq18-sod-oracle.json'),
        JSON.stringify({
          selfCashOpStatus: selfCashOp.status,
          selfApproveCloseStatus: selfApproveClose.status,
          selfApprovePrStatus: selfApprovePr.status,
          selfApproveStockStatus: selfApproveStock.status,
          selfApproveCorrStatus: selfApproveCorr.status,
          unbalancedJournalCount: snap.unbalancedJournalCount,
        }, null, 2),
        'utf-8',
      );
    } finally {
      await Promise.all([ownerCtx.close(), comboCtx.close()]);
    }
  });

  test('VQ15 [Static-Assisted Pure UI Dispatch/Fail/Recover + API Delivery Confirm/Deliver]: Delivery Lifecycle, Failure & Supervised Recovery', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, storageState: path.join(SESSIONS_DIR, 'b2-owner.json') });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 }, storageState: path.join(SESSIONS_DIR, 'b2-cashier.json') });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b2-kitchen.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b2-manager.json') });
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
      const kitchenPage = await openPage(kitchenCtx);
      const managerPage = await openPage(managerCtx);
      const driverPage = await openPage(driverCtx);

      await loginViaUi(driverPage, 'b2-driver', OPERATOR_PASSWORD);
      const cashierPage = await openPage(cashierCtx);
      // Create B2 Counter 2 so VQ15 runs on its own isolated shift/terminal.
      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await expect(ownerPage.getByRole('heading', { name: 'Register configuration' })).toBeVisible();
      await ownerPage.getByLabel('Register label').fill('B2 Counter 2');
      await expect(ownerPage.getByRole('button', { name: 'Create register' })).toBeEnabled();
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B2 Counter 2' })).toBeVisible({ timeout: 10_000 });
      await issueAndPairViaUi(ownerPage, cashierPage, 'B2 Cashier (b2-cashier)', 'B2 Counter 2', 'B2 Delivery Tablet');
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('50.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      // 1. Owner publishes delivery rate (Express Rider ₱30.00) in #/fulfillment UI.
      await ownerPage.goto(`${BASE_URL}/#/fulfillment`);
      await ownerPage.getByLabel('Delivery rate name').fill('Express Rider');
      await ownerPage.getByLabel('Delivery fee (PHP)').fill('30.00');
      await ownerPage.getByRole('button', { name: 'Publish delivery rate' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Express Rider' })).toBeVisible();

      // 2. Cashier confirms delivery order (1 x Matcha Latte + ₱30.00 = ₱150.00) + cash settlement (API-assisted due to DEP-DEVICE-01).
      const rates = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/delivery-rates`)).json();
      const rate = rates.find((r: any) => r.description === 'Express Rider');
      const menu = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const latte = menu.find((m: any) => m.description === 'Matcha Latte');
      const shift1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const saleId = randomUuid();

      const confDeliv = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-delivery', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift1.shiftId, terminalId: shift1.terminalId, epoch: shift1.epoch, version: shift1.version },
          saleId,
          lines: [{ variantId: latte.variantId, revision: latte.revisionId, quantity: 1 }],
          rateRevisionId: rate.revisionId,
          recipient: 'Deliv Guest',
          contact: '09171112222',
          address: '123 Espresso Ave',
        },
      });
      expect(confDeliv.status).toBe(200);
      expect(confDeliv.body.result.totalCentavos).toBe(15000);

      const shift2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orderRow = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const exId = randomUuid();
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift2.shiftId, terminalId: shift2.terminalId, epoch: shift2.epoch, version: shift2.version },
          saleId,
          saleVersion: orderRow.version,
          exchangeId: exId,
          receivedCentavos: 15000,
        },
      });
      const shift3 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const orderRow2 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shift3.shiftId, terminalId: shift3.terminalId, epoch: shift3.epoch, version: shift3.version },
          saleId,
          saleVersion: orderRow2.version,
          exchangeId: exId,
        },
      });

      // 3. Kitchen prepares & marks Ready in #/kitchen UI.
      await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
      const kCard = kitchenPage.locator('article.station', { hasText: 'Matcha Latte × 1' }).first();
      await kCard.getByRole('button', { name: 'Accept ticket' }).click();
      await kCard.getByRole('button', { name: 'Start preparation' }).click();
      await kCard.getByRole('button', { name: 'Mark ready' }).click();
      await expect(kCard.locator('.pill', { hasText: 'Ready' })).toBeVisible();

      // 4. Manager assigns delivery to B2 Driver via #/fulfillment UI (2-step review confirmation).
      await managerPage.goto(`${BASE_URL}/#/fulfillment`);
      await selectOptionContaining(managerPage, 'Delivery assignee', 'B2 Driver (b2-driver)');
      await managerPage.getByLabel('Delivery action reason').fill('Assign to Express Rider');
      await managerPage.getByRole('button', { name: 'Assign delivery' }).first().click();
      await managerPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(managerPage.getByText('Assigned · Order Ready')).toBeVisible();

      // 5. Driver dispatches -> fails delivery in #/fulfillment UI.
      await driverPage.goto(`${BASE_URL}/#/fulfillment`);
      await driverPage.getByLabel('Delivery action reason').fill('Departing for 123 Espresso Ave');
      await driverPage.getByRole('button', { name: 'Dispatch order' }).click();
      await driverPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(driverPage.getByText('Dispatched · Order Ready')).toBeVisible();

      await driverPage.getByLabel('Delivery action reason').fill('Customer unavailable at gate');
      await driverPage.getByRole('button', { name: 'Record failed delivery' }).click();
      await driverPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(driverPage.getByText('Failed · Order Ready')).toBeVisible();

      // 6. Manager performs supervised failed-delivery recovery in #/fulfillment UI -> Driver re-dispatches & delivers.
      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await expect(managerPage.getByText('Failed · Order Ready')).toBeVisible();
      await selectOptionContaining(managerPage, 'Delivery assignee', 'B2 Driver (b2-driver)');
      await managerPage.getByLabel('Delivery action reason').fill('Goods returned intact, retry authorized');
      await managerPage.getByLabel('Return evidence reference').fill('RET-EV-001');
      await managerPage.getByLabel('Original goods independently verified returned and suitable for retry').check();
      await managerPage.getByRole('button', { name: 'Review failed delivery retry' }).click();
      await managerPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(managerPage.getByText('Assigned · Order Ready')).toBeVisible();

      await driverPage.getByRole('button', { name: 'Refresh server data' }).click();
      await driverPage.getByLabel('Delivery action reason').fill('Second delivery attempt');
      await driverPage.getByRole('button', { name: 'Dispatch order' }).click();
      await driverPage.getByRole('button', { name: 'Confirm reviewed action' }).click();
      await expect(driverPage.getByText('Dispatched · Order Ready')).toBeVisible();

      const delivRow = (await (await driverCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === saleId);
      const delivRes = await postBusinessApi(driverCtx, BRANCH_ID, 'sales', 'delivery-deliver', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { saleId, version: delivRow.version, saleVersion: delivRow.saleVersion, reason: 'Delivered to recipient' },
      });
      expect(delivRes.status).toBe(200);
      expect(querySql(`SELECT state FROM sales_delivery WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('Delivered');
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), kitchenCtx.close(), managerCtx.close(), driverCtx.close()]);
    }
  });

});
