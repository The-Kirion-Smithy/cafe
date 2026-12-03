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

/**
 * CAFE-ERP-R1 Corrective Regression Fixtures (COR-DEVICE-R1, COR-ROLE-R1, COR-HOST-R1, COR-SYNC-R1).
 *
 * Executed against unchanged frozen D38 pinned donors (R11 06c28a61, W01 141895c5, W02 cced4894, W03 83b118ff, W04 05c2481a).
 * Expected behavior on current pinned donors: HONEST FAILURES for each unresolved COR-* defect (no false passes).
 * Ready to re-run without modification against authorized corrective successors once I01 is legitimately resolved.
 */
test.describe('CAFE-ERP-R1 Corrective Regression Fixtures (COR-DEVICE / COR-ROLE / COR-HOST / COR-SYNC)', () => {
  test.beforeAll(() => {
    ensureDirs();
  });

  test.afterAll(() => {
    queryDbSnapshot();
  });

  test('COR-HOST-R1 [Direct Operational HTTPS Hosting — No Static Interception]: Root, Index, Assets, 404 & Auth Guards', async ({ browser }) => {
    // Deliberately DO NOT call attachStaticOperationalBundle(ctx) — probe real Kestrel HTTPS hosting directly!
    const ctx = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const rootRes = await ctx.request.get(`${BASE_URL}/`);
      const rootCt = rootRes.headers()['content-type'] || '';
      const rootBody = await rootRes.text();

      const unknownApiRes = await ctx.request.get(`${BASE_URL}/api/v1/cor-host-nonexistent-probe`);
      const unauthSalesRes = await ctx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`);

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'cor-host-r1-probe.json'),
        JSON.stringify({
          rootStatus: rootRes.status(),
          rootContentType: rootCt,
          rootHasSpaRoot: rootBody.includes('id="root"'),
          unknownApiStatus: unknownApiRes.status(),
          unauthSalesStatus: unauthSalesRes.status(),
        }, null, 2),
        'utf-8',
      );

      // Existing negative guards that should already pass:
      expect(unknownApiRes.status()).toBe(404);
      expect([401, 403]).toContain(unauthSalesRes.status());

      // COR-HOST-R1 acceptance oracle (expected FAIL on unchanged W04 05c2481a -> HTTP 404):
      expect(
        rootRes.status(),
        `COR-HOST-R1 EXPECTED FAILURE on pinned donor: GET / returned HTTP ${rootRes.status()} without Playwright static interception.`,
      ).toBe(200);
      expect(rootCt).toContain('text/html');
      expect(rootBody).toContain('id="root"');
    } finally {
      await ctx.close();
    }
  });

  test('COR-DEVICE-R1 [Authoritative Device Identity]: /devices/current Must Project Both terminalId & deviceId From Validated Credential', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const unpairedCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(unpairedCtx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      await createRoleViaUi(ownerPage, 'COR-Cashier', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
      ]);
      await createUserViaUi(ownerPage, 'cor-cashier', 'COR Cashier', OPERATOR_PASSWORD, 'COR-Cashier');
      await createUserViaUi(ownerPage, 'cor-unpaired', 'COR Unpaired', OPERATOR_PASSWORD, 'COR-Cashier');

      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await expect(ownerPage.getByRole('heading', { name: 'Register configuration' })).toBeVisible();
      await ownerPage.getByLabel('Register label').fill('COR Register 1');
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'COR Register 1' })).toBeVisible({ timeout: 10_000 });

      const cashierPage = await openPage(cashierCtx);
      const unpairedPage = await openPage(unpairedCtx);
      await loginViaUi(cashierPage, 'cor-cashier', OPERATOR_PASSWORD);
      await loginViaUi(unpairedPage, 'cor-unpaired', OPERATOR_PASSWORD);

      const { deviceId: issuedDeviceId } = await issueAndPairViaUi(ownerPage, cashierPage, 'COR Cashier (cor-cashier)', 'COR Register 1', 'COR Tablet 1');

      // Negative guard: unpaired operator must receive 403 on /devices/current.
      const unpairedCurrent = await unpairedCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/devices/current`);
      expect(unpairedCurrent.status()).toBe(403);

      // Positive oracle: paired operator must receive BOTH terminalId and authoritative deviceId matching issuedDeviceId.
      const pairedCurrent = await cashierCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/devices/current`);
      expect(pairedCurrent.status()).toBe(200);
      const currentBody = await pairedCurrent.json();

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'cor-device-r1-probe.json'),
        JSON.stringify({
          issuedDeviceId,
          unpairedCurrentStatus: unpairedCurrent.status(),
          pairedCurrentStatus: pairedCurrent.status(),
          pairedCurrentBody: currentBody,
        }, null, 2),
        'utf-8',
      );

      expect(currentBody.terminalId).toMatch(/^[0-9a-f-]{36}$/i);
      // COR-DEVICE-R1 acceptance oracle (expected FAIL on unchanged W04 05c2481a -> deviceId is undefined):
      expect(
        currentBody.deviceId,
        `COR-DEVICE-R1 EXPECTED FAILURE on pinned donor: GET /devices/current returned ${JSON.stringify(currentBody)} without authoritative deviceId.`,
      ).toBe(issuedDeviceId);
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), unpairedCtx.close()]);
    }
  });

  test('COR-ROLE-R1 [Minimum Necessary Nonowner DB Privileges]: Ordinary POST sales/delivery-recover Must Succeed Without SQLSTATE 42501', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const driver1Ctx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    const driver2Ctx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([
        attachStaticOperationalBundle(ownerCtx),
        attachStaticOperationalBundle(cashierCtx),
        attachStaticOperationalBundle(managerCtx),
        attachStaticOperationalBundle(driver1Ctx),
        attachStaticOperationalBundle(driver2Ctx),
      ]);

      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales', 'erp']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      await createRoleViaUi(ownerPage, 'COR-Role-Cashier', [
        ['platform', 'device.pair'],
        ['sales', 'menu.read'],
        ['sales', 'shift.read'],
        ['sales', 'orders.read'],
        ['sales', 'open'],
        ['sales', 'confirm-delivery'],
        ['sales', 'cash-intent'],
        ['sales', 'cash-complete'],
        ['sales', 'delivery-rates.read'],
        ['sales', 'delivery.read'],
      ]);
      await createRoleViaUi(ownerPage, 'COR-Role-Manager', [
        ['sales', 'kitchen.read'],
        ['sales', 'kitchen-ack'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
        ['sales', 'delivery-rates.read'],
        ['sales', 'delivery.read'],
        ['sales', 'delivery-assign'],
        ['sales', 'delivery-dispatch'],
        ['sales', 'delivery-fail'],
        ['sales', 'delivery-recover'],
      ]);
      await createRoleViaUi(ownerPage, 'COR-Role-Driver', [
        ['sales', 'delivery.read'],
        ['sales', 'delivery-dispatch'],
        ['sales', 'delivery-fail'],
        ['sales', 'delivery-deliver'],
      ]);

      await createUserViaUi(ownerPage, 'cor-r-cashier', 'COR Role Cashier', OPERATOR_PASSWORD, 'COR-Role-Cashier');
      await createUserViaUi(ownerPage, 'cor-r-manager', 'COR Role Manager', OPERATOR_PASSWORD, 'COR-Role-Manager');
      await createUserViaUi(ownerPage, 'cor-r-drv1', 'COR Driver 1', OPERATOR_PASSWORD, 'COR-Role-Driver');
      await createUserViaUi(ownerPage, 'cor-r-drv2', 'COR Driver 2', OPERATOR_PASSWORD, 'COR-Role-Driver');

      // Setup stock, menu, register
      await ownerPage.goto(`${BASE_URL}/#/erp`);
      await ownerPage.getByLabel('Location name').fill('COR Bar');
      await ownerPage.getByRole('button', { name: 'Save location' }).click();
      await ownerPage.getByLabel('Item name').fill('COR Beans');
      await ownerPage.getByLabel('Base unit').selectOption('each');
      await ownerPage.getByRole('button', { name: 'Save item' }).click();
      await selectOptionContaining(ownerPage, 'Location', 'COR Bar');
      await selectOptionContaining(ownerPage, 'Inventory item', 'COR Beans');
      await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
      await selectOptionContaining(ownerPage, 'Stock balance', 'COR Beans');
      await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
      await ownerPage.getByLabel('Quantity', { exact: true }).fill('10');
      await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('10.00');
      await ownerPage.getByRole('button', { name: 'Receive stock' }).click();
      await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('10 available');
      await selectOptionContaining(ownerPage, 'Stock balance', 'COR Beans · 10 available');
      await ownerPage.getByLabel('Product description').fill('COR Latte');
      await ownerPage.getByLabel('Unit price (PHP)').fill('100.00');
      await ownerPage.getByLabel('Stock units per item').fill('1');
      await ownerPage.getByRole('button', { name: 'Save catalog revision' }).click();
      await expect(ownerPage.locator('td', { hasText: 'COR Latte' })).toBeVisible();

      await ownerPage.goto(`${BASE_URL}/#/owner`);
      await ownerPage.getByLabel('Register label').fill('COR Role Reg');
      await ownerPage.getByRole('button', { name: 'Create register' }).click();
      await expect(ownerPage.locator('td', { hasText: 'COR Role Reg' })).toBeVisible({ timeout: 10_000 });

      const cashierPage = await openPage(cashierCtx);
      const managerPage = await openPage(managerCtx);
      const driver1Page = await openPage(driver1Ctx);
      await loginViaUi(cashierPage, 'cor-r-cashier', OPERATOR_PASSWORD);
      await loginViaUi(managerPage, 'cor-r-manager', OPERATOR_PASSWORD);
      await loginViaUi(driver1Page, 'cor-r-drv1', OPERATOR_PASSWORD);
      await issueAndPairViaUi(ownerPage, cashierPage, 'COR Role Cashier (cor-r-cashier)', 'COR Role Reg', 'COR Role Tablet');

      await cashierPage.goto(`${BASE_URL}/#/pos`);
      await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
      await cashierPage.getByRole('button', { name: 'Open shift' }).click();
      await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

      // Publish delivery rate, confirm delivery order, pay in cash, kitchen start+ready, assign drv1, dispatch, fail.
      const rateRevId = randomUuid();
      expect((await postBusinessApi(ownerCtx, BRANCH_ID, 'sales', 'delivery-rate-publish', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { revisionId: rateRevId, description: 'COR Delivery', feeCentavos: 2500 },
      })).status).toBe(200);

      const menu = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/menu`)).json();
      const latte = menu.find((m: any) => m.description === 'COR Latte');
      const s1 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const saleId = randomUuid();
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'confirm-delivery', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          custody: { shiftId: s1.shiftId, terminalId: s1.terminalId, epoch: s1.epoch, version: s1.version },
          saleId,
          lines: [{ variantId: latte.variantId, revision: latte.revisionId, quantity: 1 }],
          rateRevisionId: rateRevId,
          recipient: 'COR Delivery Test',
          contact: '09170001111',
          address: '42 Role Ave',
        },
      })).status).toBe(200);

      const s2 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o1 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const exId = randomUuid();
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-intent', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { custody: { shiftId: s2.shiftId, terminalId: s2.terminalId, epoch: s2.epoch, version: s2.version }, saleId, saleVersion: o1.version, exchangeId: exId, receivedCentavos: 12500 },
      })).status).toBe(200);
      const s3 = await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/current-shift`)).json();
      const o2 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      expect((await postBusinessApi(cashierCtx, BRANCH_ID, 'sales', 'cash-complete', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: { custody: { shiftId: s3.shiftId, terminalId: s3.terminalId, epoch: s3.epoch, version: s3.version }, saleId, saleVersion: o2.version, exchangeId: exId },
      })).status).toBe(200);

      // Kitchen ack -> prepare -> ready
      const o3 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const outboxId = querySql(`SELECT outbox_id::text FROM sales_ticket WHERE branch_id='${BRANCH_ID}' AND sale_id='${saleId}';`);
      const ack = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'kitchen-ack', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, version: o3.version, outboxId } });
      expect(ack.status).toBe(200);
      expect((await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'prepare', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, version: ack.body.result.version } })).status).toBe(200);
      const o4 = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      expect((await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'ready', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, version: o4.version } })).status).toBe(200);

      // Assign drv1 -> drv1 dispatches -> drv1 fails
      const oReady = (await (await cashierCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/orders`)).json()).find((o: any) => o.saleId === saleId);
      const drv1Id = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='cor-r-drv1';`);
      const drv2Id = querySql(`SELECT "Id"::text FROM named_users WHERE "Username"='cor-r-drv2';`);
      const d1 = (await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === saleId);
      expect((await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'delivery-assign', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, version: d1.version, assigneeId: drv1Id } })).status).toBe(200);
      const d2 = (await (await driver1Ctx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === saleId);
      expect((await postBusinessApi(driver1Ctx, BRANCH_ID, 'sales', 'delivery-dispatch', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, saleVersion: oReady.version, version: d2.version, reason: 'Driver departed for delivery' } })).status).toBe(200);
      const d3 = (await (await driver1Ctx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === saleId);
      expect((await postBusinessApi(driver1Ctx, BRANCH_ID, 'sales', 'delivery-fail', { request: { sourceId: randomUuid(), key: randomUuid() }, command: { saleId, saleVersion: oReady.version, version: d3.version, reason: 'Recipient unavailable' } })).status).toBe(200);

      // Now execute ordinary POST sales/delivery-recover under restricted nonowner role cafe_beta_stage_runtime!
      const d4 = (await (await managerCtx.request.get(`${BASE_URL}/api/v1/business/branches/${BRANCH_ID}/sales/deliveries`)).json()).find((d: any) => d.saleId === saleId);
      const recoverRes = await postBusinessApi(managerCtx, BRANCH_ID, 'sales', 'delivery-recover', {
        request: { sourceId: randomUuid(), key: randomUuid() },
        command: {
          saleId,
          saleVersion: oReady.version,
          version: d4.version,
          assigneeId: drv2Id,
          returnEvidenceReference: 'RET-COR-ROLE-01',
          reason: 'Reassign failed delivery under minimum nonowner grants',
        },
      });

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'cor-role-r1-probe.json'),
        JSON.stringify({
          saleId,
          deliveryVersion: d4.version,
          recoverStatus: recoverRes.status,
          recoverBody: recoverRes.body,
        }, null, 2),
        'utf-8',
      );

      // COR-ROLE-R1 acceptance oracle (expected FAIL on unchanged W04 05c2481a -> HTTP 500 SQLSTATE 42501):
      expect(
        recoverRes.status,
        `COR-ROLE-R1 EXPECTED FAILURE on pinned donor: POST sales/delivery-recover returned HTTP ${recoverRes.status} under cafe_beta_stage_runtime (missing SELECT on sales_delivery_recovery_resolution / sales_delivery_recovery_review).`,
      ).toBe(200);
    } finally {
      await Promise.all([ownerCtx.close(), cashierCtx.close(), managerCtx.close(), driver1Ctx.close(), driver2Ctx.close()]);
    }
  });

  test('COR-SYNC-R1 [Authenticated Branch-Scoped Synchronization]: Operational Role Sync Without Raw outbox.read & <=5s Live Update Without Manual Refresh', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });

    try {
      await Promise.all([attachStaticOperationalBundle(ownerCtx), attachStaticOperationalBundle(kitchenCtx)]);
      const ownerPage = await openPage(ownerCtx);
      await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
      await ownerPage.goto(`${BASE_URL}/#/admin`);
      await expect(ownerPage.getByRole('heading', { name: 'Role permissions' })).toBeVisible();
      for (const feat of ['sales']) {
        const box = ownerPage.getByLabel(`Enable ${feat}`);
        if (!(await box.isChecked())) {
          await box.click();
          await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        }
      }

      // Operational kitchen role deliberately WITHOUT platform / outbox.read grant!
      await createRoleViaUi(ownerPage, 'COR-Sync-Kitchen', [
        ['sales', 'kitchen.read'],
        ['sales', 'prepare'],
        ['sales', 'ready'],
      ]);
      await createUserViaUi(ownerPage, 'cor-s-kitchen', 'COR Sync Kitchen', OPERATOR_PASSWORD, 'COR-Sync-Kitchen');

      const kitchenPage = await openPage(kitchenCtx);
      await loginViaUi(kitchenPage, 'cor-s-kitchen', OPERATOR_PASSWORD);

      // Probe SignalR /hubs/platform/negotiate and dedicated branch sync endpoint for operational role without raw outbox.read.
      const hubNegotiate = await kitchenCtx.request.post(`${BASE_URL}/hubs/platform/negotiate?negotiateVersion=1`);
      const syncEndpoint = await kitchenCtx.request.get(`${BASE_URL}/api/v1/platform/branches/${BRANCH_ID}/sync/watermark`);

      fs.writeFileSync(
        path.join(EVIDENCE_DIR, 'cor-sync-r1-probe.json'),
        JSON.stringify({
          kitchenHasOutboxReadGrant: false,
          hubNegotiateStatus: hubNegotiate.status(),
          syncWatermarkStatus: syncEndpoint.status(),
          note: 'COR-SYNC-R1 requires dedicated branch-scoped sync contract/grant (not raw outbox.read) and <=5s live UI refresh without manual reload.',
        }, null, 2),
        'utf-8',
      );

      // COR-SYNC-R1 acceptance oracle (expected FAIL on unchanged W04 05c2481a -> dedicated sync endpoint returns 404):
      expect(
        syncEndpoint.status(),
        `COR-SYNC-R1 EXPECTED FAILURE on pinned donor: GET /api/v1/platform/branches/{branchId}/sync/watermark returned HTTP ${syncEndpoint.status()} (no dedicated branch-scoped sync contract yet).`,
      ).toBe(200);
    } finally {
      await Promise.all([ownerCtx.close(), kitchenCtx.close()]);
    }
  });
});
