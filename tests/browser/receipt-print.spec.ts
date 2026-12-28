import fs from 'node:fs';
import path from 'node:path';
import { test, expect, type Browser, type Page } from '../../web/node_modules/@playwright/test';

const BASE = process.env.CAFE_BROWSER_BASE_URL || 'https://localhost:5443';
const OUT_DIR = process.env.CAFE_RECEIPT_PDF_OUT_DIR || path.resolve(process.cwd(), '../evidence-print-r1');
const CAPTURE_BEFORE = process.env.CAFE_PRINT_CAPTURE_BEFORE === '1';
const OWNER_USER = process.env.CAFE_TEST_OWNER_USERNAME || 'ci-owner';
const OWNER_PASS = process.env.CAFE_TEST_OWNER_PASSWORD || 'Synthetic-CI-owner-2026!';
const CASHIER_USER = process.env.CAFE_TEST_CASHIER_USERNAME || 'ci-cashier';
const CASHIER_PASS = process.env.CAFE_TEST_OPERATOR_PASSWORD || 'Synthetic-CI-user-2026!';

const APP_CHROME_FORBIDDEN = [
  'Counter sell & tender',
  'Search menu',
  'Blind count confidentiality',
  'Qualification workspace',
  'Refresh data',
  'Sign out',
  'Point of sale',
  'System diagnostics',
];

async function login(browser: Browser, username: string, password: string, hookPrint = false) {
  const context = await browser.newContext({
    baseURL: BASE,
    ignoreHTTPSErrors: true,
    viewport: { width: 1366, height: 860 },
  });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  if (hookPrint) {
    await page.addInitScript(() => {
      (window as unknown as Record<string, unknown>).__topPrintCalls = 0;
      (window as unknown as Record<string, unknown>).__framePrintCalls = 0;
      window.print = () => {
        (window as unknown as Record<string, number>).__topPrintCalls += 1;
      };
      // Intercept iframe.contentWindow.print() whenever the isolated receipt print frame prints.
      const origAppend = Node.prototype.appendChild;
      Node.prototype.appendChild = function <T extends Node>(child: T): T {
        const res = origAppend.call(this, child) as T;
        if (child instanceof HTMLIFrameElement && child.id === 'cafe-receipt-print-frame') {
          const origDocClose = child.contentDocument?.close?.bind(child.contentDocument);
          if (child.contentWindow) {
            const w = child.contentWindow;
            w.print = () => {
              (window as unknown as Record<string, number>).__framePrintCalls += 1;
            };
          }
          if (origDocClose && child.contentDocument) {
            const doc = child.contentDocument;
            const win = child.contentWindow;
            doc.close = () => {
              origDocClose();
              if (win) {
                win.print = () => {
                  (window as unknown as Record<string, number>).__framePrintCalls += 1;
                };
              }
            };
          }
        }
        return res;
      };
    });
  }

  await page.goto('/#/login', { waitUntil: 'networkidle' });
  await page.getByLabel('Username', { exact: true }).fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible({ timeout: 15000 });
  await page.locator('text=Loading operations…').waitFor({ state: 'hidden', timeout: 15000 }).catch(() => {});
  await page.waitForTimeout(500);
  return { context, page };
}

/**
 * Clicks the real Print / Save PDF button inside the open ReceiptPreviewModal, verifies the isolated
 * print-target iframe received the print invocation (and top-level window.print was NOT called),
 * captures the exact live HTML/CSS written to `#cafe-receipt-print-frame`, checks zero horizontal
 * overflow at the exact thermal width, and renders an actual Chromium PDF via `page.pdf({ preferCSSPageSize: true })`.
 */
