import {useEffect,useMemo,useState} from 'react';
import {Dialog} from './Dialog';
import {humanStatus} from './Humanize';
import {
  buildCustomerReceiptInnerHtml,
  formatManilaTimestamp,
  printIsolatedReceiptDocument,
  syncBodyReceiptPrintPortal,
  type CustomerReceiptPrintModel,
  type ReceiptLineModel,
  type ReceiptTenderModel,
} from './ReceiptPrint';
import {money,type Row} from '../qualification-api';
import {str} from '../qualification-shared';

export interface ReceiptPreviewProps {
  open: boolean;
  onClose: () => void;
  order: Row | null;
  tenders?: Row[];
  branchName?: string;
  registerLabel?: string;
  footerNote?: string;
  defaultWidthMm?: '58' | '80';
  receiptRef?: string;
  isReprint?: boolean;
  reprintCopy?: number;
  onQueueThermal?: (kind: 'CustomerReceipt' | 'KitchenTicket') => void;
  busy?: boolean;
}

function numOrNull(v: unknown): number | null {
  return typeof v === 'number' && Number.isFinite(v) ? v : null;
}

/**
 * 58mm / 80mm thermal receipt & kitchen ticket preview with dedicated isolated print output.
 * Preserves immutable transaction data, authoritative sequence references, and mandatory
 * Non-VAT / Internal Operational receipt notices while applying supported branch footer & width config.
 */
