import {cents, money, type Row} from '../qualification-api';
import {shortCode} from '../ui/Humanize';

/**
 * Pure presentation and financial view-model helpers for Point of Sale.
 * Does not mutate server state or override authoritative server calculations.
 */
export function tryParseCents(value: string): number | null {
  if (!value.trim()) return null;
  try {
    return cents(value);
  } catch {
    return null;
  }
}

export function formatManilaTime(value: unknown): string {
  if (typeof value !== 'string' || !value) return '—';
  const parsed = new Date(value);
  if (Number.isNaN(parsed.getTime())) return '—';
  return new Intl.DateTimeFormat('en-PH', {
    timeZone: 'Asia/Manila',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  }).format(parsed);
}

export function receiptReference(order: Row | undefined): string | undefined {
  const receipt = order?.receipt as Row | null | undefined;
  if (!receipt || typeof receipt.sequenceNumber !== 'number') return undefined;
  return 'RCP-' + String(receipt.sequenceNumber).padStart(6, '0');
}

export function formatOrderShortRef(saleId: unknown): string {
  return shortCode(saleId, '#');
}

export function isOrderPaid(order: Row | undefined | null): boolean {
  return (
    !!order &&
    typeof order.totalCentavos === 'number' &&
    Number.isSafeInteger(order.totalCentavos) &&
    order.paidCentavos === order.totalCentavos
  );
}

export function summarizeOrderItems(order: Row): string {
  if (Array.isArray(order.lines) && order.lines.length > 0) {
    return (order.lines as Row[])
      .map((line) => `${String(line.quantity ?? '')}× ${String(line.description ?? '')}`)
      .join(', ');
  }
  return `${String(order.quantity ?? '')}× ${String(order.description ?? '')}`;
}

export function summarizeConfirmedTenders(tenders: Row[] | undefined, saleId: unknown): string {
  const confirmed = (tenders ?? []).filter(
    (tender) => tender.saleId === saleId && tender.state === 'Confirmed',
  );
  if (!confirmed.length) return '—';
  return confirmed
    .map((tender) =>
      tender.kind === 'Cash'
        ? `Cash ${money(tender.amountCentavos)}`
        : `${String(tender.channel ?? '')} ${money(tender.amountCentavos)}`,
    )
    .join(' + ');
}
