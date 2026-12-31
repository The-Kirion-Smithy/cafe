import {
  assertBlindBarrierRespected,
  canPerformAction,
  deriveCounterViewModel,
  getBlockedOperationReason,
  resolveCloseWorkflowStep,
  type CounterViewModel,
  type LifecycleSnapshot,
  type PosShiftAction,
  type PosShiftProjectionDto,
  type PosShiftState,
} from '@forge/operational-lifecycle';
import type {Row} from '../qualification-api';

export interface CafeLifecycleCustody {
  readonly shiftId: string;
  readonly drawerId: string;
  readonly terminalId: string;
  readonly cashierId: string;
  readonly epoch: number;
  readonly version: number;
  readonly dbState: string;
  readonly businessDate: string;
  readonly registerLabel: string;
  readonly countVersion: number | null;
  readonly varianceNote: string | null;
  readonly hasVarianceApproval: boolean;
  readonly approvalId: string | null;
  readonly approvalReason: string | null;
}

export interface CafeShiftLifecycleResponse {
  readonly snapshot: LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjectionDto>;
  readonly custody: CafeLifecycleCustody | null;
  readonly lastClosedShiftId: string | null;
  readonly lastClosingReference: string | null;
}

export {
  assertBlindBarrierRespected,
  canPerformAction,
  deriveCounterViewModel,
  getBlockedOperationReason,
  resolveCloseWorkflowStep,
  type CounterViewModel,
  type LifecycleSnapshot,
  type PosShiftAction,
  type PosShiftProjectionDto,
  type PosShiftState,
};

/**
 * Fallback fail-closed lifecycle snapshot ONLY for legacy mock fixtures that stub /sales/current-shift
 * without yet stubbing /sales/shift-lifecycle. Never fabricates expected cash or unlocks when closed.
 */
export function buildFallbackLifecycleSnapshot(
  currentShift: Row | null | undefined,
  canOpen: boolean,
  canCount: boolean,
  canClose: boolean,
): LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjectionDto> {
  const rawState = typeof currentShift?.state === 'string' ? currentShift.state : null;
  const currentState: PosShiftState =
    !currentShift || rawState === 'Closed'
      ? 'CLOSED'
      : rawState === 'Open'
        ? 'ACTIVE'
        : rawState === 'Paused'
          ? 'PAUSED'
          : rawState === 'ClosingBlindCount'
            ? 'CLOSING_BLIND_COUNT'
            : rawState === 'Counted'
              ? 'CLOSING_RECONCILIATION'
              : rawState === 'ClosingAuthorization'
                ? 'CLOSING_AUTHORIZATION'
                : 'CLOSED';

  const operationalSurface =
    currentState === 'ACTIVE'
      ? 'UNLOCKED'
      : currentState === 'CLOSING_BLIND_COUNT' ||
          currentState === 'CLOSING_RECONCILIATION' ||
          currentState === 'CLOSING_AUTHORIZATION'
        ? 'PROGRESSIVE_STEP'
        : 'LOCKED';

  const allowedActions: PosShiftAction[] = [];
  if (currentState === 'CLOSED' && canOpen) allowedActions.push('OPEN_SHIFT');
  if (currentState === 'ACTIVE') {
    if (canOpen) allowedActions.push('PAUSE_SHIFT');
    if (canCount) allowedActions.push('INITIATE_CLOSE');
  }
  if (currentState === 'PAUSED') {
    if (canOpen) allowedActions.push('RESUME_SHIFT');
    if (canCount) allowedActions.push('INITIATE_CLOSE');
  }
  if (currentState === 'CLOSING_BLIND_COUNT' && canCount) allowedActions.push('SUBMIT_BLIND_COUNT');
  if (currentState === 'CLOSING_RECONCILIATION' && canClose) allowedActions.push('FINALIZE_CLOSE');

  const blockedMessage =
    currentState === 'CLOSED'
      ? 'Counter is locked because no shift is active. Start a shift first.'
      : currentState === 'PAUSED'
        ? 'Counter is locked while the current shift is paused. Resume the shift first.'
        : currentState === 'CLOSING_BLIND_COUNT'
          ? 'Counter is locked while shift blind cash count is in progress.'
          : currentState === 'CLOSING_RECONCILIATION'
            ? 'Counter is locked while shift reconciliation is in progress.'
            : 'Counter is locked pending supervisor variance authorization.';

  const blockedOperations: Record<string, string> =
    currentState === 'ACTIVE'
      ? {}
      : {
          CREATE_ORDER: `CREATE_ORDER: ${blockedMessage}`,
          RECORD_PAYMENT: `RECORD_PAYMENT: ${blockedMessage}`,
          RECORD_DRAWER_PAYOUT: `RECORD_DRAWER_PAYOUT: ${blockedMessage}`,
          LOG_OPERATIONAL_SPOILAGE: `LOG_OPERATIONAL_SPOILAGE: ${blockedMessage}`,
        };

  return {
    lifecycleId: 'pos_shift_cash_lifecycle',
    currentState,
    stateLabel:
      currentState === 'ACTIVE'
        ? 'Shift Active'
        : currentState === 'PAUSED'
          ? 'Shift Paused'
          : currentState === 'CLOSING_BLIND_COUNT'
            ? 'Closing: Blind Cash Count'
            : currentState === 'CLOSING_RECONCILIATION'
              ? 'Closing: Reconciliation & Review'
              : currentState === 'CLOSING_AUTHORIZATION'
                ? 'Closing: Variance Authorization'
                : 'Register Closed',
    operationalSurface,
    blindPhase: currentState === 'CLOSING_BLIND_COUNT',
    allowedActions,
    blockedOperations,
    redactedFields:
      currentState === 'CLOSING_BLIND_COUNT'
        ? ['expected_cash_centavos', 'cash_variance_centavos', 'total_cash_sales_centavos']
        : currentState === 'ACTIVE' || currentState === 'PAUSED'
          ? ['expected_cash_centavos', 'cash_variance_centavos']
          : [],
    data: {
      activeShiftId: currentShift ? 1 : null,
      workstationName: null,
      openingFloatCentavos: 0,
      pauseReason: typeof currentShift?.pauseReason === 'string' ? currentShift.pauseReason : null,
      pausedAtUtc: typeof currentShift?.pausedAt === 'string' ? currentShift.pausedAt : null,
      closeReason: typeof currentShift?.closeReason === 'string' ? currentShift.closeReason : null,
      countedCashCentavos: null,
      expectedCashCentavos: null,
      cashVarianceCentavos: null,
      retainedFloatCentavos: null,
      remittedCashCentavos: null,
      requiresVarianceAuthorization: false,
      lastClosedSummary: null,
      suggestedOpeningFloatCentavos: 0,
      version: typeof currentShift?.version === 'number' ? currentShift.version : 0,
    },
  };
}
