import {test,expect,type Browser,type Page} from '../../web/node_modules/@playwright/test';
import {mkdirSync} from 'node:fs';
import {join} from 'node:path';
import {randomUUID} from 'node:crypto';

const base = process.env.CAFE_BROWSER_BASE_URL || 'https://localhost:5443';
const screenshotDir = process.env.CAFE_SCREENSHOT_DIR || '';
const ownerUser = process.env.CAFE_TEST_OWNER_USERNAME || 'cx05-owner';
const ownerPass = process.env.CAFE_TEST_OWNER_PASSWORD || 'Synthetic-CX05-owner-2026!';
const staffPass = process.env.CAFE_TEST_OPERATOR_PASSWORD || 'Synthetic-CX05-staff-2026!';

async function snap(page: Page, name: string) {
  if (!screenshotDir) return;
  mkdirSync(screenshotDir, {recursive: true});
  await page.screenshot({path: join(screenshotDir, name), fullPage: true});
}

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const {scrollWidth, innerWidth} = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }));
  expect(scrollWidth, `${label}: horizontal overflow (${scrollWidth} > ${innerWidth})`).toBeLessThanOrEqual(innerWidth);
}

async function loginUi(
  browser: Browser,
  username: string,
  password: string,
  viewport: {width: number; height: number} = {width: 1440, height: 900},
  captureLogin?: string,
) {
  const context = await browser.newContext({baseURL: base, ignoreHTTPSErrors: true, viewport});
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  page.on('dialog', d => void d.accept());
  await page.goto('/#/login');
  await expect(page.getByLabel('Username', {exact: true})).toBeVisible();
  if (captureLogin) await snap(page, captureLogin);
  await page.getByLabel('Username', {exact: true}).fill(username);
  await page.getByLabel('Password', {exact: true}).fill(password);
  const resPromise = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/login') && r.request().method() === 'POST');
  await page.getByRole('button', {name: 'Sign in', exact: true}).click();
  const res = await resPromise;
  expect(res.status(), `Login for ${username} must succeed`).toBe(200);
  await expect(page.getByRole('button', {name: 'Sign out'})).toBeEnabled();
  const workspace = username.includes('kitchen') ? 'Kitchen display'
    : username.includes('cashier') ? 'Point of sale'
    : username.includes('manager') ? 'Overview & approvals'
    : 'Overview & approvals';
  await expect(page.getByRole('heading', {name: workspace, exact: true}), `Role-first landing for ${username}`).toBeVisible();
  return {context, page};
}

async function apiPost(page: Page, path: string, body: unknown, method: 'POST' | 'PUT' = 'POST') {
  const csrfRes = await page.request.get('/api/v1/auth/csrf');
  expect(csrfRes.status()).toBe(200);
  const {token} = (await csrfRes.json()) as {token: string};
  const res = await page.request.fetch(path, {
    method,
    headers: {'Content-Type': 'application/json', 'X-CSRF-TOKEN': token},
    data: JSON.stringify(body),
  });
  return res;
}