async function captureIsolatedPrintPdf(
  browser: Browser,
  appPage: Page,
  widthMm: '58' | '80',
  fileName: string,
  expectedSubstrings: string[],
  forbiddenSubstrings: string[] = [],
) {
  await appPage.getByRole('button', { name: `${widthMm}mm`, exact: true }).click();
  await appPage.waitForTimeout(200);

  const beforeTop = await appPage.evaluate(() => (window as unknown as Record<string, number>).__topPrintCalls || 0);
  const beforeFrame = await appPage.evaluate(() => (window as unknown as Record<string, number>).__framePrintCalls || 0);

  // Also ensure existing reused iframe has print stubbed before triggering Print
  await appPage.evaluate(() => {
    const f = document.getElementById('cafe-receipt-print-frame') as HTMLIFrameElement | null;
    if (f?.contentWindow) {
      f.contentWindow.print = () => {
        (window as unknown as Record<string, number>).__framePrintCalls += 1;
      };
    }
  });

  await appPage.getByRole('button', { name: new RegExp(`Print / Save PDF \\(${widthMm}mm\\)`) }).click();
  await appPage.waitForTimeout(300);

  const printInfo = await appPage.evaluate(() => {
    const frame = document.getElementById('cafe-receipt-print-frame') as HTMLIFrameElement | null;
    const doc = frame?.contentDocument;
    const docHtml = doc ? `<!doctype html>\n${doc.documentElement.outerHTML}` : '';
    const receiptEl = doc?.querySelector('.cafe-thermal-doc') as HTMLElement | null;
    const overflowPx = receiptEl ? receiptEl.scrollWidth - receiptEl.clientWidth : 999;
    return {
      topCalls: (window as unknown as Record<string, number>).__topPrintCalls || 0,
      frameCalls: (window as unknown as Record<string, number>).__framePrintCalls || 0,
      hasFrame: !!frame,
      widthMm: frame?.dataset.widthMm || '',
      heightMm: Number(frame?.dataset.heightMm || '0'),
      docHtml,
      innerText: doc?.body?.innerText || '',
      overflowPx,
    };
  });

  expect(printInfo.hasFrame, 'Isolated #cafe-receipt-print-frame must be created').toBe(true);
  expect(printInfo.topCalls, 'Top-level app window.print() must NOT be called').toBe(beforeTop);
  expect(printInfo.frameCalls, 'Isolated iframe contentWindow.print() must be invoked').toBeGreaterThan(beforeFrame);
  expect(printInfo.widthMm).toBe(widthMm);
  expect(printInfo.heightMm).toBeGreaterThanOrEqual(45);
  expect(printInfo.overflowPx, `Receipt content must not overflow ${widthMm}mm bounds`).toBeLessThanOrEqual(1);

  const normText = printInfo.innerText.toLowerCase();
  for (const needle of expectedSubstrings) {
    expect(normText, `Isolated print document must include "${needle}"`).toContain(needle.toLowerCase());
  }
  for (const bad of [...APP_CHROME_FORBIDDEN, ...forbiddenSubstrings]) {
    expect(normText, `Isolated print document must NOT contain "${bad}"`).not.toContain(bad.toLowerCase());
  }

  // Render the EXACT live HTML/CSS produced in the isolated print target through Chromium's real PDF printer.
  const printCtx = await browser.newContext({ ignoreHTTPSErrors: true });
  const printPage = await printCtx.newPage();
  await printPage.setContent(printInfo.docHtml, { waitUntil: 'load' });
  await printPage.emulateMedia({ media: 'print' });
  const pdfPath = path.join(OUT_DIR, 'after', fileName);
  fs.mkdirSync(path.dirname(pdfPath), { recursive: true });
  await printPage.pdf({
    path: pdfPath,
    preferCSSPageSize: true,
    printBackground: true,
    displayHeaderFooter: false,
  });
  await printCtx.close();
  expect(fs.statSync(pdfPath).size).toBeGreaterThan(1500);
  return { pdfPath, widthMm: Number(widthMm), heightMm: printInfo.heightMm };
}

