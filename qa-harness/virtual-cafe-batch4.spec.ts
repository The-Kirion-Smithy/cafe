import { test, expect } from '../work/w03-src/web/node_modules/@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import {
  BASE_URL,
  BRANCH_ID,
  EVIDENCE_DIR,
  MANILA_DATE,
  OWNER_USER,
  OWNER_PASSWORD,
  OPERATOR_PASSWORD,
  SESSIONS_DIR,
  attachStaticOperationalBundle,
  createRoleViaUi,
  createUserViaUi,
  ensureDirs,
  issueAndPairViaUi,
  loginViaUi,
  openPage,
  postBusinessApi,
  queryDbSnapshot,
  querySql,
  randomUuid,
  selectOptionContaining,
} from './qa-helpers';

test.describe.serial('CAFE-ERP-R1 Virtual Cafe Batch 4 Extension (VQ25-VQ29)', () => {
  test.beforeAll(() => {
    ensureDirs();
  });

  test.afterAll(() => {
    queryDbSnapshot();
  });

  test('VQ25 [Remaining Sales & Bookings Lifecycle]: Delivery-Rate-Disable + Booking Resource/Reserve/Revise/Cancel', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const hrCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
        attachStaticOperationalBundle(hrCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp', 'people']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      await createRoleViaUi(ownerPage, 'B4-Cashier', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
        ['sales', 'confirm-cart'],
        ['sales', 'confirm-delivery'],
        ['sales', 'cash-intent'],
        ['sales', 'cash-complete'],
        ['sales', 'mixed-reversal-complete'],
        ['sales', 'delivery-rates.read'],
        ['sales', 'delivery.read'],
        ['sales', 'fulfill'],
        ['sales', 'count'],
        ['sales', 'close'],
        ['people', 'attendance.self'],
      ]);
      await createRoleViaUi(ownerPage, 'B4-Manager', [
        ['sales', 'delivery-rates.read'],
        ['sales', 'delivery-rate-publish'],
        ['sales', 'delivery-rate-disable'],
        ['sales', 'delivery.read'],
        ['sales', 'delivery-assign'],
        ['sales', 'delivery-dispatch'],
        ['sales', 'delivery-fail'],
        ['sales', 'delivery-recover'],
        ['sales', 'physical-recovery-review'],
        ['sales', 'booking-resources.read'],
        ['sales', 'booking.read'],
        ['sales', 'booking-resource-save'],
        ['sales', 'booking-reserve'],
        ['sales', 'booking-revise'],
        ['sales', 'booking-cancel'],
        ['sales', 'approve_void'],
        ['sales', 'kitchen.read'],
        ['sales', 'kitchen-ack'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
        ['sales', 'fulfill'],
        ['sales', 'close-review'],
        ['sales', 'approve-close'],
        ['erp', 'journal_read'],
        ['erp', 'finance_read'],
        ['erp', 'procurement_read'],
        ['erp', 'party_read'],
        ['erp', 'stock_read'],
        ['erp', 'stock_setup'],
        ['erp', 'stock_manage'],
        ['erp', 'approve_finance'],
        ['erp', 'ap_invoice'],
        ['erp', 'catalog_read'],
        ['erp', 'catalog_write'],
        ['erp', 'party_write'],
        ['erp', 'purchase_request'],
        ['erp', 'approve_purchase'],
        ['erp', 'purchase_order'],
        ['erp', 'purchase_receive'],
        ['people', 'employee.read'],
        ['people', 'employee.manage'],
        ['people', 'attendance.manage'],
        ['people', 'attendance.approve'],
        ['people', 'incident.read'],
        ['people', 'incident.write'],
      ]);
      await createRoleViaUi(ownerPage, 'B4-HR', [
        ['people', 'employee.read'],
        ['people', 'employee.manage'],
        ['people', 'attendance.manage'],
        ['people', 'incident.read'],
        ['people', 'incident.write'],
      ]);

      await createUserViaUi(ownerPage, 'b4-cashier', 'B4 Cashier', OPERATOR_PASSWORD, 'B4-Cashier');
      await createUserViaUi(ownerPage, 'b4-manager', 'B4 Manager', OPERATOR_PASSWORD, 'B4-Manager');
      await createUserViaUi(ownerPage, 'b4-hr', 'B4 HR', OPERATOR_PASSWORD, 'B4-HR');

      // 2. Setup stock & catalog + register in UI (matching VQ19).
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByLabel('Location name').fill('Main Bar');
      await ownerPage.getByRole('button', { name: 'Save location' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Main Bar' }).first()).toBeVisible();

      await ownerPage.getByLabel('Item name').fill('Coffee Beans');
      await ownerPage.getByLabel('Base unit').selectOption('each');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Coffee Beans' }).first()).toBeVisible();

      await selectOptionContaining(ownerPage, 'Location', 'Main Bar');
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
      await ownerPage.getByLabel('Register label').fill('B4 Counter 1');
      await expect(ownerPage.getByRole('button', { name: 'Create register' })).toBeEnabled();
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'B4 Counter 1' })).toBeVisible({ timeout: 10_000 });

      const cashierPage = await openPage(cashierCtx);
      const managerPage = await openPage(managerCtx);
      const hrPage = await openPage(hrCtx);
      await loginViaUi(cashierPage, 'b4-cashier', OPERATOR_PASSWORD);
      await loginViaUi(managerPage, 'b4-manager', OPERATOR_PASSWORD);
      await loginViaUi(hrPage, 'b4-hr', OPERATOR_PASSWORD);
      await issueAndPairViaUi(ownerPage, cashierPage, 'B4 Cashier (b4-cashier)', 'B4 Counter 1', 'B4 Tablet');

      const variants = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = variants.find((v: any) => v.description === 'Americano');

      // Open shift for b4-cashier (₱100.00 float) via #/pos UI.
      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      // 1. Verify nonowner manager gets 403 on owner-only delivery-rate-publish; owner publishes & disables rate; confirm-delivery rejects disabled rate!
      const rateRevId = randomUuid();
      const nonOwnerPub = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'delivery-rate-publish', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { revisionId: rateRevId, description: 'Express B4', feeCentavos: 3500 },
      });
      expect(nonOwnerPub.status).toBe(403);

      const pubRate = await postBusinessApi(ownerCtx, BRANCH_ID, 'sales', 'delivery-rate-publish', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { revisionId: rateRevId, description: 'Express B4', feeCentavos: 3500 },
      });
      expect(pubRate.status).toBe(200);

      const disRate = await postBusinessApi(ownerCtx, BRANCH_ID, 'sales', 'delivery-rate-disable', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { revisionId: rateRevId },
      });
      expect(disRate.status).toBe(200);
      expect(disRate.body.result.enabled).toBe(false);

      const shiftNow = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const disabledDeliv = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-delivery', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shiftNow.shiftId, terminalId: shiftNow.terminalId, epoch: shiftNow.epoch, version: shiftNow.version },
          saleId: randomUuid(),
          lines: [{ variantId: americano.variantId, revision: americano.revisionId, quantity: 1 }],
          rateRevisionId: rateRevId,
          recipient: 'Disabled Rate Test',
          contact: '09170000001',
          address: '100 Disable St',
        },
      });
      expect([400, 409]).toContain(disabledDeliv.status);

      // 2. Full Bookings Lifecycle: Owner Saves Resource -> Manager Lists -> Reserves -> Lists -> Revises -> Cancels -> Double-Cancel Conflict.
      const resId = randomUuid();
      const saveRes = await postBusinessApi(ownerCtx, BRANCH_ID, 'sales', 'booking-resource-save', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { resourceId: resId, expectedVersion: null, name: 'Window Booth', kind: 'Booking', capacity: 4, enabled: true },
      });
      expect(saveRes.status).toBe(200);

      const resList = await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/booking-resources`)).json();
      expect(resList.some((r: any) => r.resourceId === resId && r.name === 'Window Booth')).toBe(true);

      const bookingId = randomUuid();
      const startsAt = new Date(Date.now() + 3600_000).toISOString();
      const endsAt = new Date(Date.now() + 7200_000).toISOString();
      const reserveRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'booking-reserve', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          bookingId,
          resourceId: resId,
          resourceVersion: 0,
          kind: 'Booking',
          customerName: 'B4 VIP Guest',
          contact: '09175551234',
          startsAt,
          endsAt,
          headcount: 2,
          location: 'Main Floor',
          notes: 'Quiet corner',
        },
      });
      expect(reserveRes.status).toBe(200);
      expect(reserveRes.body.result.state).toBe('Reserved');

      const bookings1 = await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/bookings`)).json();
      expect(bookings1.some((b: any) => b.bookingId === bookingId && b.headcount === 2)).toBe(true);

      const reviseRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'booking-revise', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          bookingId,
          version: 1,
          resourceId: resId,
          resourceVersion: 0,
          kind: 'Booking',
          customerName: 'B4 VIP Guest',
          contact: '09175551234',
          startsAt,
          endsAt,
          headcount: 4,
          location: 'Main Floor',
          notes: 'Expanded party to 4',
        },
      });
      expect(reviseRes.status).toBe(200);
      expect(reviseRes.body.result.headcount).toBe(4);
      expect(reviseRes.body.result.version).toBe(2);

      const cancelRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'booking-cancel', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { bookingId, version: 2, reason: 'Guest rescheduled' },
      });
      expect(cancelRes.status).toBe(200);
      expect(cancelRes.body.result.state).toBe('Cancelled');

      const dblCancel = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'booking-cancel', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { bookingId, version: 3, reason: 'Duplicate cancel' },
      });
      expect(dblCancel.status).toBe(409);

      // Save storage states for VQ26-VQ29.
      await Promise.all([
        ownerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b4-owner.json') }),
        cashierCtx.storageState({ path: path.join(SESSIONS_DIR, 'b4-cashier.json') }),
        managerCtx.storageState({ path: path.join(SESSIONS_DIR, 'b4-manager.json') }),
        hrCtx.storageState({ path: path.join(SESSIONS_DIR, 'b4-hr.json') }),
      ]);
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), managerCtx.close(), hrCtx.close()]);
    }
  });

  test('VQ26 [Remaining People, ERP & Reversal-Pending Reads]: Roster-Save, My-Attendance, Incident-Record, Ledger-Reconciliation, Journal-Detail & Credit-Policy', async ({ browser }) => {
    const hrCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b4-hr.json') });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });

    try {
      await Promise.all([
        attachStaticOperationalBundle(hrCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
      ]);

      // 1. Create employee record for b4-cashier, save roster, read my-attendance, record incident.
      const cashierId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b4-cashier';`);
      const empId = randomUuid();
      const empRes = await postBusinessApi(hrCtx, BRANCH_ID, 'people', 'employee-save', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { employeeId: empId, actorId: cashierId, employeeCode: 'EMP-B4-01', displayName: 'B4 Cashier', active: true, expectedVersion: null },
      });
      expect(empRes.status).toBe(200);

      const rosterRes = await postBusinessApi(hrCtx, BRANCH_ID, 'people', 'roster-save', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: {
          rosterId: randomUuid(),
          employeeId: empId,
          startsAt: new Date(Date.now() + 1800_000).toISOString(),
          endsAt: new Date(Date.now() + 30600_000).toISOString(),
          cancelled: false,
          expectedVersion: null,
        },
      });
      expect(rosterRes.status).toBe(200);

      const myAttRes = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/people/my-attendance`);
      expect(myAttRes.status()).toBe(200);

      const incRes = await postBusinessApi(hrCtx, BRANCH_ID, 'people', 'incident-record', {
        sourceId: randomUuid(),
        key: randomUuid(),
        command: { incidentId: randomUuid(), employeeId: empId, category: 'Equipment', description: 'Espresso grinder calibration check' },
      });
      expect(incRes.status).toBe(200);

      const hrPage = await openPage(hrCtx);
      await hrPage.goto(`${BASE_URL}/#/people`);
      await expect(hrPage.getByText('Espresso grinder calibration check')).toBeVisible();

      // 2. Remaining ERP & Sales read endpoints: credit-policy, ledger-reconciliation, journals/{id}, mixed-reversal-pending.
      const polRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/credit-policy`);
      expect(polRes.status()).toBe(200);

      const recRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/ledger-reconciliation`);
      expect(recRes.status()).toBe(200);

      const journals = await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/journals`)).json();
      expect(journals.length).toBeGreaterThan(0);
      const jDetailRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/journals/${journals[0].journalId}`);
      expect(jDetailRes.status()).toBe(200);
      const jDetail = await jDetailRes.json();
      expect(jDetail.header.journalId).toBe(journals[0].journalId);
      expect(jDetail.lines.length).toBeGreaterThanOrEqual(2);

      const mixPendRes = await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/mixed-reversal-pending`);
      expect(mixPendRes.status()).toBe(200);
      expect(Array.isArray(await mixPendRes.json())).toBe(true);
    } finally {
      await Promise.all([hrCtx.close(), cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ27 [Reclassified — Confirm-Cart Idempotent Replay, Dual Cash-Intent Race & Identical-Command Cash-Complete Replay]: Concurrency, Idempotency & Lost-Response Replay Oracle', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });

    try {
      const variants = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = variants.find((v: any) => v.description === 'Americano');
      const shift = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();

      // 1. Idempotent replay of confirm-cart (same sourceId + key + payload).
      const replaySource = randomUuid();
      const replayKey = randomUuid();
      const saleId = randomUuid();
      const cartPayload = {
        request: { sourceId: replaySource, key: replayKey },
        command: {
          custody: { shiftId: shift.shiftId, terminalId: shift.terminalId, epoch: shift.epoch, version: shift.version },
          saleId,
          lines: [{ variantId: americano.variantId, revision: americano.revisionId, quantity: 1 }],
        },
      };
      const c1 = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-cart', cartPayload);
      expect(c1.status).toBe(200);
      expect(c1.body.replayed).toBe(false);

      const c2 = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-cart', cartPayload);
      expect(c2.status).toBe(200);
      expect(c2.body.replayed).toBe(true);
      expect(querySql(`SELECT count(*) FROM sales_order WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('1');
      expect(querySql(`SELECT quantity::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('20.000000');
      expect(querySql(`SELECT reserved::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('1.000000');

      // 2. Concurrent dual cash-intent race on exact same saleVersion -> exactly ONE 200, ONE 409!
      const sNow = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const ord = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const exA = randomUuid();
      const exB = randomUuid();
      const [rA, rB] = await Promise.all([
        postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
          request: { sourceId: randomUuid(), key: randomUuid() },
          command: {
            custody: { shiftId: sNow.shiftId, terminalId: sNow.terminalId, epoch: sNow.epoch, version: sNow.version },
            saleId,
            saleVersion: ord.version,
            exchangeId: exA,
            receivedCentavos: 10000,
          },
        }),
        postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
          request: { sourceId: randomUuid(), key: randomUuid() },
          command: {
            custody: { shiftId: sNow.shiftId, terminalId: sNow.terminalId, epoch: sNow.epoch, version: sNow.version },
            saleId,
            saleVersion: ord.version,
            exchangeId: exB,
            receivedCentavos: 10000,
          },
        }),
      ]);
      const statuses = [rA.status, rB.status].sort((a, b) => a - b);
      expect(statuses).toEqual([200, 409]);

      // 3. Complete surviving exchange once, then replay exact same sourceId + key + payload (API lost-response replay oracle; note cold IndexedDB/UI recovery remains separate under COR-DEVICE-R1).
      const winningExchangeId = rA.status === 200 ? exA : exB;
      const sAfter = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const ordAfter = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);

      const compSource = randomUuid();
      const compKey = randomUuid();
      const compPayload = {
        request: { sourceId: compSource, key: compKey },
        command: {
          custody: { shiftId: sAfter.shiftId, terminalId: sAfter.terminalId, epoch: sAfter.epoch, version: sAfter.version },
          saleId,
          saleVersion: ordAfter.version,
          exchangeId: winningExchangeId,
        },
      };
      const comp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', compPayload);
      expect(comp.status).toBe(200);
      expect(comp.body.replayed).toBe(false);

      const compReplay = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', compPayload);
      expect(compReplay.status).toBe(200);
      expect(compReplay.body.replayed).toBe(true);
      expect(compReplay.body.result).toEqual(comp.body.result);

      expect(querySql(`SELECT state FROM sales_order WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('Confirmed');
      expect(querySql(`SELECT count(*)||'|'||COALESCE(SUM(applied_centavos),0) FROM sales_tender WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('1|10000');
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND subject_id='${saleId}';`)).toBe('1');
      expect(querySql(`SELECT count(*) FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('1');
      expect(querySql(`SELECT quantity::text||'|'||reserved::text FROM erp_stock_balance sb JOIN erp_item i USING(branch_id,item_id) WHERE sb.branch_id='${BRANCH_ID}' AND i.name='Coffee Beans';`)).toBe('20.000000|1.000000');

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq27-concurrency-replay-oracle.json'),
        JSON.stringify({
          classification: 'API confirm-cart idempotent replay + concurrent dual cash-intent race [200,409] + identical-command cash-complete replay (cold IndexedDB/UI recovery tracked separately under COR-DEVICE-R1)',
          saleId,
          winningExchangeId,
          dualIntentStatuses: statuses,
          completeFirstReplayed: comp.body.replayed,
          completeSecondReplayed: compReplay.body.replayed,
        }, null, 2),
        'utf-8',
      );
    } finally {
      await Promise.all([cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ28 [Multi-Branch Isolation & Cross-Role SoD Matrix]: Foreign Branch 403 + HR/Cashier Privilege Boundaries', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const hrCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-hr.json') });

    try {
      const foreignBranchId = '00000000-0000-0000-0000-000000000099';
      const checks = [
        (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${foreignBranchId}/sales/orders`)).status(),
        (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${foreignBranchId}/erp/journals`)).status(),
        (await hrCtx.request.get(`${BASE_URL}/api/v1/business/branches/${foreignBranchId}/people/employees`)).status(),
        (await hrCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).status(),
        (await hrCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/journals`)).status(),
        (await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'approve_void', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId: randomUuid(), expectedVersion: 1, reason: 'Self void attempt' } })).status,
        (await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'approve-close', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { shiftId: randomUuid(), approvalId: randomUuid(), reason: 'Self close attempt' } })).status,
      ];
      expect(checks).toEqual([403, 403, 403, 403, 403, 403, 403]);
    } finally {
      await Promise.all([cashierCtx.close(), hrCtx.close()]);
    }
  });

  test('VQ29 [Valid Physical Recovery Review Contract — Independent of Delivery Recovery Role]: Pending Exchange Unknown/Applied Evidence, Replay & Negatives', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });

    try {
      // 1. Seed a legitimate pending Exchange intent (1 x Americano = 10000 centavos) left in Pending state.
      const variants = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = variants.find((v: any) => v.description === 'Americano');
      const s1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const saleId = randomUuid();
      const confirmRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-cart', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s1.shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version },
          saleId,
          lines: [{ variantId: americano.variantId, revision: americano.revisionId, quantity: 1 }],
        },
      });
      expect(confirmRes.status).toBe(200);

      const s2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const ord = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const exchangeId = randomUuid();
      const intentRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s2.shiftId, terminalId: s2.terminalId, epoch: s2.epoch, version: s2.version },
          saleId,
          saleVersion: ord.version,
          exchangeId,
          receivedCentavos: 10000,
        },
      });
      expect(intentRes.status).toBe(200);

      const sPending = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const physRead = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/physical-recovery`);
      expect(physRead.status()).toBe(200);
      const physList = await physRead.json();
      expect(JSON.stringify(physList)).toContain(exchangeId);

      const journalsBefore = Number(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}';`));
      const movementsBefore = Number(querySql(`SELECT count(*) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}';`));
      const auditsBefore = Number(querySql(`SELECT count(*) FROM audit_entries WHERE "BranchId"='${BRANCH_ID}' AND "Entity"='sales.physical-recovery-evidence' AND "EntityId"='${exchangeId}';`));
      expect(auditsBefore).toBe(0);

      // 2. Positive 1: Independent manager submits valid Unknown observation (observedCashCentavos: null) -> 200, Pending, 1 audit entry, zero financial/shift delta.
      const unknownRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          shiftId: sPending.shiftId,
          shiftVersion: sPending.version,
          intentId: exchangeId,
          kind: 'Exchange',
          observation: 'Unknown',
          observedCashCentavos: null,
          evidenceReference: 'PHYS-REC-UNK-01',
          reason: 'Drawer state unverified after network drop',
        },
      });
      expect(unknownRes.status).toBe(200);
      expect(unknownRes.body.result.intentId).toBe(exchangeId);
      expect(unknownRes.body.result.state).toBe('Pending');
      expect(unknownRes.body.result.observation).toBe('Unknown');
      expect(Number(querySql(`SELECT count(*) FROM audit_entries WHERE "BranchId"='${BRANCH_ID}' AND "Entity"='sales.physical-recovery-evidence' AND "EntityId"='${exchangeId}';`))).toBe(1);
      expect(Number(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}';`))).toBe(journalsBefore);
      expect(Number(querySql(`SELECT count(*) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}';`))).toBe(movementsBefore);

      // 3. Positive 2: Independent manager submits valid Applied observation (exact 10000 centavos) + exact replay check (no duplicate audit).
      const appSource = randomUuid();
      const appKey = randomUuid();
      const appliedPayload = {
        request: { sourceId: appSource, key: appKey },
        command: {
          shiftId: sPending.shiftId,
          shiftVersion: sPending.version,
          intentId: exchangeId,
          kind: 'Exchange',
          observation: 'Applied',
          observedCashCentavos: 10000,
          evidenceReference: 'PHYS-REC-APP-01',
          reason: 'Physical drawer count confirmed 100 PHP collected',
        },
      };
      const appliedRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', appliedPayload);
      expect(appliedRes.status).toBe(200);
      expect(appliedRes.body.replayed).toBe(false);
      expect(appliedRes.body.result.state).toBe('Pending');
      expect(appliedRes.body.result.observation).toBe('Applied');
      expect(Number(querySql(`SELECT count(*) FROM audit_entries WHERE "BranchId"='${BRANCH_ID}' AND "Entity"='sales.physical-recovery-evidence' AND "EntityId"='${exchangeId}';`))).toBe(2);

      const appliedReplay = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', appliedPayload);
      expect(appliedReplay.status).toBe(200);
      expect(appliedReplay.body.replayed).toBe(true);
      expect(Number(querySql(`SELECT count(*) FROM audit_entries WHERE "BranchId"='${BRANCH_ID}' AND "Entity"='sales.physical-recovery-evidence' AND "EntityId"='${exchangeId}';`))).toBe(2);

      // 4. Negatives: wrong observed cash amount, self-review by cashier, stale shiftVersion -> all refused, zero mutation.
      const wrongAmount = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          shiftId: sPending.shiftId,
          shiftVersion: sPending.version,
          intentId: exchangeId,
          kind: 'Exchange',
          observation: 'Applied',
          observedCashCentavos: 9999,
          evidenceReference: 'PHYS-REC-BAD-AMT',
          reason: 'Mismatched cash amount must be refused',
        },
      });
      expect([400, 409]).toContain(wrongAmount.status);

      const selfReview = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'physical-recovery-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          shiftId: sPending.shiftId,
          shiftVersion: sPending.version,
          intentId: exchangeId,
          kind: 'Exchange',
          observation: 'Unknown',
          observedCashCentavos: null,
          evidenceReference: 'PHYS-REC-SELF',
          reason: 'Cashier self-review must be refused',
        },
      });
      expect([403, 409]).toContain(selfReview.status);

      const staleVersion = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          shiftId: sPending.shiftId,
          shiftVersion: Math.max(0, sPending.version - 1),
          intentId: exchangeId,
          kind: 'Exchange',
          observation: 'Unknown',
          observedCashCentavos: null,
          evidenceReference: 'PHYS-REC-STALE',
          reason: 'Stale shift version must be refused',
        },
      });
      expect(staleVersion.status).toBe(409);

      // Still Pending, zero payout/ledger/shift mutation.
      expect(Number(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}';`))).toBe(journalsBefore);
      expect(Number(querySql(`SELECT count(*) FROM sales_cash_movement WHERE branch_id='${BRANCH_ID}';`))).toBe(movementsBefore);
      expect(querySql(`SELECT state FROM sales_exchange WHERE branch_id='${BRANCH_ID}' AND exchange_id='${exchangeId}';`)).toBe('Pending');

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq29-physical-recovery-valid-oracle.json'),
        JSON.stringify({
          shiftId: sPending.shiftId,
          shiftVersion: sPending.version,
          intentId: exchangeId,
          physicalRecoveryReadStatus: physRead.status(),
          unknownStatus: unknownRes.status,
          appliedStatus: appliedRes.status,
          appliedReplayStatus: appliedReplay.status,
          appliedReplayFlag: appliedReplay.body.replayed,
          wrongAmountStatus: wrongAmount.status,
          selfReviewStatus: selfReview.status,
          staleVersionStatus: staleVersion.status,
          auditEvidenceCount: 2,
        }, null, 2),
        'utf-8',
      );

      // Cleanly complete the pending exchange so VQ31 can execute shift blind-count and close-review.
      const ordClean = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const cleanComp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: sPending.shiftId, terminalId: sPending.terminalId, epoch: sPending.epoch, version: sPending.version },
          saleId,
          saleVersion: ordClean.version,
          exchangeId,
        },
      });
      expect(cleanComp.status).toBe(200);
    } finally {
      await Promise.all([cashierCtx.close(), managerCtx.close()]);
    }
  });

  test('VQ30 [Final Reachable Allowlist Gaps]: GET erp/menu & PUT iam/members/{actorId}/role', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true });

    try {
      await attachStaticOperationalBundle(ownerCtx);
      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      const { token: csrf } = await (await ownerCtx.request.get(`${BASE_URL}/api/v1/auth/csrf`)).json();
      const headers = { 'X-CSRF-TOKEN': csrf, 'Content-Type': 'application/json' };

      // 1. GET erp/menu
      const erpMenuRes = await ownerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/menu`);
      expect(erpMenuRes.status()).toBe(200);
      const erpMenu = await erpMenuRes.json();
      expect(Array.isArray(erpMenu)).toBe(true);
      expect(erpMenu.some((m: any) => m.description === 'Americano')).toBe(true);

      // 2. PUT iam/members/{actorId}/role -> reassign b4-hr to B4-Manager role!
      const iam = await (await ownerCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/iam`)).json();
      const mgrRole = iam.roles.find((r: any) => r.name === 'B4-Manager');
      const hrMember = iam.members.find((m: any) => m.username === 'b4-hr');
      const putRole = await ownerCtx.request.put(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/iam/members/${hrMember.actorId}/role`, {
        headers,
        data: { roleId: mgrRole.roleId },
      });
      expect(putRole.status()).toBe(204);
    } finally {
      await ownerCtx.close();
    }
  });

  test('VQ31 [Four Previously Unobserved Routes — Populated Domain Oracles]: GET sales/close-review/{shiftId}, GET erp/supplier-invoices, GET erp/supplier-returns & POST /api/v1/auth/logout', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, storageState: path.join(SESSIONS_DIR, 'b4-owner.json') });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 }, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 }, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });
    const logoutCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
        attachStaticOperationalBundle(logoutCtx),
      ]);

      // 1. GET sales/close-review/{shiftId} — acknowledge & fulfill paid shift orders, cashier submits blind-count, independent manager reads close-review with exact expected/actual/variance centavos.
      const openOrders = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json();
      for (const ord of openOrders.filter((o: any) => o.state === 'Confirmed')) {
        const outboxId = querySql(`SELECT outbox_id::text FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${ord.saleId}';`);
        const ack = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'kitchen-ack', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId: ord.saleId, version: ord.version, outboxId } });
        expect(ack.status).toBe(200);
        const p = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'prepare', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId: ord.saleId, version: ack.body.result.version } });
        expect(p.status).toBe(200);
        const r = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'ready', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId: ord.saleId, version: p.body.result.version } });
        expect(r.status).toBe(200);
        const f = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'fulfill', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId: ord.saleId, version: r.body.result.version } });
        expect(f.status).toBe(200);
      }

      const shiftBeforeCount = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const countRes = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'count', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: shiftBeforeCount.shiftId, terminalId: shiftBeforeCount.terminalId, epoch: shiftBeforeCount.epoch, version: shiftBeforeCount.version },
          actualCentavos: 30000,
        },
      });
      expect(countRes.status).toBe(200);

      const closeReviewRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/close-review/${shiftBeforeCount.shiftId}`);
      expect(closeReviewRes.status()).toBe(200);
      const closeReview = await closeReviewRes.json();
      expect(closeReview.shiftId).toBe(shiftBeforeCount.shiftId);
      expect(closeReview.countVersion).toBeGreaterThanOrEqual(1);
      expect(closeReview.expectedCentavos).toBe(30000);
      expect(closeReview.actualCentavos).toBe(30000);
      expect(closeReview.varianceCentavos).toBe(0);

      // 2 & 3. Populate a real supplier invoice AND a real supplier return in #/erp UI, then assert GET erp/supplier-invoices and GET erp/supplier-returns!
      const ownerPage = await openPage(ownerCtx);
      const managerPage = await openPage(managerCtx);
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await expect(ownerPage.getByRole('heading', { name: 'Purchasing and receiving', exact: true })).toBeVisible();

      await ownerPage.getByLabel('Item name').fill('Filter Paper');
      await ownerPage.getByLabel('Base unit').selectOption('each');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await expect(ownerPage.locator('td', { hasText: 'Filter Paper' }).first()).toBeVisible();

      await selectOptionContaining(ownerPage, 'Location', 'Main Bar');
      await selectOptionContaining(ownerPage, 'Inventory item', 'Filter Paper');
      await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();

      await ownerPage.getByLabel('Party name').fill('VQ31 Supplier Co');
      await ownerPage.getByRole('button', { name: 'Save party' }).click();
      await expect(ownerPage.locator('td', { hasText: 'VQ31 Supplier Co' })).toBeVisible();

      // 2a. PO #1 -> Receive 4 units (₱16.00 = 1600 centavos) -> Match supplier invoice INV-VQ31-001.
      await selectOptionContaining(ownerPage, 'Stock balance', 'Filter Paper · 0 available');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('4');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('16.00');
      await selectOptionContaining(ownerPage, 'Supplier', 'VQ31 Supplier Co');
      await ownerPage.getByRole('button', { name: 'Create purchase request' }).click();

      await managerPage.goto(`${BASE_URL}/#/erp`);
      await selectOptionContaining(managerPage, 'Purchase request', 'requested · 4');
      await managerPage.getByRole('button', { name: 'Approve request' }).click();
      await expect(managerPage.getByRole('button', { name: 'Approve request' })).toBeDisabled();

      await ownerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(ownerPage, 'Purchase request', 'approved · 4');
      await ownerPage.getByRole('button', { name: 'Issue purchase order' }).click();
      await selectOptionContaining(ownerPage, 'Purchase order', '0 / 4 received');
      await ownerPage.getByRole('button', { name: 'Receive against purchase order' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('Filter Paper · 4 available');

      await selectOptionContaining(ownerPage, 'Receiving report', '4 units');
      await ownerPage.getByLabel('Supplier invoice reference').fill('INV-VQ31-001');
      await ownerPage.getByRole('button', { name: 'Match supplier invoice' }).click();
      await expect(ownerPage.getByText('Server-confirmed operation')).toBeVisible();

      // 2b. PO #2 -> Receive 3 units (₱12.00 = 1200 centavos) -> Request/Approve/Post supplier_return.
      await selectOptionContaining(ownerPage, 'Stock balance', 'Filter Paper · 4 available');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('3');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('12.00');
      await selectOptionContaining(ownerPage, 'Supplier', 'VQ31 Supplier Co');
      await ownerPage.getByRole('button', { name: 'Create purchase request' }).click();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(managerPage, 'Purchase request', 'requested · 3');
      await managerPage.getByRole('button', { name: 'Approve request' }).click();
      await expect(managerPage.getByRole('button', { name: 'Approve request' })).toBeDisabled();

      await ownerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await selectOptionContaining(ownerPage, 'Purchase request', 'approved · 3');
      await ownerPage.getByRole('button', { name: 'Issue purchase order' }).click();
      await selectOptionContaining(ownerPage, 'Purchase order', '0 / 3 received');
      await ownerPage.getByRole('button', { name: 'Receive against purchase order' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('Filter Paper · 7 available');

      await ownerPage.getByLabel('Stock operation', { exact: true }).selectOption('supplier_return');
      await selectOptionContaining(ownerPage, 'Source stock balance', 'Filter Paper · Main Bar');
      await selectOptionContaining(ownerPage, 'Original receiving report', '3 units');
      await ownerPage.getByLabel('Stock operation business date').fill(MANILA_DATE);
      await ownerPage.getByLabel('Stock operation reason').fill('VQ31 damaged filter box return');
      await ownerPage.getByRole('button', { name: 'Request stock operation' }).click();
      await expect(ownerPage.getByText('Server-confirmed operation')).toBeVisible();

      await managerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await managerPage.getByRole('button', { name: 'Approve stock operation' }).first().click();

      await ownerPage.getByRole('button', { name: 'Refresh server data' }).click();
      await ownerPage.getByRole('button', { name: 'Post approved stock operation' }).first().click();
      await expect(ownerPage.getByText('Server-confirmed operation')).toBeVisible();

      // Assert populated GET erp/supplier-invoices & GET erp/supplier-returns!
      const supInvRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/supplier-invoices`);
      expect(supInvRes.status()).toBe(200);
      const supInvoices = await supInvRes.json();
      expect(Array.isArray(supInvoices)).toBe(true);
      const matchedInv = supInvoices.find((i: any) => i.reference === 'INV-VQ31-001');
      expect(matchedInv).toBeTruthy();
      expect(matchedInv.principalCentavos).toBe(1600);
      expect(matchedInv.outstandingCentavos).toBe(1600);
      expect(matchedInv.journalId).toBeTruthy();

      const supRetRes = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/supplier-returns`);
      expect(supRetRes.status()).toBe(200);
      const supReturns = await supRetRes.json();
      expect(Array.isArray(supReturns)).toBe(true);
      const matchedRet = supReturns.find((r: any) => Number(r.quantity) === 3 && Number(r.costCentavos) === 1200);
      expect(matchedRet).toBeTruthy();
      expect(matchedRet.returnId).toBeTruthy();
      expect(matchedRet.receiptId).toBeTruthy();

      // 4. POST /api/v1/auth/logout — verify valid session before logout, logout invalidation, and 401 denial after logout.
      const logoutPage = await openPage(logoutCtx);
      await loginViaUi(logoutPage, 'b4-hr', OPERATOR_PASSWORD);
      const meBefore = await logoutCtx.request.get(`${BASE_URL}/api/v1/auth/session`);
      expect(meBefore.status()).toBe(200);
      const { token: logoutCsrf } = await (await logoutCtx.request.get(`${BASE_URL}/api/v1/auth/csrf`)).json();
      const logoutRes = await logoutCtx.request.post(`${BASE_URL}/api/v1/auth/logout`, {
        headers: { 'X-CSRF-TOKEN': logoutCsrf },
      });
      expect([200, 204]).toContain(logoutRes.status());

      const meAfter = await logoutCtx.request.get(`${BASE_URL}/api/v1/auth/session`);
      expect(meAfter.status()).toBe(401);
      const protectedAfter = await logoutCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`);
      expect(protectedAfter.status()).toBe(401);

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq31-unobserved-routes-oracle.json'),
        JSON.stringify({
          closeReview: { status: closeReviewRes.status(), body: closeReview },
          supplierInvoices: { status: supInvRes.status(), count: supInvoices.length, matched: matchedInv },
          supplierReturns: { status: supRetRes.status(), count: supReturns.length, matched: matchedRet },
          logout: {
            meBeforeStatus: meBefore.status(),
            logoutStatus: logoutRes.status(),
            meAfterStatus: meAfter.status(),
            protectedAfterStatus: protectedAfter.status(),
          },
        }, null, 2),
        'utf-8',
      );
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), managerCtx.close(), logoutCtx.close()]);
    }
  });
});
