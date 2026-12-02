import { test, expect, type BrowserContext, type Page } from '../work/w03-src/web/node_modules/@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { execFileSync } from 'node:child_process';

const HARNESS_DIR = __dirname;
const ROOT_DIR = path.resolve(HARNESS_DIR, '..');
const EVIDENCE_DIR = process.env.CAFE_QA_EVIDENCE_DIR || path.join(ROOT_DIR, 'evidence', 'run-latest');
const SESSIONS_DIR = path.join(ROOT_DIR, 'runtime', 'sessions');
const DIST_DIR = process.env.CAFE_DIST_OPERATIONAL_DIR
  || path.resolve(ROOT_DIR, 'work', 'w03-src', 'web', 'dist-operational');

const BASE_URL = 'https://localhost:5443';
const BRANCH_ID = process.env.CAFE_TEST_BRANCH_ID || '';
const SECOND_BRANCH_ID = process.env.CAFE_TEST_SECOND_BRANCH_ID || '';
const MANILA_DATE = process.env.CAFE_TEST_MANILA_DATE || '';
const OWNER_USER = process.env.CAFE_TEST_OWNER_USER || 'ci-owner';
const OWNER_PASSWORD = process.env.CAFE_TEST_OWNER_PASSWORD || '';
const OPERATOR_PASSWORD = process.env.CAFE_TEST_OPERATOR_PASSWORD || '';

function ensureDirs() {
  fs.mkdirSync(EVIDENCE_DIR, { recursive: true });
  fs.mkdirSync(SESSIONS_DIR, { recursive: true });
}

function queryDbSnapshot(): any {
  const out = execFileSync('python3', [path.join(HARNESS_DIR, 'query_stage_db.py'), 'snapshot'], {
    encoding: 'utf-8',
  });
  return JSON.parse(out);
}

function controlServer(action: 'start' | 'stop' | 'status'): any {
  const out = execFileSync('python3', [path.join(HARNESS_DIR, 'control_stage_server.py'), action], {
    encoding: 'utf-8',
  });
  return JSON.parse(out);
}

/**
 * Serves ONLY verified unchanged W03 dist-operational static files (index.html and /assets/*).
 * Zero /api/*, /health/*, or /hubs/* requests are intercepted or altered; 100% traverse real HTTPS
 * to OperationalStaging Cafe.Api.dll -> cafe_beta_stage_runtime -> PostgreSQL 17.12.
 * Clearly distinguished from direct operational hosting (VQ01 retains DEP-STATIC-01 as an explicit failure).
 */
