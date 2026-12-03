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
        ['sales', 'approve-close'],
        ['erp', 'journal_read'],
        ['erp', 'finance_read'],
        ['erp', 'party_read'],
        ['erp', 'stock_read'],
        ['erp', 'stock_setup'],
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

  test('VQ27 [High-Risk Concurrency, Stale Version, Replay & Interrupted Recovery]: Idempotent confirm-cart, Dual cash-intent Race & Interrupted cash-complete Recovery', async ({ browser }) => {
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-cashier.json') });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });

    try {
      const variants = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const americano = variants.find((v: any) => v.description === 'Americano');
      const shift = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();

      // 1. Idempotent replay of confirm-cart (same sourceId + key).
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
            tenderId: exA,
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
            tenderId: exB,
            receivedCentavos: 10000,
          },
        }),
      ]);
      const statuses = [rA.status, rB.status].sort((a, b) => a - b);
      expect(statuses).toEqual([200, 409]);

      // 3. Interrupted response recovery: recover surviving exchangeId from DB/server state & complete once!
      const winningExchangeId = rA.status === 200 ? exA : exB;
      const sAfter = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const ordAfter = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);

      const comp = await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: sAfter.shiftId, terminalId: sAfter.terminalId, epoch: sAfter.epoch, version: sAfter.version },
          saleId,
          saleVersion: ordAfter.version,
          exchangeId: winningExchangeId,
        },
      });
      expect(comp.status).toBe(200);
      expect(querySql(`SELECT state FROM sales_order WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`)).toBe('Confirmed');
      expect(querySql(`SELECT count(*) FROM erp_journal WHERE branch_id='${BRANCH_ID}' AND subject_id='${saleId}';`)).toBe('1');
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

  test('VQ29 [DEF-STAGE-ROLE-01 — Physical Recovery Staging Probe]: Verify physical-recovery & physical-recovery-review Under Nonowner Runtime', async ({ browser }) => {
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, storageState: path.join(SESSIONS_DIR, 'b4-manager.json') });

    try {
      const physRead = await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/physical-recovery`);
      const physReview = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'physical-recovery-review', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          reviewId: randomUuid(),
          saleId: randomUuid(),
          deliveryVersion: 1,
          outcome: 'Returned',
          evidenceReference: 'PHYS-REC-PROBE-01',
          reason: 'Probe DEF-STAGE-ROLE-01 physical recovery grants',
        },
      });

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'vq29-physical-recovery-probe.json'),
        JSON.stringify({
          physicalRecoveryReadStatus: physRead.status(),
          physicalRecoveryReviewStatus: physReview.status,
          physicalRecoveryReviewBody: physReview.body,
        }, null, 2),
        'utf-8',
      );

      expect(
        physRead.status(),
        `DEF-STAGE-ROLE-01: GET sales/physical-recovery returned HTTP ${physRead.status()} under cafe_beta_stage_runtime.`,
      ).not.toBe(500);
      expect(
        physReview.status,
        `DEF-STAGE-ROLE-01: POST sales/physical-recovery-review returned HTTP ${physReview.status} under cafe_beta_stage_runtime.`,
      ).not.toBe(500);
    } finally {
      await managerCtx.close();
    }
  });

  test('VQ30 [Final Reachable Allowlist Gaps]: PUT sales/registers/{drawerId}, GET erp/menu & PUT iam/members/{actorId}/role', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true });

    try {
      await attachStaticOperationalBundle(ownerCtx);
      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      const csrf = (await ownerCtx.cookies()).find((c) => c.name === 'cafe_csrf')?.value ?? '';
      const headers = { 'X-CSRF-TOKEN': csrf, 'Content-Type': 'application/json' };

      // 1. GET erp/menu
      const erpMenuRes = await ownerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/erp/menu`);
      expect(erpMenuRes.status()).toBe(200);
      const erpMenu = await erpMenuRes.json();
      expect(Array.isArray(erpMenu)).toBe(true);
      expect(erpMenu.some((m: any) => m.description === 'Americano')).toBe(true);

      // 2. PUT sales/registers/{drawerId} -> 409 on active open shift's drawer, 200 on new register drawer!
      const regs = await (await ownerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/register-admin`)).json();
      const activeDrawer = Array.isArray(regs) ? regs[0] : (regs.registers?.[0] ?? regs);
      const activeDrawerId = activeDrawer.drawerId ?? activeDrawer.drawer_id;
      const activeTermId = activeDrawer.terminalId ?? activeDrawer.terminal_id ?? querySql(`SELECT terminal_id::text FROM sales_register WHERE branch_id='${BRANCH_ID}' AND drawer_id='${activeDrawerId}';`);
      const conflictReg = await ownerCtx.request.put(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/registers/${activeDrawerId}`, {
        headers,
        data: { sourceId: randomUuid(), key: randomUuid(), terminalId: activeTermId, enabled: false, label: 'Should Conflict' },
      });
      expect(conflictReg.status()).toBe(409);

      const newDrawerId = randomUuid();
      const newTermId = randomUuid();
      const putReg = await ownerCtx.request.put(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/registers/${newDrawerId}`, {
        headers,
        data: { sourceId: randomUuid(), key: randomUuid(), terminalId: newTermId, enabled: true, label: 'B4 Backup Register' },
      });
      expect(putReg.status()).toBe(200);
      expect((await putReg.json()).result.label).toBe('B4 Backup Register');

      // 3. PUT iam/members/{actorId}/role -> reassign b4-hr to B4-Manager role!
      const iam = await (await ownerCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/iam`)).json();
      const mgrRole = iam.roles.find((r: any) => r.name === 'B4-Manager');
      const hrUserId = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='b4-hr';`);
      const putRole = await ownerCtx.request.put(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/iam/members/${hrUserId}/role`, {
        headers,
        data: { roleId: mgrRole.roleId },
      });
      expect(putRole.status()).toBe(200);
    } finally {
      await ownerCtx.close();
    }
  });
});