test('PRINT-R1 end-to-end receipt Print / Save as PDF verification (58mm & 80mm)', async ({ browser }) => {
  test.setTimeout(240000);
  fs.mkdirSync(OUT_DIR, { recursive: true });

  // 1. OWNER: configure opening float, branch receipt footer, long-name + multi-item products, promotional discount, and cashier pairing
  const owner = await login(browser, OWNER_USER, OWNER_PASS, false);
  const op = owner.page;

  // Read branchId + CSRF cookie for authenticated synthetic catalog setup (adds real sellable products + stock!)
  const csrfResp = await op.request.get('/api/v1/auth/session');
  expect(csrfResp.status()).toBe(200);
  const branchesResp = await op.request.get('/api/v1/platform/branches');
  expect(branchesResp.status()).toBe(200);
  const branches = (await branchesResp.json()) as { branchId: string; name: string }[];
  const branchId = branches[0].branchId;
  const branchName = branches[0].name;

  // Configure Opening Float Policy in Guided Setup Step 3
  await op.goto('/#/setup', { waitUntil: 'networkidle' });
  await op.getByRole('button', { name: /Register & float/i }).click();
  await op.waitForTimeout(450);
  const floatSel = op.getByLabel('Register for float policy');
  if (await floatSel.isVisible().catch(() => false)) {
    for (const opt of await floatSel.locator('option:not([disabled])').all()) {
      const val = await opt.getAttribute('value');
      if (val) {
        await floatSel.selectOption(val);
        break;
      }
    }
    await op.getByLabel('Fixed opening float (PHP)').fill('2000.00');
    await op.getByLabel('Policy note').fill('PRINT-R1 standard float');
    const saveFloatBtn = op.getByRole('button', { name: 'Save opening float' });
    if (await saveFloatBtn.isEnabled().catch(() => false)) {
      await saveFloatBtn.click();
      await op.waitForTimeout(800);
    }
  }

  if (!CAPTURE_BEFORE) {
    // Save persisted branch receipt footer message in Settings
    await op.goto('/#/settings/receipts', { waitUntil: 'networkidle' });
    const footerBox = op.getByLabel(/Footer message|Receipt footer/i).first();
    if (await footerBox.isVisible().catch(() => false)) {
      await footerBox.fill('Thank you for visiting CI Branch — Freshly roasted daily!');
      const saveFooterBtn = op.getByRole('button', { name: /Save receipt footer|Save footer/i }).first();
      if (await saveFooterBtn.isEnabled().catch(() => false)) {
        await saveFooterBtn.click();
        await op.waitForTimeout(700);
      }
    }

    // Add 2 extra real catalog products (one long-name drink, one pastry) via real ERP catalog + stock balances
    const stockResp = await op.request.get(`/api/v1/qualification/branches/${branchId}/erp/stock?limit=50&offset=0`);
    expect(stockResp.status()).toBe(200);
    const stockJson = (await stockResp.json()) as { items?: { locationId: string; itemId: string; quantity: number }[] } | { locationId: string; itemId: string; quantity: number }[];
    const stocks = Array.isArray(stockJson) ? stockJson : (stockJson.items ?? []);
    expect(stocks.length).toBeGreaterThan(0);
    const baseStock = stocks[0];

    // Add extra stock quantity so we can confirm multiple multi-item orders cleanly
    await op.evaluate(
      async ({ bId, locId, itemId }) => {
        const csrfRes = await fetch('/api/v1/auth/csrf', { credentials: 'include' });
        const { token } = (await csrfRes.json()) as { token: string };
        const postErp = async (endpoint: string, command: Record<string, unknown>) => {
          const r = await fetch(`/api/v1/qualification/branches/${bId}/erp/${endpoint}`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: {
              'Content-Type': 'application/json',
              'X-CSRF-TOKEN': token,
            },
            body: JSON.stringify({ key: crypto.randomUUID(), command }),
          });
          if (!r.ok) throw new Error(`${endpoint} failed: ${r.status} ${await r.text()}`);
          return r.json();
        };

        // Product 2: Long-named specialty beverage
        const vLong = crypto.randomUUID();
        const revLong = crypto.randomUUID();
        await postErp('catalog-variant', {
          sourceId: revLong,
          variantId: vLong,
          expectedRevisionId: null,
          revisionId: revLong,
          description: 'Iced Ceremonial Matcha Oatmilk Espresso Fusion Grande with Extra Shot & Salted Caramel Drizzle',
          unitCentavos: 18500,
          key: { locationId: locId, itemId },
          unitsPerItem: 1,
          enabled: true,
        });

        // Product 3: Pastry item for multi-item orders
        const vPastry = crypto.randomUUID();
        const revPastry = crypto.randomUUID();
        await postErp('catalog-variant', {
          sourceId: revPastry,
          variantId: vPastry,
          expectedRevisionId: null,
          revisionId: revPastry,
          description: 'Artisanal Almond Butter Croissant Warmed',
          unitCentavos: 11000,
          key: { locationId: locId, itemId },
          unitsPerItem: 1,
          enabled: true,
        });

        // Promotional Discount Rule: 10% off (non-approval promo)
        const ruleId = crypto.randomUUID();
        const today = new Date().toISOString().slice(0, 10);
        await postErp('discount-rule', {
          sourceId: ruleId,
          ruleId,
          code: 'PROMO10',
          name: 'Morning Brew 10% Off',
          kind: 'Scheduled',
          percentageBps: 1000,
          fixedCentavos: 0,
          minQuantity: 1,
          variantId: null,
          customerId: null,
          effectiveFrom: today,
          effectiveTo: null,
          priority: 10,
          stackable: false,
          compatibilityGroup: null,
          requiresApproval: false,
          maxDiscountCentavos: null,
          enabled: true,
          reason: 'PRINT-R1 automated discount receipt check',
        });
      },
      { bId: branchId, locId: baseStock.locationId, itemId: baseStock.itemId },
    );
  }

  // Issue a 5-minute pairing code for ci-cashier (revoking any stale active device first)
  await op.goto('/#/devices/issue', { waitUntil: 'networkidle' });
  await op.waitForTimeout(500);
  while (await op.getByRole('button', { name: /Revoke/i }).first().isVisible().catch(() => false)) {
    await op.getByRole('button', { name: /Revoke/i }).first().click();
    await op.waitForTimeout(250);
    const confirmRevoke = op.locator('dialog[open] button.danger, dialog[open] button.primary').first();
    if (await confirmRevoke.isVisible().catch(() => false)) await confirmRevoke.click();
    await op.waitForTimeout(600);
  }
  const staffSel = op.getByLabel('Staff member (cashier)');
  await staffSel.waitFor({ state: 'visible', timeout: 10000 });
  await op.waitForFunction(() => {
    const el = document.querySelector('select[aria-label="Staff member (cashier)"]');
    return !!el && el.querySelectorAll('option').length > 1;
  });
  for (const o of await staffSel.locator('option').all()) {
    if ((await o.textContent())?.includes(CASHIER_USER)) {
      const v = await o.getAttribute('value');
      if (v) await staffSel.selectOption(v);
      break;
    }
  }
  const regSel = op.getByLabel('Counter register', { exact: true });
  await op.waitForFunction(() => {
    const el = document.querySelector('select[aria-label="Counter register"]');
    return !!el && el.querySelectorAll('option').length > 1;
  });
  for (const o of await regSel.locator('option:not([disabled])').all()) {
    const v = await o.getAttribute('value');
    if (v) {
      await regSel.selectOption(v);
      break;
    }
  }
  await op.getByLabel(/Device name/i).fill(`Print Verification POS ${Date.now()}`);
  await op.getByRole('button', { name: 'Issue 5-minute pairing code' }).click();
  const credInput = op.getByLabel('Issued pairing credential');
  await expect(credInput).toBeVisible({ timeout: 10000 });
  const pairingCred = await credInput.inputValue();
  await owner.context.close();

  // 2. CASHIER: pair browser, open shift, execute real sales & capture real Print / Save as PDF outputs
  const cashier = await login(browser, CASHIER_USER, CASHIER_PASS, true);
  const cp = cashier.page;

  const pairInput = cp.getByLabel('One-time pairing credential');
  await pairInput.waitFor({ state: 'visible', timeout: 8000 }).catch(() => {});
  if (await pairInput.isVisible().catch(() => false)) {
    await pairInput.fill(pairingCred);
    await cp.getByRole('button', { name: 'Pair this browser' }).click();
    await pairInput.waitFor({ state: 'hidden', timeout: 10000 }).catch(() => {});
    await cp.waitForTimeout(800);
  }

  const openShiftBarBtn = cp.getByRole('button', { name: 'Open Shift', exact: true });
  if (await openShiftBarBtn.isVisible().catch(() => false)) {
    await openShiftBarBtn.click();
    await cp.waitForTimeout(500);
  }
  const nextFloatBtn = cp.getByRole('button', { name: 'Next: Count opening float →' });
  if (await nextFloatBtn.isVisible().catch(() => false)) {
    const regPick = cp.getByLabel('Counter register', { exact: true });
    if (await regPick.isVisible().catch(() => false)) {
      for (const o of await regPick.locator('option:not([disabled])').all()) {
        const v = await o.getAttribute('value');
        if (v) {
          await regPick.selectOption(v);
          break;
        }
      }
      await cp.waitForTimeout(400);
    }
    await nextFloatBtn.click();
    await cp.getByLabel(/Physical opening cash counted/i).fill('2000.00');
    await cp.getByLabel(/Opening count note/i).fill('PRINT-R1 opening float count');
    await cp.getByRole('button', { name: 'Next: Review & open →' }).click();
    await cp.getByRole('button', { name: 'Open shift', exact: true }).click();
    await cp.waitForTimeout(1200);
  }

  const counterTab = cp.getByRole('tab', { name: /Counter/ });
  if (await counterTab.isVisible().catch(() => false)) await counterTab.click();
  await cp.waitForTimeout(500);

  // --- SCENARIO 1: NORMAL SALE (Synthetic coffee ₱100.00, paid ₱150.00 cash -> ₱50.00 change) ---
  await cp.locator('.product-grid button.product').filter({ hasText: 'Synthetic coffee' }).first().click();
  await cp.getByRole('button', { name: /Confirm order/ }).click();
  await cp.waitForTimeout(800);
  await cp.getByLabel(/Cash received/i).fill('150.00');
  await cp.getByRole('button', { name: /Record cash payment/ }).click();
  await cp.waitForTimeout(800);
  await cp.getByRole('button', { name: /Confirm cash received/ }).click();
  await cp.waitForTimeout(800);

  await cp.getByRole('button', { name: 'Print Receipt' }).click();
  await cp.waitForTimeout(350);

  if (CAPTURE_BEFORE) {
    // Reproduce exact pre-fix defect on baseline 87d5fde (top-level window.print())
    await cp.getByRole('button', { name: /Print \/ Save PDF/ }).click();
    await cp.waitForTimeout(200);
    const beforeDir = path.join(OUT_DIR, 'before');
    fs.mkdirSync(beforeDir, { recursive: true });
    await cp.emulateMedia({ media: 'print' });
    await cp.pdf({
      path: path.join(beforeDir, 'before-receipt-80mm-87d5fde.pdf'),
      preferCSSPageSize: true,
      printBackground: true,
    });
    await cp.screenshot({ path: path.join(beforeDir, 'before-print-screen-87d5fde.png'), fullPage: true });
    await cashier.context.close();
    return;
  }

  const normalExpected = [
    branchName,
    'INTERNAL OPERATIONAL RECEIPT',
    'ORIGINAL',
    'RCP-000001',
    'Synthetic coffee',
    '₱100.00',
    '₱150.00',
    '₱50.00',
    'CHANGE',
    'NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.',
    'NOT AN OFFICIAL BIR SALES INVOICE.',
  ];
  await captureIsolatedPrintPdf(browser, cp, '80', 'after-normal-sale-80mm.pdf', normalExpected);
  await captureIsolatedPrintPdf(browser, cp, '58', 'after-normal-sale-58mm.pdf', normalExpected);

  // Also test direct Ctrl+P / top-level page.pdf() while ReceiptPreviewModal is open (80mm)!
  await cp.getByRole('button', { name: '80mm', exact: true }).click();
  await cp.waitForTimeout(200);
  await cp.emulateMedia({ media: 'print' });
  await cp.pdf({
    path: path.join(OUT_DIR, 'after', 'after-ctrlp-live-app-80mm.pdf'),
    preferCSSPageSize: true,
    printBackground: true,
    displayHeaderFooter: false,
  });
  await cp.emulateMedia({ media: 'screen' });

  // Kitchen ticket (No Prices)
  await cp.getByRole('button', { name: 'Kitchen Ticket (No Prices)' }).click();
  await cp.waitForTimeout(200);
  await captureIsolatedPrintPdf(
    browser,
    cp,
    '80',
    'after-kitchen-ticket-80mm.pdf',
    [branchName, 'KITCHEN PREPARATION TICKET', 'Synthetic coffee', 'KITCHEN COPY · PRICES CONCEALED'],
    ['₱', 'TOTAL', 'PAID', 'CHANGE'],
  );

  await cp.getByRole('button', { name: 'Close', exact: true }).click();
  await cp.getByRole('button', { name: 'No, Continue' }).click();
  await cp.waitForTimeout(450);

  // --- SCENARIO 2: MULTI-ITEM SALE WITH LONG ITEM NAMES (2× Matcha Fusion ₱370 + 1× Croissant ₱110 + 1× Synthetic coffee ₱100 = ₱580.00) ---
  const matchaTile = cp.locator('.product-grid button.product').filter({ hasText: 'Iced Ceremonial Matcha Oatmilk' }).first();
  const croissantTile = cp.locator('.product-grid button.product').filter({ hasText: 'Artisanal Almond Butter Croissant' }).first();
  const coffeeTile = cp.locator('.product-grid button.product').filter({ hasText: 'Synthetic coffee' }).first();
  await matchaTile.click();
  await matchaTile.click();
  await croissantTile.click();
  await coffeeTile.click();
  await cp.waitForTimeout(250);
  await cp.getByRole('button', { name: /Confirm order/ }).click();
  await cp.waitForTimeout(900);
  await cp.getByLabel(/Cash received/i).fill('600.00');
  await cp.getByRole('button', { name: /Record cash payment/ }).click();
  await cp.waitForTimeout(800);
  await cp.getByRole('button', { name: /Confirm cash received/ }).click();
  await cp.waitForTimeout(800);

  await cp.getByRole('button', { name: 'Print Receipt' }).click();
  await cp.waitForTimeout(350);

  const multiExpected = [
    branchName,
    'ORIGINAL',
    'Iced Ceremonial Matcha Oatmilk Espresso Fusion Grande with Extra Shot & Salted Caramel Drizzle',
    'Artisanal Almond Butter Croissant Warmed',
    'Synthetic coffee',
    '₱370.00',
    '₱110.00',
    '₱100.00',
    '₱580.00',
    '₱600.00',
    '₱20.00',
    'NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.',
  ];
  await captureIsolatedPrintPdf(browser, cp, '80', 'after-multi-item-long-names-80mm.pdf', multiExpected);
  await captureIsolatedPrintPdf(browser, cp, '58', 'after-multi-item-long-names-58mm.pdf', multiExpected);
  await cp.getByRole('button', { name: 'Close', exact: true }).click();
  await cp.getByRole('button', { name: 'No, Continue' }).click();
  await cp.waitForTimeout(450);

  // --- SCENARIO 3: DISCOUNTED SALE (1× Matcha ₱185 + 1× Synthetic coffee ₱100 = ₱285.00; 10% Promo = -₱28.50; Net = ₱256.50) ---
  await matchaTile.click();
  await coffeeTile.click();
  await cp.waitForTimeout(250);
  const discSel = cp.getByLabel('Apply discount rule');
  await expect(discSel).toBeVisible({ timeout: 8000 });
  for (const o of await discSel.locator('option').all()) {
    if ((await o.textContent())?.includes('PROMO10')) {
      const v = await o.getAttribute('value');
      if (v) await discSel.selectOption(v);
      break;
    }
  }
  await cp.getByRole('button', { name: /Confirm order/ }).click();
  await cp.waitForTimeout(900);
  await cp.getByRole('button', { name: /^Exact/ }).click();
  await cp.getByRole('button', { name: /Record cash payment/ }).click();
  await cp.waitForTimeout(800);
  await cp.getByRole('button', { name: /Confirm cash received/ }).click();
  await cp.waitForTimeout(800);

  await cp.getByRole('button', { name: 'Print Receipt' }).click();
  await cp.waitForTimeout(350);

  const discountExpected = [
    branchName,
    'ORIGINAL',
    'SUBTOTAL',
    '₱285.00',
    'Morning Brew 10% Off (PROMO10)',
    '-₱28.50',
    '₱256.50',
    'NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.',
  ];
  await captureIsolatedPrintPdf(browser, cp, '80', 'after-discounted-sale-80mm.pdf', discountExpected);
  await captureIsolatedPrintPdf(browser, cp, '58', 'after-discounted-sale-58mm.pdf', discountExpected);
  await cp.getByRole('button', { name: 'Close', exact: true }).click();
  await cp.getByRole('button', { name: 'No, Continue' }).click();
  await cp.waitForTimeout(450);

  // --- SCENARIO 4: AUTHORIZED REPRINT FROM ORDER HISTORY (Verify no duplicate order/payment created!) ---
  const ordersBeforeReprint = (await (await cp.request.get(`/api/v1/qualification/branches/${branchId}/sales/orders`)).json()) as unknown[];
  await cp.goto('/#/pos/history', { waitUntil: 'networkidle' });
  await cp.waitForTimeout(600);

  // Click Reprint Receipt on the multi-item ₱580.00 order row (records authorized server reprint log entry!)
  const multiRow = cp.locator('tr').filter({ hasText: '₱580.00' }).first();
  await expect(multiRow).toBeVisible({ timeout: 10000 });
  await multiRow.getByRole('button', { name: 'Reprint Receipt', exact: true }).click();
  await expect(cp.locator('dialog[open]')).toBeVisible({ timeout: 10000 });
  await cp.waitForTimeout(350);

  const reprintExpected = [
    branchName,
    'INTERNAL OPERATIONAL RECEIPT',
    'REPRINT',
    'Iced Ceremonial Matcha Oatmilk Espresso Fusion Grande with Extra Shot & Salted Caramel Drizzle',
    '₱580.00',
    'NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.',
  ];
  await captureIsolatedPrintPdf(browser, cp, '80', 'after-authorized-reprint-80mm.pdf', reprintExpected);
  await captureIsolatedPrintPdf(browser, cp, '58', 'after-authorized-reprint-58mm.pdf', reprintExpected);
  await cp.getByRole('button', { name: 'Close', exact: true }).click();

  // Confirm printing/reprinting did NOT create any extra sale or payment!
  const ordersAfterReprint = (await (await cp.request.get(`/api/v1/qualification/branches/${branchId}/sales/orders`)).json()) as unknown[];
  expect(ordersAfterReprint.length, 'Printing and reprinting must never create a duplicate sale').toBe(ordersBeforeReprint.length);

  await cashier.context.close();
});
