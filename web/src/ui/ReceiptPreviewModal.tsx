import {useEffect,useState} from 'react';
import {Dialog} from './Dialog';
import {humanStatus} from './Humanize';
import {money,type Row} from '../qualification-api';
import {str} from '../qualification-shared';

export interface ReceiptPreviewProps {
  open: boolean;
  onClose: () => void;
  order: Row | null;
  tenders?: Row[];
  branchName?: string;
  footerNote?: string;
  defaultWidthMm?: '58' | '80';
  receiptRef?: string;
  isReprint?: boolean;
  reprintCopy?: number;
  onQueueThermal?: (kind: 'CustomerReceipt' | 'KitchenTicket') => void;
  busy?: boolean;
}

/**
 * 58mm / 80mm thermal receipt & kitchen ticket preview.
 * Preserves immutable transaction data, authoritative sequence references, and mandatory
 * Non-VAT / Internal Operational receipt notices while applying supported branch footer & width config.
 */
export function ReceiptPreviewModal({
  open,
  onClose,
  order,
  tenders = [],
  branchName = 'Café Branch',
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

  if (!order) return null;

  const lines = Array.isArray(order.lines)
    ? (order.lines as Row[])
    : [{ description: order.description, quantity: order.quantity, unitCentavos: order.totalCentavos }];
  const orderRef = str(order.saleId).slice(0, 6).toUpperCase();
  const confirmedTenders = tenders.filter(t => t.state === 'Confirmed');
  const totalReceived = confirmedTenders.reduce((acc, t) => acc + (typeof t.receivedCentavos === 'number' ? t.receivedCentavos : typeof t.amountCentavos === 'number' ? t.amountCentavos : 0), 0);
  const totalApplied = confirmedTenders.reduce((acc, t) => acc + (typeof t.amountCentavos === 'number' ? t.amountCentavos : 0), 0);
  const changeCentavos = Math.max(0, totalReceived - totalApplied);

  function triggerPrint() {
    try {
      setPrintNote('');
      window.print();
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
          <strong>{branchName}</strong>
          <div>{mode === 'receipt' ? 'INTERNAL OPERATIONAL RECEIPT' : 'KITCHEN PREPARATION TICKET'}</div>
          <div>{isReprint ? `REPRINT${reprintCopy ? ` #${reprintCopy}` : ''}` : 'ORIGINAL'}</div>
          {receiptRef && mode === 'receipt' && <div>REF: {receiptRef}</div>}
          <div>ORDER #{orderRef} · {humanStatus(order.state)}</div>
        </div>
        <hr />
        <div className="thermal-lines">
          {lines.map((l, idx) => (
            <div key={idx} className="thermal-line">
              <span>{str(l.quantity)}× {str(l.description)}</span>
              {mode === 'receipt' && <span className="mono-num">{typeof l.lineTotalCentavos === 'number' ? money(l.lineTotalCentavos) : ''}</span>}
            </div>
          ))}
        </div>
        {mode === 'receipt' && (
          <>
            <hr />
            <div className="thermal-line"><strong>TOTAL</strong><strong className="mono-num">{money(order.totalCentavos)}</strong></div>
            <div className="thermal-line"><span>PAID</span><span className="mono-num">{money(order.paidCentavos)}</span></div>
            {confirmedTenders.map((t, idx) => (
              <div key={String(t.tenderId ?? idx)} className="thermal-line">
                <span>
                  {t.kind === 'Cash' ? 'Cash' : (typeof t.channel === 'string' && t.channel ? humanStatus(t.channel) : 'Electronic')}
                  {typeof t.evidenceReference === 'string' && t.evidenceReference ? ` (${t.evidenceReference})` : ''}
                </span>
                <span className="mono-num">{money(t.amountCentavos)}</span>
              </div>
            ))}
            {totalReceived > 0 && (
              <div className="thermal-line"><span>RECEIVED</span><span className="mono-num">{money(totalReceived)}</span></div>
            )}
            {changeCentavos > 0 && (
              <div className="thermal-line"><strong>CHANGE</strong><strong className="mono-num">{money(changeCentavos)}</strong></div>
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
