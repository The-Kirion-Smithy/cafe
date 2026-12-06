/**
 * Dedicated, isolated thermal receipt print document builder and print dispatcher (PRINT-R1).
 *
 * Design references (inspected, MIT licensed — adapted natively with zero third-party deps):
 * - mianazeemdaula/receipt-fit (587fa3c30d1efeae09b2bce7dcb0ad29c20038e5):
 *   Chromium drops `@page { size: 80mm auto }` and falls back to Letter/A4; measuring the laid-out
 *   receipt height and writing explicit `@page { size: <W>mm <H>mm; margin: 0; }` produces exact
 *   content-driven thermal roll dimensions with no browser headers/footers or spurious blank pages.
 * - hanshan0228/receipt-templates (ddf71a8c487219c63c6f00c82c15927d565ede68):
 *   High-contrast monochrome thermal typography, crisp dashed/solid rules, right-aligned numeric
 *   columns with tabular numerals, and `break-inside: avoid` blocks.
 */

export type ThermalWidthMm = '58' | '80';

export interface ReceiptLineModel {
  description: string;
  quantity: number;
  unitCentavos?: number | null;
  lineTotalCentavos?: number | null;
  modifiers?: string[];
}

export interface ReceiptTenderModel {
  label: string;
  amountCentavos: number;
  reference?: string;
}

export interface CustomerReceiptPrintModel {
  mode: 'receipt' | 'kitchen';
  widthMm: ThermalWidthMm;
  branchName: string;
  receiptRef?: string;
  orderRef: string;
  orderState: string;
  timestamp?: string;
  registerLabel?: string;
  isReprint?: boolean;
  reprintCopy?: number;
  lines: ReceiptLineModel[];
  subtotalCentavos?: number | null;
  discountCentavos?: number | null;
  discountLabel?: string;
  deliveryCentavos?: number | null;
  totalCentavos: number;
  paidCentavos: number;
  tenders: ReceiptTenderModel[];
  totalReceivedCentavos?: number;
  changeCentavos?: number;
  footerNote?: string;
  isSample?: boolean;
}

export interface ShiftClosePrintModel {
  widthMm: ThermalWidthMm;
  branchName: string;
  closingReference: string;
  businessDate: string;
  cashierName: string;
  registerLabel: string;
  openedAt: string;
  closedAt: string;
  openingFloatCentavos: number;
  grossSalesCentavos: number;
  refundsCentavos: number;
  netSalesCentavos: number;
  tenderBreakdown: { label: string; count: number; netCentavos: number }[];
  voidedPaidCount: number;
  unpaidVoidCount: number;
  cashInCentavos: number;
  cashOutCentavos: number;
  cashDropCentavos: number;
  cashExpensesCentavos: number;
  expectedClosingCashCentavos: number;
  actualCountedCashCentavos: number;
  signedVarianceCentavos: number;
  reconciliationStatus: string;
  approvingSupervisorName?: string;
  closeReason: string;
  footerNote?: string;
  isSample?: boolean;
}

export interface ReceiptPrintMetrics {
  widthMm: number;
  heightMm: number;
  frameId: string;
}

const PRINT_FRAME_ID = 'cafe-receipt-print-frame';
const PRINT_PORTAL_ID = 'cafe-receipt-print-portal';
const PRINT_BODY_PAGE_STYLE_ID = 'cafe-receipt-body-page-size';
const MM_PER_CSS_PX = 25.4 / 96;