export function ReceiptPreviewModal({
  open,
  onClose,
  order,
  tenders = [],
  branchName = 'Café Branch',
  registerLabel,
  footerNote,
  defaultWidthMm = '80',
  receiptRef,
  isReprint = false,
  reprintCopy,
  onQueueThermal,
  busy = false,
}: ReceiptPreviewProps) {
  const [widthMm, setWidthMm] = useState<'58' | '80'>(defaultWidthMm);
  const [mode, setMode] = useState<'receipt' | 'kitchen'>('receipt');
  const [printNote, setPrintNote] = useState('');

  useEffect(() => {
    setWidthMm(defaultWidthMm);
  }, [defaultWidthMm]);

  const printModel: CustomerReceiptPrintModel | null = useMemo(() => {
    if (!order) return null;
    const rawLines: Row[] = Array.isArray(order.lines)
      ? (order.lines as Row[])
      : [{ description: order.description, quantity: order.quantity, unitCentavos: order.unitCentavos, lineTotalCentavos: order.totalCentavos }];

    const lines: ReceiptLineModel[] = rawLines.map((l) => {
      const qty = typeof l.quantity === 'number' && Number.isFinite(l.quantity) ? l.quantity : Number(l.quantity) || 1;
      const unitCentavos = numOrNull(l.unitCentavos);
      const rawLineTotal = numOrNull(l.lineTotalCentavos) ?? numOrNull(l.totalCentavos);
      const lineTotalCentavos =
        rawLineTotal !== null
          ? rawLineTotal
          : rawLines.length === 1 && !numOrNull(order.discountCentavos) && !numOrNull(order.deliveryCentavos)
            ? numOrNull(order.totalCentavos)
            : null;
      const rawMods = Array.isArray(l.modifiers) ? (l.modifiers as Row[]) : [];
      const modifiers = rawMods
        .map((m) => (typeof m === 'string' ? m : str(m.optionName || m.name || m.label)))
        .filter(Boolean);
      return {
        description: str(l.description),
        quantity: qty,
        unitCentavos,
        lineTotalCentavos,
        modifiers: modifiers.length > 0 ? modifiers : undefined,
      };
    });

    const confirmedTenders = tenders.filter((t) => t.state === 'Confirmed');
    const tenderModels: ReceiptTenderModel[] = confirmedTenders.map((t) => ({
      label:
        t.kind === 'Cash'
          ? 'Cash'
          : typeof t.channel === 'string' && t.channel
            ? humanStatus(t.channel)
            : 'Electronic',
      amountCentavos: typeof t.amountCentavos === 'number' ? t.amountCentavos : 0,
      reference: typeof t.evidenceReference === 'string' && t.evidenceReference ? t.evidenceReference : undefined,
    }));

    const totalReceived = confirmedTenders.reduce(
      (acc, t) =>
        acc +
        (typeof t.receivedCentavos === 'number'
          ? t.receivedCentavos
          : typeof t.amountCentavos === 'number'
            ? t.amountCentavos
            : 0),
      0,
    );
    const totalApplied = confirmedTenders.reduce(
      (acc, t) => acc + (typeof t.amountCentavos === 'number' ? t.amountCentavos : 0),
      0,
    );
    const changeCentavos = Math.max(0, totalReceived - totalApplied);
    const orderRef = str(order.saleId).slice(0, 6).toUpperCase();
    const timestamp = formatManilaTimestamp(order.confirmedAt ?? order.createdAt);

    return {
      mode,
      widthMm,
      branchName,
      receiptRef,
      orderRef,
      orderState: humanStatus(order.state),
      timestamp: timestamp || undefined,
      registerLabel: registerLabel || undefined,
      isReprint,
      reprintCopy,
      lines,
      subtotalCentavos: numOrNull(order.subtotalCentavos),
      discountCentavos: numOrNull(order.discountCentavos),
      discountLabel: typeof order.discountLabel === 'string' && order.discountLabel ? order.discountLabel : undefined,
      deliveryCentavos: numOrNull(order.deliveryCentavos),
      totalCentavos: numOrNull(order.totalCentavos) ?? 0,
      paidCentavos: numOrNull(order.paidCentavos) ?? 0,
      tenders: tenderModels,
      totalReceivedCentavos: totalReceived > 0 ? totalReceived : undefined,
      changeCentavos: changeCentavos > 0 ? changeCentavos : undefined,
      footerNote,
    };
  }, [order, tenders, mode, widthMm, branchName, receiptRef, registerLabel, isReprint, reprintCopy, footerNote]);

  const printInnerHtml = useMemo(
    () => (printModel ? buildCustomerReceiptInnerHtml(printModel) : ''),
    [printModel],
  );

  // Keep top-level print portal synced while open so even Ctrl+P / Cmd+P isolates the receipt cleanly.
  useEffect(() => {
    if (!open || !printInnerHtml) {
      syncBodyReceiptPrintPortal(false, '', widthMm);
      return;
    }
    syncBodyReceiptPrintPortal(true, printInnerHtml, widthMm);
    return () => {
      syncBodyReceiptPrintPortal(false, '', widthMm);
    };
  }, [open, printInnerHtml, widthMm]);

  if (!order || !printModel) return null;

  const hasDiscount = typeof printModel.discountCentavos === 'number' && printModel.discountCentavos > 0;
  const hasDelivery = typeof printModel.deliveryCentavos === 'number' && printModel.deliveryCentavos > 0;
  const computedSubtotal =
    typeof printModel.subtotalCentavos === 'number' && printModel.subtotalCentavos > 0
      ? printModel.subtotalCentavos
      : hasDiscount || hasDelivery
        ? printModel.totalCentavos + (printModel.discountCentavos ?? 0) - (printModel.deliveryCentavos ?? 0)
        : null;

  function triggerPrint() {
    if (!printModel || !printInnerHtml) return;
    try {
      setPrintNote('');
      const docTitle =
        mode === 'receipt'
          ? `${printModel.receiptRef || `Order-${printModel.orderRef}`} (${widthMm}mm)`
          : `Kitchen-Ticket-${printModel.orderRef} (${widthMm}mm)`;
      printIsolatedReceiptDocument(printInnerHtml, widthMm, docTitle);
    } catch {
      setPrintNote('Browser print could not start. Payment and receipt record remain saved; use Retry print or save as PDF.');
    }
  }

  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={mode === 'receipt' ? (isReprint ? 'Receipt Reprint Preview' : 'Customer Receipt Preview') : 'Kitchen Ticket Preview'}
      subtitle={`Internal operational copy · Non-VAT / Non-Fiscal${isReprint ? ` · REPRINT${reprintCopy ? ` #${reprintCopy}` : ''}` : ' · ORIGINAL'}`}
      variant="modal"
      size="md"
      footer={
        <>
          {onQueueThermal && (
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() => onQueueThermal(mode === 'receipt' ? 'CustomerReceipt' : 'KitchenTicket')}
            >
              Queue thermal {mode === 'receipt' ? 'receipt' : 'kitchen ticket'}
            </button>
          )}
          <button type="button" className="primary" onClick={triggerPrint}>
            Print / Save PDF ({widthMm}mm)
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
        </>
      }
    >
      <div className="action-row" style={{ marginBottom: 12 }}>
        <button type="button" className={mode === 'receipt' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setMode('receipt')}>
          Customer Receipt
        </button>
        <button type="button" className={mode === 'kitchen' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setMode('kitchen')}>
          Kitchen Ticket (No Prices)
        </button>
        <button type="button" className={widthMm === '58' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setWidthMm('58')}>
          58mm
        </button>
        <button type="button" className={widthMm === '80' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setWidthMm('80')}>
          80mm
        </button>
      </div>

      {printNote && (
        <div className="notice compact-notice" role="alert" style={{ marginBottom: 10 }}>
          <span>{printNote}</span>
        </div>
      )}

      <div className={`thermal-preview thermal-preview-${widthMm} printable-receipt`}>
        <div className="thermal-center">
          <strong>{printModel.branchName}</strong>
          <div>{mode === 'receipt' ? 'INTERNAL OPERATIONAL RECEIPT' : 'KITCHEN PREPARATION TICKET'}</div>
          <div>{isReprint ? `REPRINT${reprintCopy ? ` #${reprintCopy}` : ''}` : 'ORIGINAL'}</div>
          {printModel.receiptRef && mode === 'receipt' && <div>REF: {printModel.receiptRef}</div>}
          <div>ORDER #{printModel.orderRef} · {printModel.orderState}</div>
          {printModel.timestamp && <div>{printModel.timestamp}</div>}
          {printModel.registerLabel && <div>Register: {printModel.registerLabel}</div>}
        </div>
        <hr />
        <div className="thermal-lines">
          {printModel.lines.map((l, idx) => (
            <div key={idx} className="thermal-line">
              <span style={{ overflowWrap: 'anywhere', wordBreak: 'break-word' }}>
                {l.quantity}× {l.description}
                {mode === 'receipt' && typeof l.unitCentavos === 'number' && l.unitCentavos > 0 && l.quantity > 1 && (
                  <small style={{ display: 'block' }}>{l.quantity} × {money(l.unitCentavos)}</small>
                )}
                {l.modifiers && l.modifiers.length > 0 && (
                  <small style={{ display: 'block' }}>{l.modifiers.join(', ')}</small>
                )}
              </span>
              {mode === 'receipt' && <span className="mono-num">{typeof l.lineTotalCentavos === 'number' ? money(l.lineTotalCentavos) : ''}</span>}
            </div>
          ))}
        </div>
        {mode === 'receipt' && (
          <>
            <hr />
            {computedSubtotal !== null && (
              <div className="thermal-line"><span>SUBTOTAL</span><span className="mono-num">{money(computedSubtotal)}</span></div>
            )}
            {hasDiscount && (
              <div className="thermal-line"><span>{printModel.discountLabel || 'DISCOUNT'}</span><span className="mono-num">-{money(printModel.discountCentavos)}</span></div>
            )}
            {hasDelivery && (
              <div className="thermal-line"><span>DELIVERY FEE</span><span className="mono-num">{money(printModel.deliveryCentavos)}</span></div>
            )}
            <div className="thermal-line"><strong>TOTAL</strong><strong className="mono-num">{money(printModel.totalCentavos)}</strong></div>
            <div className="thermal-line"><span>PAID</span><span className="mono-num">{money(printModel.paidCentavos)}</span></div>
            {printModel.tenders.map((t, idx) => (
              <div key={idx} className="thermal-line">
                <span>{t.label}{t.reference ? ` (${t.reference})` : ''}</span>
                <span className="mono-num">{money(t.amountCentavos)}</span>
              </div>
            ))}
            {typeof printModel.totalReceivedCentavos === 'number' && printModel.totalReceivedCentavos > 0 && (
              <div className="thermal-line"><span>RECEIVED</span><span className="mono-num">{money(printModel.totalReceivedCentavos)}</span></div>
            )}
            {typeof printModel.changeCentavos === 'number' && printModel.changeCentavos > 0 && (
              <div className="thermal-line"><strong>CHANGE</strong><strong className="mono-num">{money(printModel.changeCentavos)}</strong></div>
            )}
            {footerNote && footerNote.trim() && (
              <>
                <hr />
                <div className="thermal-center receipt-footer-preview">{footerNote.trim()}</div>
              </>
            )}
            <hr />
            <div className="thermal-center thermal-disclaimer">
              NON-VAT · INTERNAL OPERATIONAL RECEIPT ONLY.<br />
              NOT AN OFFICIAL BIR SALES INVOICE.
            </div>
          </>
        )}
        {mode === 'kitchen' && (
          <>
            <hr />
            <div className="thermal-center thermal-disclaimer">
              KITCHEN COPY · PRICES CONCEALED
            </div>
          </>
        )}
      </div>
    </Dialog>
  );
}
