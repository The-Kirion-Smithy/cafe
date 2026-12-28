import {quantity, type Row} from '../qualification-api';
import {humanStatus} from '../ui/Humanize';

export type PurchaseDraft = {selection: string; qty: string; ceiling: string; unit: string};

// FB-01B: keep closed until the exact W02 contract and real-host qualification are independently accepted.
export const standardUnitSubmissionQualified = false;

export function unitText(unit: unknown): string {
  return typeof unit === 'string' && unit.trim() ? unit : 'base unit unavailable';
}

export function alternateUnits(base: unknown): string[] {
  if (base === 'g') return ['kg'];
  if (base === 'ml') return ['L'];
  if (base === 'each') return ['piece'];
  return [];
}

export function enteredQuantity(
  value: string,
  entered: string,
  base: unknown,
): {quantity: number; unit?: string} {
  const amount = quantity(value);
  if (!entered) return {quantity: amount};
  if (!standardUnitSubmissionQualified || !alternateUnits(base).includes(entered)) {
    throw Error('Entered-unit submission is not qualified for this item.');
  }
  return {quantity: amount, unit: entered};
}

export function formatBatchHeadline(batch: Row, supplierLabel: string): string {
  const kindText = humanStatus(batch.kind);
  const count = Array.isArray(batch.lineIds) ? batch.lineIds.length : 0;
  return `${kindText} · ${supplierLabel} · ${count} ${count === 1 ? 'line' : 'lines'}`;
}