async function attachStaticOperationalBundle(context: BrowserContext): Promise<void> {
  await context.route('**/*', async (route) => {
    const req = route.request();
    const method = req.method();
    const url = new URL(req.url());
    if (
      url.origin === BASE_URL
      && (method === 'GET' || method === 'HEAD')
      && (url.pathname === '/' || url.pathname === '/index.html' || /^\/assets\/[A-Za-z0-9._-]+$/.test(url.pathname))
    ) {
      const rel = url.pathname === '/' ? 'index.html' : url.pathname.replace(/^\//, '');
      const fullPath = path.resolve(DIST_DIR, rel);
      if (fullPath.startsWith(path.resolve(DIST_DIR)) && fs.existsSync(fullPath) && fs.statSync(fullPath).isFile()) {
        const ext = path.extname(fullPath).toLowerCase();
        const contentType = ext === '.html'
          ? 'text/html; charset=utf-8'
          : ext === '.js'
            ? 'application/javascript; charset=utf-8'
            : ext === '.css'
              ? 'text/css; charset=utf-8'
              : 'application/octet-stream';
        await route.fulfill({
          status: 200,
          contentType,
          body: fs.readFileSync(fullPath),
        });
        return;
      }
    }
    await route.continue();
  });
}

async function openPage(context: BrowserContext): Promise<Page> {
  const page = await context.newPage();
  page.on('dialog', (d) => void d.accept());
  return page;
}

async function loginViaUi(page: Page, username: string, password: string): Promise<void> {
  await page.goto(`${BASE_URL}/#/login`);
  await expect(page.getByRole('heading', { name: 'Welcome to your workspace.' })).toBeVisible();
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  const loginRespPromise = page.waitForResponse(
    (r) => r.url().includes('/api/v1/auth/login') && r.request().method() === 'POST',
    { timeout: 15_000 },
  );
  await page.getByRole('button', { name: 'Sign in' }).click();
  const loginResp = await loginRespPromise;
  if (loginResp.status() !== 200) {
    const body = await loginResp.text().catch(() => '');
    throw new Error(`UI login failed for ${username}: HTTP ${loginResp.status()} ${body}`);
  }
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible({ timeout: 15_000 });
}

function escapeRegex(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

async function selectOptionContaining(page: Page, selectLabel: string, substring: string): Promise<string> {
  const select = page.getByRole('combobox', { name: selectLabel, exact: true });
  await expect(select).toBeVisible();
  let matched = '';
  await expect.poll(async () => {
    matched = await select.evaluate((el, needle) => {
      const s = el as HTMLSelectElement;
      const opt = Array.from(s.options).find((o) => o.value && o.text.includes(needle));
      return opt ? opt.value : '';
    }, substring);
    return matched;
  }, { message: `Expected option containing "${substring}" in "${selectLabel}"`, timeout: 10_000 }).not.toBe('');
  await select.selectOption(matched);
  return matched;
}

async function createRoleViaUi(page: Page, roleName: string, grants: [string, string][]): Promise<void> {
  await page.getByRole('button', { name: 'New role' }).click();
  await page.getByLabel('Role name').fill(roleName);
  for (const [feature, action] of grants) {
    const labelText = action === 'outbox.read' ? 'Read committed outbox' : action;
    const row = page.locator('form .matrix label')
      .filter({ has: page.locator(':scope > span:nth-child(1)', { hasText: new RegExp(`^${escapeRegex(feature)}$`) }) })
      .filter({ has: page.locator(':scope > span:nth-child(2)', { hasText: new RegExp(`^\\s*${escapeRegex(labelText)}\\s*$`) }) });
    await row.locator('input[type="checkbox"]').check();
  }
  await page.getByRole('button', { name: 'Create role' }).click();
  await expect(page.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
}

async function createUserViaUi(page: Page, username: string, displayName: string, password: string, roleName: string): Promise<void> {
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Display name').fill(displayName);
  await page.getByLabel('Initial password').fill(password);
  await page.getByLabel('Role', { exact: true }).selectOption({ label: roleName });
  await page.getByRole('button', { name: 'Create user' }).click();
  await expect(page.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
  await expect(page.locator('.rows strong', { hasText: displayName })).toBeVisible();
}

async function issueAndPairViaUi(
  ownerPage: Page,
  operatorPage: Page,
  operatorOptionText: string,
  terminalOptionText: string,
  deviceLabel: string,
): Promise<{ deviceId: string }> {
  await ownerPage.goto(`${BASE_URL}/#/devices`);
  await expect(ownerPage.getByRole('heading', { name: 'Issue named device' })).toBeVisible();
  await selectOptionContaining(ownerPage, 'Device operator', operatorOptionText);
  await selectOptionContaining(ownerPage, 'Enabled terminal', terminalOptionText);
  await ownerPage.getByLabel('Device label').fill(deviceLabel);
  await ownerPage.getByRole('button', { name: 'Issue pairing credential' }).click();

  const credInput = ownerPage.getByLabel('Issued pairing credential');
  await expect(credInput).toBeVisible({ timeout: 10_000 });
  const rawToken = await credInput.inputValue();
  const deviceId = rawToken.split('.')[0];
  expect(deviceId).toMatch(/^[0-9a-f-]{36}$/i);
  await ownerPage.getByRole('button', { name: 'Hide credential' }).click();

  await operatorPage.goto(`${BASE_URL}/#/devices`);
  await expect(operatorPage.getByRole('heading', { name: 'Pair this browser' })).toBeVisible();
  await operatorPage.getByLabel('Pairing credential').fill(rawToken);
  await operatorPage.getByRole('button', { name: 'Pair device' }).click();
  await expect(operatorPage.getByText('Device pairing confirmed by server.')).toBeVisible({ timeout: 10_000 });
  await expect(operatorPage.getByText('Terminal access confirmed by server.')).toBeVisible({ timeout: 10_000 });
  return { deviceId };
}

test.describe('CAFE-ERP-R1 Virtual Cafe Runtime QA (Corrective Successor)', () => {
  test.beforeAll(() => {
    ensureDirs();
    if (!BRANCH_ID || !SECOND_BRANCH_ID || !OWNER_PASSWORD || !OPERATOR_PASSWORD) {
      throw new Error('Missing CAFE_TEST_* environment variables; run via run-virtual-cafe-qa.sh');
    }
  });

  test('VQ01 [DEP-STATIC-01 — Retained Genuine Failure]: Direct unproxied GET / returns 404 on OperationalStaging', async ({ browser }) => {
    const ctx = await browser.newContext({ ignoreHTTPSErrors: true });
    const page = await openPage(ctx);
    const resp = await page.goto(`${BASE_URL}/`);
    const status = resp?.status() ?? 0;
    const body = await page.content();
    await page.screenshot({ path: path.join(EVIDENCE_DIR, 'vq01-dep-static-01-404.png'), fullPage: true });
    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq01-dep-static-01.json'),
      JSON.stringify({ url: `${BASE_URL}/`, httpStatus: status, bodyLength: body.length }, null, 2),
      'utf-8',
    );
    await ctx.close();
    expect(status, 'DEP-STATIC-01: OperationalStaging must host dist-operational at / (currently 404)').toBe(200);
  });

  test('VQ02 [Static-Assisted Pure UI]: Route & Role Matrix, Real Contract Negative Auth & Two-Branch Isolation', async ({ browser }) => {
    const ownerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
    await attachStaticOperationalBundle(ownerCtx);
    const ownerPage = await openPage(ownerCtx);

    // 1. Unauthenticated routes: #/status and #/unknown
    await ownerPage.goto(`${BASE_URL}/#/status`);
    await expect(ownerPage.getByRole('heading', { name: 'System status' })).toBeVisible();
    await ownerPage.goto(`${BASE_URL}/#/nonexistent-route`);
    await expect(ownerPage.getByText('Page not found')).toBeVisible();

    // 2. Owner sign-in via UI & persist storageState for subsequent tests (respects rate-limiting safeguards)
    await loginViaUi(ownerPage, OWNER_USER, OWNER_PASSWORD);
    await expect(ownerPage.locator('footer')).toContainText('Operational client · Online only · Delayed updates');
    await ownerCtx.storageState({ path: path.join(SESSIONS_DIR, 'owner.json') });

    // Flag unimplemented/disabled route in navigation ("First-run setup" -> Unavailable)
    const disabledSetup = ownerPage.locator('.disabled-nav', { hasText: 'First-run setup' });
    await expect(disabledSetup).toBeVisible();
    await expect(disabledSetup).toContainText('Unavailable');

    // 3. Owner enables sales & erp branch features and creates least-privilege roles and named operators via #/admin UI
    await ownerPage.goto(`${BASE_URL}/#/admin`);
    await expect(ownerPage.getByRole('heading', { name: 'Administration' })).toBeVisible();

    for (const feat of ['sales', 'erp']) {
      const box = ownerPage.getByLabel(`Enable ${feat}`);
      if (!(await box.isChecked())) {
        await box.click();
        await expect(ownerPage.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
        await expect(ownerPage.getByLabel(`Enable ${feat}`)).toBeChecked();
      }
    }

    await createRoleViaUi(ownerPage, 'VQ-Cashier', [
      ['platform', 'device.pair'],
      ['sales', 'menu.read'],
      ['sales', 'shift.read'],
      ['sales', 'orders.read'],
      ['sales', 'open'],
      ['sales', 'confirm'],
      ['sales', 'confirm-cart'],
      ['sales', 'cash-intent'],
      ['sales', 'cash-complete'],
      ['sales', 'fulfill'],
      ['sales', 'blind-view'],
      ['sales', 'count'],
      ['sales', 'close'],
    ]);
    await createRoleViaUi(ownerPage, 'VQ-Kitchen', [
      ['sales', 'kitchen.read'],
      ['sales', 'kitchen-ack'],
      ['sales', 'prepare'],
      ['sales', 'ready'],
    ]);
    await createRoleViaUi(ownerPage, 'VQ-Manager', [
      ['sales', 'close-review'],
      ['sales', 'approve-close'],
      ['erp', 'stock_read'],
      ['erp', 'party_read'],
      ['erp', 'procurement_read'],
      ['erp', 'approve_purchase'],
      ['erp', 'approve_finance'],
    ]);

    await createUserViaUi(ownerPage, 'vq-cashier-a', 'Cashier Alpha', OPERATOR_PASSWORD, 'VQ-Cashier');
    await createUserViaUi(ownerPage, 'vq-cashier-b', 'Cashier Beta', OPERATOR_PASSWORD, 'VQ-Cashier');
    await createUserViaUi(ownerPage, 'vq-kitchen', 'Kitchen Lead', OPERATOR_PASSWORD, 'VQ-Kitchen');
    await createUserViaUi(ownerPage, 'vq-manager', 'Shift Manager', OPERATOR_PASSWORD, 'VQ-Manager');

    await ownerPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq02-owner-admin-roles-users.png'), fullPage: true });

    // 4. Negative authorization & real Two-Branch Isolation: Cashier A in independent context
    const cashierCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    await attachStaticOperationalBundle(cashierCtx);
    const cashierPage = await openPage(cashierCtx);
    await loginViaUi(cashierPage, 'vq-cashier-a', OPERATOR_PASSWORD);
    await cashierCtx.storageState({ path: path.join(SESSIONS_DIR, 'cashier-a.json') });

    await cashierPage.goto(`${BASE_URL}/#/admin`);
    await expect(cashierPage.getByText('Access denied')).toBeVisible();
    await cashierPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq02-cashier-admin-denied.png'), fullPage: true });

    // Save kitchen & manager session fixtures BEFORE negative-auth assertions so VQ04/VQ05/VQ07 are fully decoupled from VQ02 assertions
    const kitchenCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    await attachStaticOperationalBundle(kitchenCtx);
    const kitchenPage = await openPage(kitchenCtx);
    await loginViaUi(kitchenPage, 'vq-kitchen', OPERATOR_PASSWORD);
    await kitchenCtx.storageState({ path: path.join(SESSIONS_DIR, 'kitchen.json') });

    const managerCtx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
    await attachStaticOperationalBundle(managerCtx);
    const managerPage = await openPage(managerCtx);
    await loginViaUi(managerPage, 'vq-manager', OPERATOR_PASSWORD);
    await managerCtx.storageState({ path: path.join(SESSIONS_DIR, 'manager.json') });
    await managerCtx.close();

    // Real IAM & Sales contract paths + real populated Two-Branch Isolation
    // Verify Branch 1 sales/menu is HTTP 200 (route exists & authorized), while Branch 2 sales/menu is HTTP 403 (cross-branch denied)
    const isolationProbes = await cashierPage.evaluate(async ({ branchId, secondBranchId }) => {
      const r0 = await fetch(`/api/v1/business/branches/${branchId}/sales/menu`);
      const r1 = await fetch(`/api/v1/platform/branches/${branchId}/iam`);
      const r2 = await fetch(`/api/v1/business/branches/${secondBranchId}/sales/menu`);
      const r3 = await fetch(`/api/v1/platform/branches/${secondBranchId}/iam`);
      return {
        ownBranchSalesMenuStatus: r0.status,
        ownBranchIamStatus: r1.status,
        secondBranchSalesMenuStatus: r2.status,
        secondBranchIamStatus: r3.status,
      };
    }, { branchId: BRANCH_ID, secondBranchId: SECOND_BRANCH_ID });

    expect(isolationProbes.ownBranchSalesMenuStatus).toBe(200);
    expect(isolationProbes.ownBranchIamStatus).toBe(403);
    expect(isolationProbes.secondBranchSalesMenuStatus).toBe(403);
    expect(isolationProbes.secondBranchIamStatus).toBe(403);

    // 5. Negative authorization: Kitchen UI checks
    await kitchenPage.goto(`${BASE_URL}/#/admin`);
    await expect(kitchenPage.getByText('Access denied')).toBeVisible();
    await expect(kitchenPage.locator('.disabled-nav', { hasText: 'Point of sale' })).toBeVisible();

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq02-route-role-matrix.json'),
      JSON.stringify({
        branchId: BRANCH_ID,
        secondBranchId: SECOND_BRANCH_ID,
        unauthenticatedStatusReachable: true,
        unknownRouteSafe: true,
        firstRunSetupFlaggedUnavailable: true,
        cashierAdminUiDenied: true,
        kitchenAdminUiDenied: true,
        kitchenPosDisabled: true,
        isolationProbes,
      }, null, 2),
      'utf-8',
    );

    await kitchenCtx.close();
    await cashierCtx.close();
    await ownerCtx.close();
  });

  test('VQ03 [Static-Assisted Pure UI + Nonempty DB Oracle]: Owner ERP Stock Receipt, Catalog, Register & Balanced Journal', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    await attachStaticOperationalBundle(ownerCtx);
    const ownerPage = await openPage(ownerCtx);

    // 1. Provision ERP stock location, item, initial stock receipt (10 units @ ₱1.00 = ₱10.00 = 1000 centavos), and catalog item (₱100.00) via #/erp UI
    await ownerPage.goto(`${BASE_URL}/#/erp`);
    await expect(ownerPage.getByRole('heading', { name: 'Locations and ingredients' })).toBeVisible();

    await ownerPage.getByLabel('Location name').fill('Main Bar Stock');
    await ownerPage.getByRole('button', { name: 'Save location' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Main Bar Stock' }).first()).toBeVisible();

    await ownerPage.getByLabel('Item name').fill('Synthetic Espresso Beans');
    await ownerPage.getByLabel('Base unit').selectOption('each');
    await ownerPage.getByRole('button', { name: 'Save item' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Synthetic Espresso Beans' }).first()).toBeVisible();

    await selectOptionContaining(ownerPage, 'Location', 'Main Bar Stock');
    await selectOptionContaining(ownerPage, 'Inventory item', 'Synthetic Espresso Beans');
    await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
    await expect(ownerPage.getByLabel('Stock balance', { exact: true }).locator('option')).toHaveCount(2);

    await selectOptionContaining(ownerPage, 'Stock balance', 'Synthetic Espresso Beans');
    await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
    await ownerPage.getByLabel('Quantity', { exact: true }).fill('10');
    await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('10.00');
    await ownerPage.getByRole('button', { name: 'Receive stock' }).click();
    await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('10 available');

    await selectOptionContaining(ownerPage, 'Stock balance', 'Synthetic Espresso Beans · 10 available');
    await ownerPage.getByLabel('Product description').fill('Synthetic Coffee');
    await ownerPage.getByLabel('Unit price (PHP)').fill('100.00');
    await ownerPage.getByLabel('Stock units per item').fill('1');
    await ownerPage.getByRole('button', { name: 'Save catalog revision' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Synthetic Coffee' })).toBeVisible();
    await ownerPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq03-owner-erp-populated.png'), fullPage: true });

    // 2. Create register via #/owner UI
    await ownerPage.goto(`${BASE_URL}/#/owner`);
    await expect(ownerPage.getByRole('heading', { name: 'Register configuration' })).toBeVisible();
    await ownerPage.getByLabel('Register label').fill('Cafe Counter 1');
    await ownerPage.getByRole('button', { name: 'Create register' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Cafe Counter 1' })).toBeVisible();
    await ownerPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq03-owner-register-created.png'), fullPage: true });

    // 3. Nonempty deterministic PostgreSQL 17.12 financial & stock reconciliation
    const snap = queryDbSnapshot();
    expect(snap.stockBalances.length).toBeGreaterThanOrEqual(1);
    expect(snap.stockBalances[0].quantity).toBe('10.000000');
    expect(Number(snap.stockBalances[0].value_centavos)).toBe(1000);

    expect(snap.journals.length).toBeGreaterThanOrEqual(1);
    const receiptJournal = snap.journals.find((j: any) => j.posting_type === 'inventory_receipt');
    expect(receiptJournal, 'Expected nonempty inventory_receipt journal in PostgreSQL 17.12').toBeTruthy();
    expect(Number(receiptJournal.debit_centavos)).toBe(1000);
    expect(Number(receiptJournal.credit_centavos)).toBe(1000);
    expect(snap.unbalancedJournalCount).toBe(0);

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq03-erp-nonempty-reconciliation.json'),
      JSON.stringify({
        stockBalances: snap.stockBalances,
        journals: snap.journals,
        unbalancedJournalCount: snap.unbalancedJournalCount,
      }, null, 2),
      'utf-8',
    );

    await ownerCtx.close();
  });

  test('VQ04 [DEP-DEVICE-01 — Retained Genuine Failure]: Real UI Device Pairing, Shift Open, Order Confirm, Pay-Before-Prep & Cash Intent Block', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    const cashierCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'cashier-a.json'),
    });
    const kitchenCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'kitchen.json'),
    });
    await Promise.all([
      attachStaticOperationalBundle(ownerCtx),
      attachStaticOperationalBundle(cashierCtx),
      attachStaticOperationalBundle(kitchenCtx),
    ]);

    const [ownerPage, cashierPage, kitchenPage] = await Promise.all([
      openPage(ownerCtx),
      openPage(cashierCtx),
      openPage(kitchenCtx),
    ]);

    // 1. Real UI device pairing for vq-cashier-a
    await issueAndPairViaUi(ownerPage, cashierPage, 'Cashier Alpha (vq-cashier-a)', 'Cafe Counter 1', 'Counter Tablet A');

    // 2. Real UI shift open (₱100.00 float) and 2x Synthetic Coffee (₱200.00) order confirmation
    await cashierPage.goto(`${BASE_URL}/#/pos`);
    await expect(cashierPage.getByText('No current shift (server confirmed).')).toBeVisible();
    await cashierPage.getByLabel('Opening cash (PHP)').fill('100.00');
    await cashierPage.getByRole('button', { name: 'Open shift' }).click();
    await expect(cashierPage.locator('.scope-summary strong', { hasText: 'Open' })).toBeVisible();

    await cashierPage.locator('button.product', { hasText: 'Synthetic Coffee' }).click();
    await cashierPage.getByLabel('Quantity', { exact: true }).fill('2');
    await cashierPage.getByRole('button', { name: 'Add to cart' }).click();
    await expect(cashierPage.getByText('Estimated cart total:')).toContainText('₱200.00');
    await cashierPage.getByRole('button', { name: 'Confirm multi-item cart' }).click();
    await expect(cashierPage.getByText('Confirmed · Total ₱200.00 · Confirmed payment ₱0.00')).toBeVisible();

    // 3. Kitchen verifies pay-before-prep: unpaid confirmed order does NOT enter kitchen queue
    await kitchenPage.goto(`${BASE_URL}/#/kitchen`);
    await expect(kitchenPage.getByText('No qualified tickets returned.')).toBeVisible();

    // 4. Probe real /api/v1/platform/branches/{branch}/devices/current payload and verify persisted state before retained DEP-DEVICE-01 failure
    const deviceCurrentProbe = await cashierPage.evaluate(async (branchId) => {
      const r = await fetch(`/api/v1/platform/branches/${branchId}/devices/current`);
      const text = await r.text();
      let json: any = null;
      try { json = JSON.parse(text); } catch {}
      return { status: r.status, body: json ?? text };
    }, BRANCH_ID);

    const snap = queryDbSnapshot();
    expect(snap.shifts.length).toBeGreaterThanOrEqual(1);
    expect(snap.shifts[0].state).toBe('Open');
    expect(Number(snap.shifts[0].opening_centavos)).toBe(10000);
    expect(snap.orders.length).toBeGreaterThanOrEqual(1);
    expect(snap.orders[0].state).toBe('Confirmed');
    expect(snap.tenders.length).toBe(0);
    expect(snap.tickets.length).toBe(0);

    await cashierPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq04-pos-order-confirmed-dep-device-01.png'), fullPage: true });
    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq04-dep-device-01.json'),
      JSON.stringify({
        deviceCurrentProbe,
        persistedShift: snap.shifts[0],
        persistedOrder: snap.orders[0],
        tendersCount: snap.tenders.length,
        ticketsCount: snap.tickets.length,
      }, null, 2),
      'utf-8',
    );

    await Promise.all([kitchenCtx.close(), cashierCtx.close(), ownerCtx.close()]);

    // Genuine retained failure: GET /devices/current omits authoritative deviceId
    expect(
      deviceCurrentProbe.body && typeof deviceCurrentProbe.body === 'object' && 'deviceId' in deviceCurrentProbe.body,
      `DEP-DEVICE-01: /devices/current returned HTTP ${deviceCurrentProbe.status} without authoritative deviceId: ${JSON.stringify(deviceCurrentProbe.body)}`,
    ).toBe(true);
  });

  test('VQ05 [Concurrent Business Actions]: Multi-Role Concurrent Operations & Nonempty DB Integrity', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    const cashierCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'cashier-a.json'),
    });
    const kitchenCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'kitchen.json'),
    });
    const managerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'manager.json'),
    });

    await Promise.all([
      attachStaticOperationalBundle(ownerCtx),
      attachStaticOperationalBundle(cashierCtx),
      attachStaticOperationalBundle(kitchenCtx),
      attachStaticOperationalBundle(managerCtx),
    ]);

    const [ownerPage, cashierPage, kitchenPage, managerPage] = await Promise.all([
      openPage(ownerCtx),
      openPage(cashierCtx),
      openPage(kitchenCtx),
      openPage(managerCtx),
    ]);

    // Concurrent business workspace operations across 4 independent roles (fully decoupled from VQ04 shift state)
    await Promise.all([
      ownerPage.goto(`${BASE_URL}/#/erp`),
      managerPage.goto(`${BASE_URL}/#/reports`),
      kitchenPage.goto(`${BASE_URL}/#/kitchen`),
      cashierPage.goto(`${BASE_URL}/#/pos`),
    ]);

    await expect(ownerPage.getByRole('heading', { name: 'Locations and ingredients' })).toBeVisible();

    // Owner creates an independent stock item & balance (Synthetic Oat Milk) and executes a real concurrent ERP stock receipt
    // (8 units @ ₱16.00 total = 1600 centavos) while Manager/Kitchen/Cashier actively reload/read
    await ownerPage.getByLabel('Item name').fill('Synthetic Oat Milk');
    await ownerPage.getByLabel('Base unit').selectOption('each');
    await ownerPage.getByRole('button', { name: 'Save item' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Synthetic Oat Milk' }).first()).toBeVisible();

    await selectOptionContaining(ownerPage, 'Location', 'Main Bar Stock');
    await selectOptionContaining(ownerPage, 'Inventory item', 'Synthetic Oat Milk');
    await ownerPage.getByRole('button', { name: 'Create stock balance' }).click();
    await expect(ownerPage.getByLabel('Stock balance', { exact: true }).locator('option')).toHaveCount(3);

    await selectOptionContaining(ownerPage, 'Stock balance', 'Synthetic Oat Milk');
    await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
    await ownerPage.getByLabel('Quantity', { exact: true }).fill('8');
    await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('16.00');
    await Promise.all([
      ownerPage.getByRole('button', { name: 'Receive stock' }).click(),
      managerPage.reload(),
      kitchenPage.reload(),
      cashierPage.reload(),
    ]);
    await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('Synthetic Oat Milk · 8 available');

    await Promise.all([
      expect(ownerPage.locator('.top-status')).toContainText('Owner Operator'),
      expect(managerPage.locator('.top-status')).toContainText('Shift Manager'),
      expect(kitchenPage.getByText('No qualified tickets returned.')).toBeVisible(),
      expect(cashierPage.locator('.top-status')).toContainText('Cashier Alpha'),
    ]);

    // Exact reservation-aware reconciliation across BOTH independent stock balances and balanced journals
    const snap = queryDbSnapshot();
    expect(snap.activeSessions).toBeGreaterThanOrEqual(4);
    expect(snap.stockBalances.length).toBe(2);

    const beansBal = snap.stockBalances.find((sb: any) => Number(sb.value_centavos) === 1000);
    const milkBal = snap.stockBalances.find((sb: any) => Number(sb.value_centavos) === 1600);
    expect(beansBal, 'Expected Synthetic Espresso Beans stock balance (1000 centavos)').toBeTruthy();
    expect(milkBal, 'Expected Synthetic Oat Milk independent stock balance (1600 centavos)').toBeTruthy();

    // Physical, reserved, and available reconciliation
    const beansPhysical = Number(beansBal.quantity);
    const beansReserved = Number(beansBal.reserved);
    const beansAvailable = beansPhysical - beansReserved;
    expect(beansPhysical).toBe(10);
    expect(beansReserved).toBe(2);
    expect(beansAvailable).toBe(8);

    const milkPhysical = Number(milkBal.quantity);
    const milkReserved = Number(milkBal.reserved);
    const milkAvailable = milkPhysical - milkReserved;
    expect(milkPhysical).toBe(8);
    expect(milkReserved).toBe(0);
    expect(milkAvailable).toBe(8);

    const receiptJournals = snap.journals.filter((j: any) => j.posting_type === 'inventory_receipt');
    expect(receiptJournals.length).toBe(2);
    const totalReceiptDebits = receiptJournals.reduce((acc: number, j: any) => acc + Number(j.debit_centavos), 0);
    const totalReceiptCredits = receiptJournals.reduce((acc: number, j: any) => acc + Number(j.credit_centavos), 0);
    expect(totalReceiptDebits).toBe(2600);
    expect(totalReceiptCredits).toBe(2600);
    expect(snap.unbalancedJournalCount).toBe(0);

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq05-concurrent-business-oracle.json'),
      JSON.stringify({
        concurrentRolesVerified: ['owner', 'manager', 'kitchen', 'cashier'],
        concurrentMutation: 'Independent Synthetic Oat Milk stock receipt (+8 units, +1600 centavos) during concurrent multi-role reads',
        activeSessions: snap.activeSessions,
        reconciliation: {
          espressoBeans: { physical: beansPhysical, reserved: beansReserved, available: beansAvailable, valueCentavos: 1000 },
          oatMilk: { physical: milkPhysical, reserved: milkReserved, available: milkAvailable, valueCentavos: 1600 },
          inventoryReceiptJournalCount: receiptJournals.length,
          totalReceiptDebits,
          totalReceiptCredits,
          unbalancedJournalCount: snap.unbalancedJournalCount,
        },
      }, null, 2),
      'utf-8',
    );

    await Promise.all([ownerCtx.close(), managerCtx.close(), kitchenCtx.close(), cashierCtx.close()]);
  });

  test('VQ06 [DEP-SYNC-01 — Retained Genuine Failure]: Authenticated Client Sync Protocol (CSRF + Negotiate & Outbox)', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1280, height: 800 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    await attachStaticOperationalBundle(ownerCtx);
    const ownerPage = await openPage(ownerCtx);
    await ownerPage.goto(`${BASE_URL}/#/owner`);
    await expect(ownerPage.getByRole('button', { name: 'Sign out' })).toBeVisible();

    const footerText = await ownerPage.locator('footer').innerText();
    // Execute actual authenticated client protocol: fetch CSRF token first, then POST /hubs/platform/negotiate with X-CSRF-TOKEN + GET outbox
    const syncProbes = await ownerPage.evaluate(async (branchId) => {
      const csrfResp = await fetch('/api/v1/auth/csrf', { credentials: 'same-origin' });
      const csrfJson = await csrfResp.json().catch(() => ({}));
      const token = csrfJson?.token || '';

      const negotiate = await fetch('/hubs/platform/negotiate?negotiateVersion=1', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'X-CSRF-TOKEN': token, Accept: 'application/json' },
      });
      const negotiateBody = await negotiate.text().catch(() => '');

      const outbox = await fetch(`/api/v1/platform/outbox/${branchId}?after=0`, {
        credentials: 'same-origin',
        headers: { Accept: 'application/json' },
      });
      const outboxBody = await outbox.text().catch(() => '');

      return {
        csrfStatus: csrfResp.status,
        csrfPresent: Boolean(token),
        negotiateStatus: negotiate.status,
        negotiateBody: negotiateBody.slice(0, 300),
        outboxStatus: outbox.status,
        outboxBody: outboxBody.slice(0, 300),
      };
    }, BRANCH_ID);

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq06-dep-sync-01.json'),
      JSON.stringify({ footerText, syncProbes }, null, 2),
      'utf-8',
    );

    await ownerCtx.close();

    // Genuine retained failure: sync mounts are not registered on OperationalStaging (true 404 with valid CSRF)
    expect(syncProbes.csrfStatus).toBe(200);
    expect(syncProbes.negotiateStatus, `DEP-SYNC-01: /hubs/platform/negotiate returned HTTP ${syncProbes.negotiateStatus}`).toBe(200);
    expect(syncProbes.outboxStatus, `DEP-SYNC-01: /api/v1/platform/outbox returned HTTP ${syncProbes.outboxStatus}`).toBe(200);
  });

  test('VQ07 [Static-Assisted Pure UI + Real Server Restart]: Desktop & Mobile Responsiveness, Offline Isolation & Restart Recovery', async ({ browser }) => {
    const desktopCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    const mobileCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 390, height: 844 },
      storageState: path.join(SESSIONS_DIR, 'manager.json'),
    });
    await Promise.all([
      attachStaticOperationalBundle(desktopCtx),
      attachStaticOperationalBundle(mobileCtx),
    ]);

    const [desktopPage, mobilePage] = await Promise.all([
      openPage(desktopCtx),
      openPage(mobileCtx),
    ]);

    await desktopPage.goto(`${BASE_URL}/#/owner`);
    await mobilePage.goto(`${BASE_URL}/#/owner`);

    await expect(desktopPage.getByRole('heading', { name: 'Overview' })).toBeVisible();
    await expect(mobilePage.getByRole('heading', { name: 'Overview' })).toBeVisible();
    await expect(mobilePage.locator('button.menu')).toBeVisible();

    await desktopPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq07-owner-desktop-1440x900.png'), fullPage: true });
    await mobilePage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq07-manager-mobile-390x844.png'), fullPage: true });

    // Mobile offline isolation: set mobile offline while desktop remains online
    await mobileCtx.setOffline(true);
    const mobileOfflineErr = await mobilePage.evaluate(async () => {
      try {
        await fetch('/health/ready');
        return false;
      } catch {
        return true;
      }
    });
    expect(mobileOfflineErr).toBe(true);

    const desktopOnlineStatus = await desktopPage.evaluate(async () => (await fetch('/health/ready')).status);
    expect(desktopOnlineStatus).toBe(200);
    await mobileCtx.setOffline(false);

    // Real OS process termination & restart of OperationalStaging Cafe.Api.dll
    const beforeStatus = controlServer('status');
    const stopRes = controlServer('stop');
    expect(stopRes.portOpen).toBe(false);

    const duringOutage = await desktopPage.evaluate(async () => {
      try {
        await fetch('/health/ready');
        return 'reachable';
      } catch {
        return 'unreachable';
      }
    });
    expect(duringOutage).toBe('unreachable');

    const startRes = controlServer('start');
    expect(startRes.ready?.status).toBe('ready');
    expect(String(startRes.pid)).not.toBe(String(beforeStatus.pidFile));

    // Session & workspace recover without re-login (same CAFE_STAGE_KEYS & PG17)
    await desktopPage.reload();
    await expect(desktopPage.getByRole('button', { name: 'Sign out' })).toBeVisible({ timeout: 15_000 });
    await desktopPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq07-owner-recovered-after-restart.png'), fullPage: true });

    const finalSnap = queryDbSnapshot();
    expect(finalSnap.stockBalances.length).toBeGreaterThanOrEqual(1);
    expect(finalSnap.journals.length).toBeGreaterThanOrEqual(1);
    expect(finalSnap.unbalancedJournalCount).toBe(0);

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq07-restart-recovery-oracle.json'),
      JSON.stringify({
        beforePid: beforeStatus.pidFile,
        afterPid: startRes.pid,
        mobileOfflineIsolated: mobileOfflineErr,
        desktopOnlineDuringMobileOffline: desktopOnlineStatus === 200,
        outageDetected: duringOutage === 'unreachable',
        recoveredWithoutRelogin: true,
        stockBalanceCount: finalSnap.stockBalances.length,
        journalCount: finalSnap.journals.length,
        unbalancedJournalCount: finalSnap.unbalancedJournalCount,
      }, null, 2),
      'utf-8',
    );

    await mobileCtx.close();
    await desktopCtx.close();
  });

  test('VQ08 [Static-Assisted Pure UI + Nonempty Accounting Oracle]: End-to-End Procurement, Receiving, AP Invoice & Supplier Settlement', async ({ browser }) => {
    const ownerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'owner.json'),
    });
    await attachStaticOperationalBundle(ownerCtx);
    const ownerPage = await openPage(ownerCtx);

    await ownerPage.goto(`${BASE_URL}/#/erp`);
    await expect(ownerPage.getByRole('heading', { name: 'Purchasing and receiving', exact: true })).toBeVisible();

    // 1. Create Supplier party via UI
    await ownerPage.getByLabel('Party name').fill('Synthetic Roaster Co');
    const supplierBox = ownerPage.getByRole('checkbox', { name: 'Supplier' });
    if (!(await supplierBox.isChecked())) {
      await supplierBox.check();
    }
    await ownerPage.getByRole('button', { name: 'Save party' }).click();
    await expect(ownerPage.locator('td', { hasText: 'Synthetic Roaster Co' }).first()).toBeVisible({ timeout: 10_000 });

    // 2. Select Synthetic Oat Milk, 4 units @ ₱8.00 (800 centavos) & execute full PR -> Approve -> PO -> Receive -> Match Invoice -> Settle
    await selectOptionContaining(ownerPage, 'Stock balance', 'Synthetic Oat Milk');
    await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
    await ownerPage.getByLabel('Quantity', { exact: true }).fill('4');
    await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('8.00');

    await selectOptionContaining(ownerPage, 'Supplier', 'Synthetic Roaster Co');
    await ownerPage.getByRole('button', { name: 'Create purchase request' }).click();
    await selectOptionContaining(ownerPage, 'Purchase request', 'requested · 4');

    // 2b. Independent Segregation-of-Duties approval by Shift Manager (requester cannot self-approve)
    const managerCtx = await browser.newContext({
      ignoreHTTPSErrors: true,
      viewport: { width: 1440, height: 900 },
      storageState: path.join(SESSIONS_DIR, 'manager.json'),
    });
    await attachStaticOperationalBundle(managerCtx);
    const managerPage = await openPage(managerCtx);
    await managerPage.goto(`${BASE_URL}/#/erp`);
    await expect(managerPage.getByRole('heading', { name: 'Purchasing and receiving', exact: true })).toBeVisible();
    await selectOptionContaining(managerPage, 'Purchase request', 'requested · 4');
    await managerPage.getByRole('button', { name: 'Approve request' }).click();
    await selectOptionContaining(managerPage, 'Purchase request', 'approved · 4');
    await managerCtx.close();

    // 2c. Owner reloads ERP workspace and completes PO -> Receiving -> AP Invoice -> Settlement
    await ownerPage.reload();
    await expect(ownerPage.getByRole('heading', { name: 'Purchasing and receiving', exact: true })).toBeVisible();
    await selectOptionContaining(ownerPage, 'Stock balance', 'Synthetic Oat Milk');
    await ownerPage.getByLabel('Business date', { exact: true }).fill(MANILA_DATE);
    await ownerPage.getByLabel('Quantity', { exact: true }).fill('4');
    await ownerPage.getByLabel('Total cost / amount (PHP)', { exact: true }).fill('8.00');
    await selectOptionContaining(ownerPage, 'Purchase request', 'approved · 4');

    await ownerPage.getByRole('button', { name: 'Issue purchase order' }).click();
    await selectOptionContaining(ownerPage, 'Purchase order', '0 / 4 received');

    await ownerPage.getByRole('button', { name: 'Receive against purchase order' }).click();
    await expect(ownerPage.getByLabel('Stock balance', { exact: true })).toContainText('Synthetic Oat Milk · 12 available', { timeout: 10_000 });

    await selectOptionContaining(ownerPage, 'Receiving report', '4 units');
    await ownerPage.getByLabel('Supplier invoice reference').fill('INV-VQ08-001');
    await ownerPage.getByRole('button', { name: 'Match supplier invoice' }).click();

    await selectOptionContaining(ownerPage, 'Open document', 'AP ·');
    await ownerPage.getByRole('button', { name: 'Record supplier settlement' }).click();
    await ownerPage.screenshot({ path: path.join(EVIDENCE_DIR, 'vq08-procurement-ap-settled.png'), fullPage: true });

    // 3. Deterministic PostgreSQL 17.12 stock, payable balance & accounting journal reconciliation
    const snap = queryDbSnapshot();
    const milkBal = snap.stockBalances.find((sb: any) => Number(sb.value_centavos) === 2400);
    expect(milkBal, 'Expected Synthetic Oat Milk stock balance updated to 12 units / 2400 centavos').toBeTruthy();
    expect(Number(milkBal.quantity)).toBe(12);
    expect(Number(milkBal.reserved)).toBe(0);

    const apDocs = (snap.openDocuments || []).filter((d: any) => d.kind === 'AP');
    expect(apDocs.length).toBeGreaterThanOrEqual(1);
    expect(Number(apDocs[0].principal_centavos)).toBe(800);
    expect(Number(apDocs[0].outstanding_centavos)).toBe(0);

    const apInvoiceJournals = snap.journals.filter((j: any) => j.posting_type === 'ap_invoice');
    const apPaymentJournals = snap.journals.filter((j: any) => j.posting_type === 'ap_payment');
    expect(apInvoiceJournals.length).toBeGreaterThanOrEqual(1);
    expect(apPaymentJournals.length).toBeGreaterThanOrEqual(1);
    expect(Number(apInvoiceJournals[0].debit_centavos)).toBe(800);
    expect(Number(apInvoiceJournals[0].credit_centavos)).toBe(800);
    expect(Number(apPaymentJournals[0].debit_centavos)).toBe(800);
    expect(Number(apPaymentJournals[0].credit_centavos)).toBe(800);
    expect(snap.unbalancedJournalCount).toBe(0);

    fs.writeFileSync(
      path.join(EVIDENCE_DIR, 'vq08-procurement-accounting-oracle.json'),
      JSON.stringify({
        supplier: 'Synthetic Roaster Co',
        approver: 'vq-manager',
        invoiceRef: 'INV-VQ08-001',
        oatMilkBalance: milkBal,
        apOpenDocument: apDocs[0],
        apInvoiceJournal: apInvoiceJournals[0],
        apPaymentJournal: apPaymentJournals[0],
        totalJournals: snap.journals.length,
        unbalancedJournalCount: snap.unbalancedJournalCount,
      }, null, 2),
      'utf-8',
    );

    await ownerCtx.close();
  });
});