export function escapeHtml(value: string): string {
  return value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function formatPhp(centavos: number): string {
  const n = Number.isFinite(centavos) ? centavos : 0;
  const sign = n < 0 ? '-' : '';
  return `${sign}₱${(Math.abs(n) / 100).toLocaleString('en-PH', {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  })}`;
}

export function formatManilaTimestamp(value: unknown): string {
  if (typeof value !== 'string' || !value.trim()) return '';
  const dt = new Date(value);
  if (Number.isNaN(dt.getTime())) return value.trim();
  try {
    return dt.toLocaleString('en-PH', {
      timeZone: 'Asia/Manila',
      year: 'numeric',
      month: 'short',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hour12: true,
    });
  } catch {
    return dt.toISOString();
  }
}

export function buildPageRule(widthMm: ThermalWidthMm, explicitHeightMm?: number): string {
  return explicitHeightMm
    ? `@page { size: ${widthMm}mm ${explicitHeightMm}mm; margin: 0; }`
    : `@page { size: ${widthMm}mm 200mm; margin: 0; }`;
}

export function buildThermalBodyStyles(widthMm: ThermalWidthMm): string {
  const is58 = widthMm === '58';
  const padY = is58 ? '3mm' : '3.5mm';
  const padX = is58 ? '3mm' : '4mm';
  const padBottom = is58 ? '4mm' : '5mm';
  const baseFont = is58 ? '8.5pt' : '9.5pt';
  const titleFont = is58 ? '10.5pt' : '11.5pt';
  const totalFont = is58 ? '10pt' : '11pt';
  const metaFont = is58 ? '7.8pt' : '8.5pt';
  const footFont = is58 ? '7.2pt' : '8pt';

  return `
*, *::before, *::after {
  box-sizing: border-box;
}
html, body {
  margin: 0;
  padding: 0;
  width: ${widthMm}mm;
  background: #ffffff;
  color: #000000;
  font-family: "JetBrains Mono", ui-monospace, "Cascadia Mono", "Consolas", "Courier New", monospace;
  font-size: ${baseFont};
  line-height: 1.32;
  font-variant-numeric: tabular-nums;
  -webkit-print-color-adjust: exact;
  print-color-adjust: exact;
}
.cafe-thermal-doc {
  width: ${widthMm}mm;
  max-width: ${widthMm}mm;
  padding: ${padY} ${padX} ${padBottom} ${padX};
  background: #ffffff;
  color: #000000;
  overflow: hidden;
}
.ct-center {
  text-align: center;
}
.ct-header {
  text-align: center;
  break-inside: avoid;
  page-break-inside: avoid;
}
.ct-store {
  font-size: ${titleFont};
  font-weight: 700;
  letter-spacing: 0.03em;
  text-transform: uppercase;
  overflow-wrap: anywhere;
  word-break: break-word;
}
.ct-doc-type {
  font-weight: 700;
  margin-top: 1.5pt;
  letter-spacing: 0.02em;
}
.ct-badge {
  display: inline-block;
  margin-top: 2pt;
  padding: 1pt 4pt;
  border: 1px solid #000000;
  font-weight: 700;
  font-size: ${metaFont};
  letter-spacing: 0.04em;
}
.ct-meta {
  font-size: ${metaFont};
  margin-top: 2pt;
  overflow-wrap: anywhere;
  word-break: break-word;
}
.ct-rule {
  border: 0;
  border-top: 1px dashed #000000;
  margin: 5pt 0;
  height: 0;
}
.ct-rule-solid {
  border: 0;
  border-top: 1px solid #000000;
  margin: 4pt 0;
  height: 0;
}
.ct-kv {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 4pt;
  margin: 1.5pt 0;
  font-size: ${metaFont};
  break-inside: avoid;
  page-break-inside: avoid;
}
.ct-kv > :first-child {
  min-width: 0;
  overflow-wrap: anywhere;
  word-break: break-word;
}
.ct-kv > :last-child {
  text-align: right;
  white-space: nowrap;
  flex-shrink: 0;
}
.ct-items {
  width: 100%;
  border-collapse: collapse;
  table-layout: fixed;
}
.ct-items th {
  font-size: ${footFont};
  text-transform: uppercase;
  letter-spacing: 0.03em;
  text-align: left;
  padding: 0 0 3pt 0;
  border-bottom: 1px solid #000000;
}
.ct-items th.num {
  text-align: right;
  width: ${is58 ? '18mm' : '22mm'};
}
.ct-items td {
  padding: 2.5pt 0;
  vertical-align: top;
  break-inside: avoid;
  page-break-inside: avoid;
}
.ct-item-desc {
  overflow-wrap: anywhere;
  word-break: break-word;
  padding-right: 3pt;
}
.ct-item-sub {
  display: block;
  font-size: ${footFont};
  margin-top: 1pt;
}
.ct-item-amt {
  text-align: right;
  white-space: nowrap;
  width: ${is58 ? '18mm' : '22mm'};
}
.ct-totals {
  break-inside: avoid;
  page-break-inside: avoid;
}
.ct-row {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 5pt;
  margin: 2pt 0;
}
.ct-row > :first-child {
  min-width: 0;
  overflow-wrap: anywhere;
  word-break: break-word;
}
.ct-row > :last-child {
  text-align: right;
  white-space: nowrap;
  flex-shrink: 0;
}
.ct-grand {
  font-size: ${totalFont};
  font-weight: 700;
  padding: 3pt 0;
  margin: 3pt 0;
  border-top: 1px solid #000000;
  border-bottom: 1px solid #000000;
}
.ct-footer-note {
  text-align: center;
  font-size: ${metaFont};
  margin: 3pt 0;
  overflow-wrap: anywhere;
  word-break: break-word;
  break-inside: avoid;
  page-break-inside: avoid;
}
.ct-disclaimer {
  text-align: center;
  font-size: ${footFont};
  font-weight: 700;
  line-height: 1.3;
  margin-top: 3pt;
  break-inside: avoid;
  page-break-inside: avoid;
}
`.trim();
}

export function buildThermalStyles(widthMm: ThermalWidthMm, explicitHeightMm?: number): string {
  return `${buildPageRule(widthMm, explicitHeightMm)}\n${buildThermalBodyStyles(widthMm)}`;
}

export function buildCustomerReceiptInnerHtml(model: CustomerReceiptPrintModel): string {
  const isReceipt = model.mode === 'receipt';
  const copyBadge = model.isSample
    ? 'SAMPLE PREVIEW'
    : model.isReprint
      ? `REPRINT${model.reprintCopy ? ` #${model.reprintCopy}` : ''}`
      : 'ORIGINAL';

  const hasDiscount = typeof model.discountCentavos === 'number' && model.discountCentavos > 0;
  const hasDelivery = typeof model.deliveryCentavos === 'number' && model.deliveryCentavos > 0;
  const computedSubtotal =
    typeof model.subtotalCentavos === 'number' && model.subtotalCentavos > 0
      ? model.subtotalCentavos
      : hasDiscount || hasDelivery
        ? model.totalCentavos + (model.discountCentavos ?? 0) - (model.deliveryCentavos ?? 0)
        : null;

  const linesHtml = model.lines
    .map((line) => {
      const qtyText = `${line.quantity}x`;
      const unitSub =
        isReceipt && typeof line.unitCentavos === 'number' && line.unitCentavos > 0 && line.quantity > 1
          ? `<span class="ct-item-sub">${line.quantity} × ${escapeHtml(formatPhp(line.unitCentavos))}</span>`
          : '';
      const modsSub =
        line.modifiers && line.modifiers.length > 0
          ? `<span class="ct-item-sub">${escapeHtml(line.modifiers.join(', '))}</span>`
          : '';
      const amtCell = isReceipt
        ? `<td class="ct-item-amt">${typeof line.lineTotalCentavos === 'number' ? escapeHtml(formatPhp(line.lineTotalCentavos)) : ''}</td>`
        : '';
      return `<tr><td class="ct-item-desc"><strong>${escapeHtml(qtyText)}</strong> ${escapeHtml(line.description)}${unitSub}${modsSub}</td>${amtCell}</tr>`;
    })
    .join('');

  const tendersHtml = model.tenders
    .map((t) => {
      const ref = t.reference ? ` (${t.reference})` : '';
      return `<div class="ct-row"><span>${escapeHtml(t.label + ref)}</span><span>${escapeHtml(formatPhp(t.amountCentavos))}</span></div>`;
    })
    .join('');

  return `
<article class="cafe-thermal-doc" data-receipt-mode="${escapeHtml(model.mode)}" data-width-mm="${escapeHtml(model.widthMm)}">
  <header class="ct-header">
    <div class="ct-store">${escapeHtml(model.branchName || 'Café Branch')}</div>
    <div class="ct-doc-type">${isReceipt ? 'INTERNAL OPERATIONAL RECEIPT' : 'KITCHEN PREPARATION TICKET'}</div>
    <div class="ct-badge">${escapeHtml(copyBadge)}</div>
    ${isReceipt && model.receiptRef ? `<div class="ct-meta">REF: <strong>${escapeHtml(model.receiptRef)}</strong></div>` : ''}
    <div class="ct-meta">ORDER #${escapeHtml(model.orderRef)} · ${escapeHtml(model.orderState)}</div>
    ${model.timestamp ? `<div class="ct-meta">${escapeHtml(model.timestamp)}</div>` : ''}
    ${model.registerLabel ? `<div class="ct-meta">Register: ${escapeHtml(model.registerLabel)}</div>` : ''}
  </header>

  <hr class="ct-rule" />

  <table class="ct-items" aria-label="Order items">
    <thead>
      <tr>
        <th>Item</th>
        ${isReceipt ? '<th class="num">Amount</th>' : ''}
      </tr>
    </thead>
    <tbody>
      ${linesHtml}
    </tbody>
  </table>

  ${isReceipt ? `
  <hr class="ct-rule" />
  <section class="ct-totals" aria-label="Payment totals">
    ${computedSubtotal !== null ? `<div class="ct-row"><span>SUBTOTAL</span><span>${escapeHtml(formatPhp(computedSubtotal))}</span></div>` : ''}
    ${hasDiscount ? `<div class="ct-row"><span>${escapeHtml(model.discountLabel || 'DISCOUNT')}</span><span>-${escapeHtml(formatPhp(model.discountCentavos ?? 0))}</span></div>` : ''}
    ${hasDelivery ? `<div class="ct-row"><span>DELIVERY FEE</span><span>${escapeHtml(formatPhp(model.deliveryCentavos ?? 0))}</span></div>` : ''}
    <div class="ct-row ct-grand"><span>TOTAL</span><span>${escapeHtml(formatPhp(model.totalCentavos))}</span></div>
    <div class="ct-row"><span>PAID</span><span>${escapeHtml(formatPhp(model.paidCentavos))}</span></div>
    ${tendersHtml}
    ${typeof model.totalReceivedCentavos === 'number' && model.totalReceivedCentavos > 0
      ? `<div class="ct-row"><span>RECEIVED</span><span>${escapeHtml(formatPhp(model.totalReceivedCentavos))}</span></div>`
      : ''}
    ${typeof model.changeCentavos === 'number' && model.changeCentavos > 0
      ? `<div class="ct-row"><strong>CHANGE</strong><strong>${escapeHtml(formatPhp(model.changeCentavos))}</strong></div>`
      : ''}
  </section>
  ${model.footerNote && model.footerNote.trim() ? `<hr class="ct-rule" /><div class="ct-footer-note">${escapeHtml(model.footerNote.trim())}</div>` : ''}
  <hr class="ct-rule" />
  <footer class="ct-disclaimer">
    NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.<br />
    NOT AN OFFICIAL BIR SALES INVOICE.
  </footer>
  ` : `
  <hr class="ct-rule" />
  <footer class="ct-disclaimer">
    KITCHEN COPY · PRICES CONCEALED
  </footer>
  `}
</article>
`.trim();
}

export function buildShiftCloseInnerHtml(model: ShiftClosePrintModel): string {
  const breakdownHtml = model.tenderBreakdown
    .map(
      (b) =>
        `<div class="ct-row"><span>${escapeHtml(b.label)} (${b.count})</span><span>${escapeHtml(formatPhp(b.netCentavos))}</span></div>`,
    )
    .join('');

  return `
<article class="cafe-thermal-doc" data-receipt-mode="shift-close" data-width-mm="${escapeHtml(model.widthMm)}">
  <header class="ct-header">
    <div class="ct-store">${escapeHtml(model.branchName || 'Café Branch')}</div>
    <div class="ct-doc-type">SHIFT-CLOSING SUMMARY</div>
    ${model.isSample ? '<div class="ct-badge">SAMPLE PREVIEW</div>' : ''}
    <div class="ct-meta">REF: <strong>${escapeHtml(model.closingReference)}</strong></div>
    <div class="ct-meta">DATE: ${escapeHtml(model.businessDate)}</div>
  </header>

  <hr class="ct-rule" />

  <div class="ct-kv"><span>Cashier</span><span>${escapeHtml(model.cashierName)}</span></div>
  <div class="ct-kv"><span>Register</span><span>${escapeHtml(model.registerLabel)}</span></div>
  <div class="ct-kv"><span>Opened</span><span>${escapeHtml(model.openedAt)}</span></div>
  <div class="ct-kv"><span>Closed</span><span>${escapeHtml(model.closedAt)}</span></div>

  <hr class="ct-rule" />

  <section class="ct-totals">
    <div class="ct-row"><span>Opening Float</span><span>${escapeHtml(formatPhp(model.openingFloatCentavos))}</span></div>
    <div class="ct-row"><span>Gross Sales</span><span>${escapeHtml(formatPhp(model.grossSalesCentavos))}</span></div>
    <div class="ct-row"><span>Refunds</span><span>${escapeHtml(formatPhp(model.refundsCentavos))}</span></div>
    <div class="ct-row ct-grand"><span>NET SALES</span><span>${escapeHtml(formatPhp(model.netSalesCentavos))}</span></div>
    ${breakdownHtml}
    <div class="ct-row"><span>Voids (Paid/Unpaid)</span><span>${model.voidedPaidCount} / ${model.unpaidVoidCount}</span></div>
  </section>

  <hr class="ct-rule" />

  <section class="ct-totals">
    <div class="ct-row"><span>Cash In / Out</span><span>+${escapeHtml(formatPhp(model.cashInCentavos))} / -${escapeHtml(formatPhp(model.cashOutCentavos))}</span></div>
    <div class="ct-row"><span>Drops / Expenses</span><span>-${escapeHtml(formatPhp(model.cashDropCentavos))} / -${escapeHtml(formatPhp(model.cashExpensesCentavos))}</span></div>
    <div class="ct-row"><span>Expected Cash</span><span>${escapeHtml(formatPhp(model.expectedClosingCashCentavos))}</span></div>
    <div class="ct-row"><span>Actual Count</span><span>${escapeHtml(formatPhp(model.actualCountedCashCentavos))}</span></div>
    <div class="ct-row ct-grand"><span>VARIANCE</span><span>${escapeHtml(formatPhp(model.signedVarianceCentavos))}</span></div>
  </section>

  <hr class="ct-rule" />

  <div class="ct-kv"><span>Status</span><span>${escapeHtml(model.reconciliationStatus)}</span></div>
  ${model.approvingSupervisorName ? `<div class="ct-kv"><span>Approved by</span><span>${escapeHtml(model.approvingSupervisorName)}</span></div>` : ''}
  ${model.closeReason ? `<div class="ct-meta">Reason: ${escapeHtml(model.closeReason)}</div>` : ''}
  ${model.footerNote && model.footerNote.trim() ? `<hr class="ct-rule" /><div class="ct-footer-note">${escapeHtml(model.footerNote.trim())}</div>` : ''}

  <hr class="ct-rule" />
  <footer class="ct-disclaimer">
    INTERNAL NON-FISCAL SHIFT REPORT.<br />
    PHYSICAL THERMAL PRINTER UNQUALIFIED — BROWSER/PDF OUTPUT ONLY.
  </footer>
</article>
`.trim();
}

export function buildStandaloneReceiptDocument(
  innerHtml: string,
  widthMm: ThermalWidthMm,
  title: string,
  explicitHeightMm?: number,
): string {
  return `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>${escapeHtml(title)}</title>
<style id="cafe-receipt-print-styles">
${buildThermalStyles(widthMm, explicitHeightMm)}
</style>
</head>
<body>
${innerHtml}
</body>
</html>`;
}

/**
 * Computes exact paper height (in mm) for a rendered `.cafe-thermal-doc` element
 * so Chromium `@page { size: <W>mm <H>mm; margin: 0; }` sizes the PDF tightly to content.
 */
export function measureReceiptHeightMm(docEl: Element | null, minHeightMm = 45): number {
  if (!docEl) return 140;
  const rect = docEl.getBoundingClientRect();
  const scrollH = docEl instanceof HTMLElement ? docEl.scrollHeight : rect.height;
  const px = Math.max(rect.height, scrollH);
  if (!Number.isFinite(px) || px <= 0) return 140;
  // Add 3mm bottom safety allowance so rounding/font rasterization never spills a blank page 2.
  return Math.max(minHeightMm, Math.ceil(px * MM_PER_CSS_PX) + 3);
}

/**
 * Syncs a top-level `#cafe-receipt-print-portal` direct child of `document.body` so even
 * keyboard `Ctrl+P` / `Cmd+P` while a receipt modal is open outputs ONLY the thermal receipt
 * with exact `@page` thermal dimensions and zero application HTML.
 */
export function syncBodyReceiptPrintPortal(
  active: boolean,
  innerHtml: string,
  widthMm: ThermalWidthMm,
): void {
  if (typeof document === 'undefined') return;
  const existingPortal = document.getElementById(PRINT_PORTAL_ID);
  const existingStyle = document.getElementById(PRINT_BODY_PAGE_STYLE_ID);

  if (!active) {
    delete document.body.dataset.receiptPrintActive;
    existingPortal?.remove();
    existingStyle?.remove();
    return;
  }

  let portal = existingPortal;
  if (!portal) {
    portal = document.createElement('div');
    portal.id = PRINT_PORTAL_ID;
    portal.setAttribute('aria-hidden', 'true');
    document.body.appendChild(portal);
  }
  portal.innerHTML = innerHtml;
  document.body.dataset.receiptPrintActive = widthMm;

  // Measure height via off-screen clone or hidden measurement so @page gets an exact height in mm.
  let styleEl = existingStyle as HTMLStyleElement | null;
  if (!styleEl) {
    styleEl = document.createElement('style');
    styleEl.id = PRINT_BODY_PAGE_STYLE_ID;
    document.head.appendChild(styleEl);
  }

  // Temporarily render off-screen at exact mm width to compute true content height.
  const probe = document.createElement('div');
  probe.style.cssText = `position:fixed;left:-10000px;top:0;width:${widthMm}mm;visibility:hidden;pointer-events:none;`;
  probe.innerHTML = `<style>${buildThermalBodyStyles(widthMm)}</style>${innerHtml}`;
  document.body.appendChild(probe);
  const measuredHeight = measureReceiptHeightMm(probe.querySelector('.cafe-thermal-doc'));
  probe.remove();

  styleEl.textContent = `${buildPageRule(widthMm, measuredHeight)}\n@media print {\n${buildThermalBodyStyles(widthMm)}\n}`;
}

/**
 * Prints an isolated standalone receipt-only document via a dedicated hidden `<iframe>`.
 * Completely isolates printed output from the SPA shell, sidebar, modals, and `#top-layer` dialogs.
 */
export function printIsolatedReceiptDocument(
  innerHtml: string,
  widthMm: ThermalWidthMm,
  title: string,
): ReceiptPrintMetrics {
  if (typeof document === 'undefined') {
    throw new Error('Browser document is unavailable for printing.');
  }

  let iframe = document.getElementById(PRINT_FRAME_ID) as HTMLIFrameElement | null;
  if (!iframe) {
    iframe = document.createElement('iframe');
    iframe.id = PRINT_FRAME_ID;
    iframe.name = PRINT_FRAME_ID;
    iframe.title = 'Isolated thermal receipt print document';
    iframe.setAttribute('aria-hidden', 'true');
    iframe.setAttribute('data-cafe-receipt-print-frame', 'true');
    document.body.appendChild(iframe);
  }

  // Position off-screen at the exact nominal paper width so layout measurement matches print width.
  iframe.style.cssText = `position:fixed;left:-10000px;top:0;width:${widthMm}mm;height:2000px;border:0;opacity:0;pointer-events:none;`;

  const win = iframe.contentWindow;
  const doc = iframe.contentDocument;
  if (!win || !doc) {
    throw new Error('Isolated receipt print frame could not be initialized.');
  }

  doc.open();
  doc.write(buildStandaloneReceiptDocument(innerHtml, widthMm, title));
  doc.close();

  const receiptEl = doc.querySelector('.cafe-thermal-doc');
  const heightMm = measureReceiptHeightMm(receiptEl);

  const styleEl = doc.getElementById('cafe-receipt-print-styles');
  if (styleEl) {
    styleEl.textContent = buildThermalStyles(widthMm, heightMm);
  }

  iframe.dataset.widthMm = widthMm;
  iframe.dataset.heightMm = String(heightMm);
  iframe.dataset.receiptTitle = title;
  iframe.dataset.ready = 'true';

  // Invoke print on the isolated iframe window only (never the application window).
  win.focus();
  win.print();

  return {
    widthMm: Number(widthMm),
    heightMm,
    frameId: PRINT_FRAME_ID,
  };
}
