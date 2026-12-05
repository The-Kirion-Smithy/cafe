import {useState} from 'react';
import {Dialog} from './Dialog';
import {money,type Row} from '../qualification-api';
import {str} from '../qualification-shared';

export interface ReceiptPreviewProps {
  open: boolean;
  onClose: () => void;
  order: Row | null;
  branchName?: string;
  onQueueThermal?: (kind: 'CustomerReceipt' | 'KitchenTicket') => void;
  busy?: boolean;
}

/**
 * 58mm / 80mm thermal receipt & kitchen ticket preview adapted from the Café Yza ERP
 * prototype donor. Always carries mandatory Non-VAT / Internal Operational disclaimer.
 */
export function ReceiptPreviewModal({
  open,
  onClose,
  order,
  branchName = 'Café Yza',
  onQueueThermal,
  busy = false,
}: ReceiptPreviewProps) {
  const [widthMm, setWidthMm] = useState<'58' | '80'>('80');
  const [mode, setMode] = useState<'receipt' | 'kitchen'>('receipt');
  if (!order) return null;

  const lines = Array.isArray(order.lines)
    ? (order.lines as Row[])
    : [{ description: order.description, quantity: order.quantity, unitCentavos: order.totalCentavos }];
  const orderRef = str(order.saleId).slice(0, 8).toUpperCase();

  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={mode === 'receipt' ? 'Thermal Receipt Preview' : 'Kitchen Ticket Preview'}
      subtitle="Internal operational copy · Non-VAT / Non-Fiscal"
      variant="modal"
      size="md"
      footer={
        <>
          {onQueueThermal && (
            <button
              type="button"
              className="primary"
              disabled={busy}
              onClick={() => onQueueThermal(mode === 'receipt' ? 'CustomerReceipt' : 'KitchenTicket')}
            >
              Queue native {mode === 'receipt' ? 'receipt' : 'kitchen ticket'}
            </button>
          )}
          <button type="button" className="secondary" onClick={() => window.print()}>
            Browser print ({widthMm}mm)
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

      <div className={`thermal-preview thermal-preview-${widthMm}`}>
        <div className="thermal-center">
          <strong>{branchName}</strong>
          <div>{mode === 'receipt' ? 'INTERNAL OPERATIONAL RECEIPT' : 'KITCHEN PREPARATION TICKET'}</div>
          <div>ORDER #{orderRef} · {str(order.state)}</div>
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