test('CX05-05 connected desktop & tablet UX qualification, blind close, thermal queue & PDF/Excel exports', async ({browser}) => {
  test.setTimeout(300000);
  const contexts: Awaited<ReturnType<typeof loginUi>>[] = [];
  const today = new Intl.DateTimeFormat('en-CA', {timeZone: 'Asia/Manila'}).format(new Date());

  try {
    // 1. Owner Login + Overview + First-Run Setup Checklist (Desktop 1440x900)
    const owner = await loginUi(browser, ownerUser, ownerPass, {width: 1440, height: 900}, '01-login-desktop.png');
    contexts.push(owner);
    const o = owner.page;

    const branchesRes = await o.request.get('/api/v1/platform/branches');
    expect(branchesRes.status()).toBe(200);
    const branches = (await branchesRes.json()) as {branchId: string; name: string}[];
    const mainBranch = branches.find(b => b.name === 'Makati Flagship') ?? branches[0];
    expect(mainBranch).toBeTruthy();
    const branchId = mainBranch.branchId;

    // Enable sales and erp features for Makati Flagship
    for (const feat of ['sales', 'erp']) {
      const r = await apiPost(o, `/api/v1/platform/branches/${branchId}/iam/features/${feat}`, {enabled: true}, 'PUT');
      expect(r.status()).toBe(204);
    }

    // Seed named staff roles & users via real IAM API (idempotent across re-runs)
    const iamRes = await o.request.get(`/api/v1/platform/branches/${branchId}/iam`);
    expect(iamRes.status()).toBe(200);
    const iamState = (await iamRes.json()) as {members: {actorId: string; username: string}[]};

    async function ensureUser(username: string, displayName: string, grants: [string, string][]) {
      if (iamState.members.some(m => m.username === username)) return;
      const roleId = randomUUID();
      const rr = await apiPost(o, `/api/v1/platform/branches/${branchId}/iam/roles/${roleId}`, {
        name: `${username}-role`,
        permissions: grants.map(([feature, action]) => ({feature, action})),
      }, 'PUT');
      expect(rr.status()).toBe(204);
      const ur = await apiPost(o, `/api/v1/platform/branches/${branchId}/iam/users`, {
        username,
        displayName,
        password: staffPass,
        roleId,
      }, 'POST');
      expect(ur.status()).toBe(204);
    }

    await ensureUser('cx05-cashier', 'Maria Cashier', [
      ...['menu.read', 'shift.read', 'orders.read', 'open', 'confirm', 'confirm-cart', 'cash-intent', 'cash-complete', 'fulfill', 'blind-view', 'count', 'close'].map(a => ['sales', a] as [string, string]),
      ['platform', 'device.pair'],
    ]);
    await ensureUser('cx05-kitchen', 'Ken Kitchen', [
      ...['kitchen.read', 'kitchen-ack', 'prepare', 'ready'].map(a => ['sales', a] as [string, string]),
      ['platform', 'outbox.read'],
    ]);
    await ensureUser('cx05-manager', 'Ana Manager', [
      ['sales', 'close-review'],
      ['sales', 'approve-close'],
      ['sales', 'report.read'],
      ['sales', 'register.manage'],
    ]);

    // Reload owner so enabled sales/erp features take effect
    await o.goto('/#/owner');
    await o.reload();
    if (branches.length > 1) {
      await o.getByLabel('Choose authorized branch').selectOption(branchId);
    }
    await expect(o.getByRole('tab', {name: /Approvals queue/})).toBeVisible();
    await assertNoHorizontalOverflow(o, 'Owner overview desktop');
    await snap(o, '02-owner-overview-desktop.png');

    // Visit #/setup -> verify Nairis UX-01 permission-filtered onboarding checklist
    await o.goto('/#/setup');
    await expect(o.getByRole('heading', {name: 'Branch setup checklist'})).toBeVisible();
    await assertNoHorizontalOverflow(o, 'Setup guide desktop');
    await snap(o, '03-setup-guide-desktop.png');

    // Seed standard cafe CoA, open accounting month, register, fixed opening float policy, location, item, stock balance, receipt, and menu variant via real qualification API
    const qRoot = `/api/v1/qualification/branches/${branchId}`;
    const setupId = randomUUID();
    expect((await apiPost(o, `${qRoot}/erp/standard-accounting-provision`, {
      key: randomUUID(), command: {sourceId: setupId, setupId, reason: 'CX05 standard cafe CoA'},
    })).status()).toBe(200);
    const periodId = randomUUID();
    const [yr, mo] = today.split('-').map(Number);
    await apiPost(o, `${qRoot}/erp/monthly-period-open`, {
      key: randomUUID(), command: {sourceId: periodId, periodId, year: yr, month: mo, reason: 'CX05 open current month'},
    });

    const regAdminRes = await o.request.get(`${qRoot}/sales/register-admin`);
    expect(regAdminRes.status()).toBe(200);
    const regAdmin = (await regAdminRes.json()) as {qualificationTerminalId: string};
    const terminalId = regAdmin.qualificationTerminalId;
    const drawerId = randomUUID();
    expect((await apiPost(o, `${qRoot}/sales/registers/${drawerId}`, {
      sourceId: randomUUID(), key: randomUUID(), terminalId, enabled: true, label: 'Front Counter 01',
    }, 'PUT')).status()).toBe(200);
    const floatRev = randomUUID();
    expect((await apiPost(o, `${qRoot}/erp/opening-float-policy`, {
      key: randomUUID(), command: {sourceId: floatRev, revisionId: floatRev, drawerId, expectedRevisionId: null, amountCentavos: 100000, enabled: true, reason: 'CX05 fixed float', fundingMode: 'FixedFloat', allowAdditionalFunding: false},
    })).status()).toBe(200);

    const locId = randomUUID();
    const itemId = randomUUID();
    const variantId = randomUUID();
    const revId = randomUUID();
    expect((await apiPost(o, `${qRoot}/erp/location`, {
      key: randomUUID(), command: {sourceId: randomUUID(), locationId: locId, name: 'Main Bar', active: true, expectedVersion: null},
    })).status()).toBe(200);
    expect((await apiPost(o, `${qRoot}/erp/item`, {
      key: randomUUID(), command: {sourceId: randomUUID(), itemId, name: 'House Espresso Beans', baseUnit: 'each', active: true, expectedVersion: null},
    })).status()).toBe(200);
    expect((await apiPost(o, `${qRoot}/erp/stock-key`, {
      key: randomUUID(), command: {sourceId: randomUUID(), key: {locationId: locId, itemId}},
    })).status()).toBe(200);
    expect((await apiPost(o, `${qRoot}/erp/receive`, {
      key: randomUUID(), command: {sourceId: randomUUID(), key: {locationId: locId, itemId}, quantity: 20, costCentavos: 100000, expectedVersion: 0, businessDate: today},
    })).status()).toBe(200);
    expect((await apiPost(o, `${qRoot}/erp/catalog-variant`, {
      key: randomUUID(), command: {sourceId: revId, variantId, expectedRevisionId: null, revisionId: revId, description: 'Iced Spanish Latte', unitCentavos: 18000, key: {locationId: locId, itemId}, unitsPerItem: 1, enabled: true},
    })).status()).toBe(200);
    const polRev = randomUUID();
    expect((await apiPost(o, `${qRoot}/erp/channel-policy`, {
      key: randomUUID(), command: {sourceId: polRev, variantId, revisionId: polRev, expectedRevisionId: null, counterEnabled: true, dineInEnabled: true, takeoutEnabled: true, deliveryEnabled: true, kitchenStation: 'BAR'},
    })).status()).toBe(200);

    // Pair named device for cx05-cashier via Owner Devices UI
    await o.goto('/#/devices');
    await expect(o.getByRole('heading', {name: 'Issue named device'})).toBeVisible();
    await o.getByRole('combobox', {name: 'Device operator', exact: true}).selectOption({label: 'Maria Cashier (cx05-cashier)'});
    await o.getByRole('combobox', {name: 'Enabled terminal', exact: true}).selectOption({index: 1});
    await o.getByLabel('Device label').fill('Front Counter Tablet');
    await o.getByRole('button', {name: 'Issue pairing credential'}).click();
    const issuedCred = o.getByLabel('Issued pairing credential');
    await expect(issuedCred).toBeVisible();
    const pairingToken = await issuedCred.inputValue();

    // 2. Tablet Portrait (768x1024): Multi-Branch Inline BranchPicker + Overlay Drawer + Escape Dismiss
    const tabletOwner = await loginUi(browser, ownerUser, ownerPass, {width: 768, height: 1024});
    contexts.push(tabletOwner);
    const t = tabletOwner.page;
    await expect(t.getByLabel('Choose authorized branch')).toBeVisible();
    await assertNoHorizontalOverflow(t, 'Tablet branch picker 768px');
    await snap(t, '04-tablet-branch-picker.png');

    await t.getByLabel('Choose authorized branch').selectOption(branchId);
    await expect(t.getByRole('tab', {name: /Approvals queue/})).toBeVisible();

    // Open mobile/tablet overlay drawer & test Escape key dismiss + focus restore
    const menuBtn = t.getByRole('button', {name: 'Open navigation menu'});
    await menuBtn.click();
    await expect(t.locator('aside#navigation.open')).toBeVisible();
    await t.waitForTimeout(250);
    await snap(t, '05-tablet-drawer-open.png');
    await t.keyboard.press('Escape');
    await expect(t.locator('aside#navigation.open')).toHaveCount(0);
    await expect(menuBtn).toBeFocused();

    // Manager desktop session for variance review
    const manager = await loginUi(browser, 'cx05-manager', staffPass, {width: 1440, height: 900});
    contexts.push(manager);
    const m = manager.page;

    // 3. Cashier POS Journey (Tablet Landscape 1024x768)
    const cashier = await loginUi(browser, 'cx05-cashier', staffPass, {width: 1024, height: 768});
    contexts.push(cashier);
    const p = cashier.page;
    // Role-first navigation: cashier must NOT see Users & roles or Inventory & receiving
    await expect(p.getByRole('link', {name: /Users & roles/})).toHaveCount(0);
    await expect(p.getByRole('link', {name: /Inventory & receiving/})).toHaveCount(0);

    // Pair cashier browser device
    await p.goto('/#/devices');
    await p.getByLabel('Pairing credential', {exact: true}).fill(pairingToken);
    await p.getByRole('button', {name: 'Pair device', exact: true}).click();
    await expect(p.getByText('Device pairing confirmed by server.', {exact: true})).toBeVisible();

    // Go to #/pos -> auto-lands on Shift & Blind Count with 5-step Shift lifecycle
    await p.goto('/#/pos');
    await expect(p.getByRole('list', {name: 'Shift lifecycle'})).toBeVisible();
    await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();

    // Inline decimal validation check (Nairis UX-02)
    await p.getByLabel('Opening cash counted (PHP)').fill('abc');
    await expect(p.locator('.field-error')).toBeVisible();
    await expect(p.getByRole('button', {name: 'Open shift', exact: true})).toBeDisabled();
    await p.getByLabel('Opening cash counted (PHP)').fill('1000.00');
    await p.getByLabel('Opening count evidence reference').fill('CX05-FLOAT-01');
    await expect(p.getByText('₱1,000.00').first()).toBeVisible();
    await p.getByRole('button', {name: 'Open shift', exact: true}).click();

    // Auto-transitions to Sell & Tender side-by-side touch POS at 1024x768!
    await expect(p.getByRole('tab', {name: /Sell & Tender/})).toHaveAttribute('aria-selected', 'true');
    await expect(p.getByText('Front Counter 01 · Open')).toBeVisible();
    await p.locator('button.product', {hasText: 'Iced Spanish Latte'}).click();
    await p.locator('button.product', {hasText: 'Iced Spanish Latte'}).click();
    await expect(p.getByRole('button', {name: /Confirm order/})).toBeEnabled();
    await assertNoHorizontalOverflow(p, 'POS Sell & Tender tablet 1024px');
    await snap(p, '06-pos-sell-tablet-1024.png');

    await p.getByRole('button', {name: /Confirm order/}).click();
    await expect(p.getByText(/Total ₱360\.00/)).toBeVisible();
    await p.getByLabel('Cash received (PHP)').fill('400.00');
    await p.getByRole('button', {name: /Record cash payment/}).click();
    await expect(p.getByRole('button', {name: /Confirm cash received/})).toBeVisible();
    await p.getByRole('button', {name: /Confirm cash received/}).click();
    await expect(p.getByText(/Paid ₱360\.00/)).toBeVisible();

    // 4. Kitchen Display (Tablet Landscape 1024x768)
    const kitchen = await loginUi(browser, 'cx05-kitchen', staffPass, {width: 1024, height: 768});
    contexts.push(kitchen);
    const k = kitchen.page;
    await k.goto('/#/kitchen');
    await expect(k.getByRole('heading', {name: /Iced Spanish Latte/}).first()).toBeVisible({timeout: 12000});
    await expect(k.locator('.kitchen-ref').first()).toBeVisible();
    await assertNoHorizontalOverflow(k, 'Kitchen display tablet 1024px');
    await snap(k, '08-kitchen-display-tablet.png');

    await k.getByRole('button', {name: 'Accept ticket'}).click();
    await k.getByRole('button', {name: 'Start preparation'}).click();
    await k.getByRole('button', {name: 'Mark ready'}).click();
    await expect(k.getByText('Awaiting cashier handoff')).toBeVisible();

    // Cashier handoff + Blind Count (expected 1360.00, counted 1355.00 -> -5.00 variance)
    await p.setViewportSize({width: 1440, height: 900});
    await p.getByRole('button', {name: 'Refresh data'}).click();
    await expect(p.getByRole('button', {name: 'Confirm handoff'})).toBeVisible({timeout: 12000});
    await p.getByRole('button', {name: 'Confirm handoff'}).click();
    await expect(p.locator('.pill.status-delivered', {hasText: 'Fulfilled'})).toBeVisible();
    await expect(p.getByText(/Total ₱360\.00/)).toBeVisible();

    await p.getByRole('tab', {name: /Shift & Blind Count/}).click();
    await p.getByLabel('Actual counted cash (PHP)').fill('1355.00');
    await expect(p.getByText('Expected', {exact: true})).toHaveCount(0);
    await snap(p, '07-pos-blind-count-desktop.png');
    await p.getByRole('button', {name: 'Submit blind count'}).click();
    await expect(p.getByText(/Count submitted/)).toBeVisible();
    // Blind count confidentiality: Expected cash must NEVER appear on cashier screen
    await expect(p.getByText('₱1,360.00')).toHaveCount(0);

    // 5. Manager Selected-Row Variance Review (Desktop 1440x900)
    await m.setViewportSize({width: 1440, height: 900});
    await m.goto('/#/owner');
    const reviewBtn = m.getByRole('button', {name: 'Review shift'}).first();
    await expect(reviewBtn).toBeVisible({timeout: 12000});
    await reviewBtn.click();
    const confirmBox = m.getByRole('region', {name: 'Confirm shift variance approval'});
    await expect(confirmBox).toBeVisible();
    await expect(confirmBox.getByText('₱1,360.00')).toBeVisible();
    await expect(confirmBox.getByText('₱1,355.00')).toBeVisible();
    await expect(confirmBox.getByText('-₱5.00', {exact: true})).toBeVisible();
    await snap(m, '09-owner-variance-review.png');

    await confirmBox.getByLabel('Approval reason for this shift').fill('Minor coin shortage verified by manager');
    await confirmBox.getByRole('button', {name: /Approve difference/}).click();
    await expect(m.getByRole('status').filter({hasText: 'approvalId:'})).toBeVisible();

    // 6. Cashier Close Drawer -> Automatic Shift-Close Summary & ORIGINAL Thermal Print Job
    await p.getByRole('button', {name: 'Refresh data'}).click();
    const closeSel = p.getByRole('combobox', {name: 'Manager approval', exact: true});
    await expect(closeSel.locator('option')).toHaveCount(2, {timeout: 12000});
    await closeSel.selectOption({index: 1});
    await p.getByRole('button', {name: 'Close drawer'}).click();
    await expect(p.getByText('No current shift (server confirmed).')).toBeVisible();

    await p.getByRole('tab', {name: /Thermal Printer/}).click();
    await expect(p.getByText('Native terminal printing unavailable', {exact: true})).toBeVisible();
    await expect(p.getByRole('heading', {name: 'Closed Shift Summaries'})).toBeVisible();
    await expect(p.getByRole('cell', {name: 'ORIGINAL', exact: true})).toBeVisible({timeout: 12000});
    await snap(p, '10-thermal-shift-close-queue.png');

    // 7. Inventory & Receiving (#/erp) — Receive stock visible immediately at top (no 11,351px scroll!)
    await o.goto('/#/erp');
    const receiveHeading = o.getByRole('heading', {name: 'Purchasing and receiving', exact: true});
    await expect(receiveHeading).toBeVisible();
    const box = await receiveHeading.boundingBox();
    expect(box && box.y < 500, `Receive stock heading must be near top (y=${box?.y})`).toBeTruthy();
    await assertNoHorizontalOverflow(o, 'ERP receive stock desktop');
    await snap(o, '11-erp-receive-top.png');

    // 8. Financial Reports (#/reports) + Real PDF & Real Excel (.xlsx) Binary Downloads + Negative Auth Check
    await o.goto('/#/reports');
    await o.getByLabel('Report period from', {exact: true}).fill(today);
    await o.getByLabel('Report period through', {exact: true}).fill(today);
    await o.getByRole('button', {name: 'Run authoritative reports', exact: true}).click();
    await expect(o.getByRole('link', {name: 'Download PDF'}).first()).toBeVisible({timeout: 12000});
    await expect(o.getByRole('link', {name: 'Download Excel (.xlsx)'}).first()).toBeVisible();
    await assertNoHorizontalOverflow(o, 'Financial reports desktop');
    await snap(o, '12-financial-reports-desktop.png');

    for (const [slug, qs] of [
      ['trial-balance', `from=${today}&through=${today}`],
      ['financial-position', `asOf=${today}`],
      ['income-statement', `from=${today}&through=${today}`],
    ]) {
      const pdfRes = await o.request.get(`${qRoot}/erp/${slug}.pdf?${qs}`);
      expect(pdfRes.status(), `${slug}.pdf HTTP 200`).toBe(200);
      expect(pdfRes.headers()['content-type']).toContain('application/pdf');
      expect(pdfRes.headers()['cache-control']).toContain('no-store');
      expect(pdfRes.headers()['x-content-type-options']).toBe('nosniff');
      const pdfBytes = await pdfRes.body();
      expect(pdfBytes.subarray(0, 8).toString('ascii')).toBe('%PDF-1.4');
      expect(pdfBytes.toString('latin1')).toContain('%%EOF');

      const xlsxRes = await o.request.get(`${qRoot}/erp/${slug}.xlsx?${qs}`);
      expect(xlsxRes.status(), `${slug}.xlsx HTTP 200`).toBe(200);
      expect(xlsxRes.headers()['content-type']).toContain('application/vnd.openxmlformats-officedocument.spreadsheetml.sheet');
      expect(xlsxRes.headers()['cache-control']).toContain('no-store');
      expect(xlsxRes.headers()['x-content-type-options']).toBe('nosniff');
      const xlsxBytes = await xlsxRes.body();
      expect(xlsxBytes[0]).toBe(0x50); // 'P'
      expect(xlsxBytes[1]).toBe(0x4b); // 'K'
      expect(xlsxBytes[2]).toBe(0x03);
      expect(xlsxBytes[3]).toBe(0x04);
    }

    // Negative authorization check: cashier (lacking journal_read) must get HTTP 403 on PDF & Excel
    expect((await p.request.get(`${qRoot}/erp/trial-balance.pdf?from=${today}&through=${today}`)).status()).toBe(403);
    expect((await p.request.get(`${qRoot}/erp/trial-balance.xlsx?from=${today}&through=${today}`)).status()).toBe(403);
  } finally {
    await Promise.allSettled(contexts.map(c => c.context.close()));
  }
});
