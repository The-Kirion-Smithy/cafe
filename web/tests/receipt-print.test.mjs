import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const webSrc = path.resolve(__dirname, '../src');

async function loadReceiptPrintModule() {
  const ts = await import('typescript');
  const srcPath = path.join(webSrc, 'ui', 'ReceiptPrint.ts');
  const code = fs.readFileSync(srcPath, 'utf8');
  const js = ts.default.transpileModule(code, {
    compilerOptions: { module: ts.default.ModuleKind.ESNext, target: ts.default.ScriptTarget.ES2022 },
  }).outputText;
  return import(`data:text/javascript;base64,${Buffer.from(js).toString('base64')}`);
}

test('PRINT-R1 thermal styles emit explicit 58mm/80mm @page dimensions with zero margin (never invalid auto height)', async () => {
  const mod = await loadReceiptPrintModule();
  const css58 = mod.buildThermalStyles('58', 118);
  const css80 = mod.buildThermalStyles('80', 142);

  assert.match(css58, /@page\s*\{\s*size:\s*58mm\s+118mm;\s*margin:\s*0;\s*\}/);
  assert.match(css80, /@page\s*\{\s*size:\s*80mm\s+142mm;\s*margin:\s*0;\s*\}/);
  assert.doesNotMatch(css58, /size:\s*58mm\s+auto/i);
  assert.doesNotMatch(css80, /size:\s*80mm\s+auto/i);
  assert.match(css58, /width:\s*58mm/);
  assert.match(css80, /width:\s*80mm/);
});

test('PRINT-R1 standalone receipt HTML isolates content, escapes unsafe text, renders discounts/reprints, and hides prices on kitchen copies', async () => {
  const mod = await loadReceiptPrintModule();

  const receiptHtml = mod.buildCustomerReceiptInnerHtml({
    mode: 'receipt',
    widthMm: '80',
    branchName: 'Main Street <Cafe> & Roastery',
    receiptRef: 'RCP-000042',
    orderRef: 'AB12CD',
    orderState: 'Paid',
    timestamp: 'Dec 07, 2026, 08:15 AM',
    registerLabel: 'Front Counter 01',
    isReprint: true,
    reprintCopy: 2,
    lines: [
      {
        description: 'Iced Ceremonial Matcha Oatmilk Espresso Fusion Grande (Extra Shot & Caramel)',
        quantity: 2,
        unitCentavos: 18500,
        lineTotalCentavos: 37000,
      },
      {
        description: 'Artisanal Butter Croissant',
        quantity: 1,
        unitCentavos: 11000,
        lineTotalCentavos: 11000,
      },
    ],
    subtotalCentavos: 48000,
    discountCentavos: 4800,
    discountLabel: 'Promo 10% Off',
    totalCentavos: 43200,
    paidCentavos: 43200,
    tenders: [{ label: 'Cash', amountCentavos: 43200 }],
    totalReceivedCentavos: 50000,
    changeCentavos: 6800,
    footerNote: 'Thank you for supporting local coffee!',
  });

  const doc = mod.buildStandaloneReceiptDocument(receiptHtml, '80', 'RCP-000042 (80mm)', 160);
  assert.match(doc, /^<!doctype html>/i);
  assert.match(doc, /Main Street &lt;Cafe&gt; &amp; Roastery/);
  assert.match(doc, /REPRINT #2/);
  assert.match(doc, /RCP-000042/);
  assert.match(doc, /SUBTOTAL/);
  assert.match(doc, /Promo 10% Off/);
  assert.match(doc, /-₱48\.00/);
  assert.match(doc, /₱432\.00/);
  assert.match(doc, /CHANGE/);
  assert.match(doc, /₱68\.00/);
  assert.match(doc, /NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY/);
  assert.doesNotMatch(doc, /Counter sell & tender|Search menu|Blind count confidentiality/);

  const kitchenHtml = mod.buildCustomerReceiptInnerHtml({
    mode: 'kitchen',
    widthMm: '58',
    branchName: 'Main Street Cafe',
    orderRef: 'AB12CD',
    orderState: 'Preparing',
    lines: [{ description: 'Spanish Latte (Iced)', quantity: 2, unitCentavos: 16500, lineTotalCentavos: 33000 }],
    totalCentavos: 33000,
    paidCentavos: 33000,
    tenders: [],
  });
  assert.match(kitchenHtml, /KITCHEN PREPARATION TICKET/);
  assert.match(kitchenHtml, /KITCHEN COPY · PRICES CONCEALED/);
  assert.doesNotMatch(kitchenHtml, /₱/);
});

test('PRINT-R1 receipt preview components never call bare window.print() directly', () => {
  for (const rel of ['ui/ReceiptPreviewModal.tsx', 'ui/PrintControls.tsx', 'features/settings.tsx']) {
    const content = fs.readFileSync(path.join(webSrc, rel), 'utf8');
    assert.doesNotMatch(content, /\bwindow\.print\s*\(/, `${rel} must use isolated printIsolatedReceiptDocument instead of bare window.print()`);
    assert.match(content, /printIsolatedReceiptDocument/, `${rel} must dispatch via printIsolatedReceiptDocument`);
  }
});
