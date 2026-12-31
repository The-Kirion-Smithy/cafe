export type OperationalSurface = 'LOCKED' | 'UNLOCKED' | 'PROGRESSIVE_STEP';

export type PosShiftState =
  | 'CLOSED'
  | 'ACTIVE'
  | 'PAUSED'
  | 'CLOSING_BLIND_COUNT'
  | 'CLOSING_RECONCILIATION'
  | 'CLOSING_AUTHORIZATION';

export type PosShiftAction =
  | 'OPEN_SHIFT'
  | 'PAUSE_SHIFT'
  | 'RESUME_SHIFT'
  | 'INITIATE_CLOSE'
  | 'SUBMIT_BLIND_COUNT'
  | 'REQUEST_VARIANCE_AUTHORIZATION'
  | 'FINALIZE_CLOSE'
  | 'AUTHORIZE_AND_FINALIZE_CLOSE';

export type PosOperationalCommand =
  | 'CREATE_ORDER'
  | 'RECORD_PAYMENT'
  | 'RECORD_DRAWER_PAYOUT'
  | 'LOG_OPERATIONAL_SPOILAGE';

export interface PosShiftSummaryDto {
  readonly shiftId: number;
  readonly workstationName: string;
  readonly openedByUserId: number;
  readonly closedByUserId: number;
  readonly varianceApprovedByUserId?: number | null;
  readonly closeReason: string;
  readonly openingFloatCentavos: number;
  readonly countedCashCentavos: number;
  readonly expectedCashCentavos: number;
  readonly cashVarianceCentavos: number;
  readonly remittedCashCentavos: number;
  readonly retainedFloatCentavos: number;
  readonly varianceFlagged: boolean;
  readonly metersDeferred: boolean;
  readonly openedAtUtc: string;
  readonly closedAtUtc: string;
}

export interface PosShiftProjectionDto {
  readonly activeShiftId: number | null;
  readonly workstationName: string | null;
  readonly openedByUserId?: number | null;
  readonly openedAtUtc?: string | null;
  readonly openingFloatCentavos: number;
  readonly pauseReason: string | null;
  readonly pausedAtUtc?: string | null;
  readonly closeReason: string | null;
  readonly countedCashCentavos?: number | null;
  readonly expectedCashCentavos?: number | null;
  readonly cashVarianceCentavos?: number | null;
  readonly retainedFloatCentavos?: number | null;
  readonly remittedCashCentavos?: number | null;
  readonly requiresVarianceAuthorization: boolean;
  readonly lastClosedSummary: PosShiftSummaryDto | null;
  readonly suggestedOpeningFloatCentavos: number;
  readonly version: number;
}

export interface LifecycleSnapshot<
  TState extends string = PosShiftState,
  TAction extends string = PosShiftAction,
  TData = PosShiftProjectionDto,
> {
  readonly lifecycleId: string;
  readonly currentState: TState;
  readonly stateLabel: string;
  readonly operationalSurface: OperationalSurface;
  readonly blindPhase: boolean;
  readonly allowedActions: readonly TAction[];
  readonly blockedOperations: Readonly<Record<string, string>>;
  readonly redactedFields: readonly string[];
  readonly data: TData;
}

export type CloseWorkflowStep = 'NONE' | 'BLIND_COUNT' | 'RECONCILIATION' | 'AUTHORIZATION';

export interface CounterViewModel {
  readonly isOperationalUnlocked: boolean;
  readonly lockBannerTitle: string | null;
  readonly lockBannerGuidance: string | null;
  readonly primaryAction: PosShiftAction | null;
  readonly closeWorkflowStep: CloseWorkflowStep;
  readonly showExpectedCash: boolean;
}

const REDACTED_STATES: ReadonlySet<string> = new Set([
  'ACTIVE',
  'PAUSED',
  'CLOSING_BLIND_COUNT',
]);

export function canPerformAction<TAction extends string>(
  snapshot: LifecycleSnapshot<string, TAction, unknown>,
  action: TAction,
): boolean {
  return snapshot.allowedActions.includes(action);
}

export function getBlockedOperationReason(
  snapshot: LifecycleSnapshot<string, string, unknown>,
  operation: PosOperationalCommand | string,
): string | null {
  if (snapshot.operationalSurface === 'UNLOCKED') {
    return null;
  }
  return snapshot.blockedOperations[operation] ?? 'Operational surface is currently locked.';
}

export function resolveCloseWorkflowStep(
  snapshot: LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjectionDto>,
): CloseWorkflowStep {
  switch (snapshot.currentState) {
    case 'CLOSING_BLIND_COUNT':
      return 'BLIND_COUNT';
    case 'CLOSING_RECONCILIATION':
      return 'RECONCILIATION';
    case 'CLOSING_AUTHORIZATION':
      return 'AUTHORIZATION';
    default:
      return 'NONE';
  }
}

export function assertBlindBarrierRespected(
  snapshot: LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjectionDto>,
): { readonly ok: boolean; readonly violations: readonly string[] } {
  const violations: string[] = [];
  const isBlindState = snapshot.currentState === 'CLOSING_BLIND_COUNT';
  const mustRedact = snapshot.blindPhase || REDACTED_STATES.has(snapshot.currentState);

  if (isBlindState && !snapshot.blindPhase) {
    violations.push('BLIND_STATE_MISSING_BLIND_PHASE_FLAG');
  }
  if (snapshot.blindPhase || isBlindState) {
    if (snapshot.operationalSurface === 'UNLOCKED') {
      violations.push('BLIND_PHASE_SURFACE_MUST_NOT_BE_UNLOCKED');
    }
  }
  if (mustRedact) {
    if (snapshot.data.expectedCashCentavos != null) {
      violations.push('EXPECTED_CASH_LEAKED_DURING_REDACTED_STATE');
    }
    if (snapshot.data.cashVarianceCentavos != null) {
      violations.push('CASH_VARIANCE_LEAKED_DURING_REDACTED_STATE');
    }
  }
  return { ok: violations.length === 0, violations };
}

export function deriveCounterViewModel(
  snapshot: LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjectionDto>,
): CounterViewModel {
  const closeWorkflowStep = resolveCloseWorkflowStep(snapshot);

  if (snapshot.currentState === 'ACTIVE' && snapshot.operationalSurface === 'UNLOCKED') {
    return {
      isOperationalUnlocked: true,
      lockBannerTitle: null,
      lockBannerGuidance: null,
      primaryAction: canPerformAction(snapshot, 'INITIATE_CLOSE') ? 'INITIATE_CLOSE' : null,
      closeWorkflowStep: 'NONE',
      showExpectedCash: false,
    };
  }

  const primaryAction = snapshot.allowedActions[0] ?? null;

  if (snapshot.currentState === 'CLOSED') {
    return {
      isOperationalUnlocked: false,
      lockBannerTitle: 'Register Closed',
      lockBannerGuidance: 'Start a validated shift to unlock counter orders and payments.',
      primaryAction,
      closeWorkflowStep: 'NONE',
      showExpectedCash: false,
    };
  }

  if (snapshot.currentState === 'PAUSED') {
    return {
      isOperationalUnlocked: false,
      lockBannerTitle: 'Shift Paused',
      lockBannerGuidance: 'Resume your active shift to continue taking counter orders.',
      primaryAction,
      closeWorkflowStep: 'NONE',
      showExpectedCash: false,
    };
  }

  if (snapshot.currentState === 'CLOSING_BLIND_COUNT') {
    return {
      isOperationalUnlocked: false,
      lockBannerTitle: 'Shift Closeout In Progress',
      lockBannerGuidance: 'Submit your blind cash denomination count to continue to reconciliation.',
      primaryAction,
      closeWorkflowStep,
      showExpectedCash: false,
    };
  }

  if (snapshot.currentState === 'CLOSING_RECONCILIATION') {
    return {
      isOperationalUnlocked: false,
      lockBannerTitle: 'Reconciliation Review',
      lockBannerGuidance: snapshot.data.requiresVarianceAuthorization
        ? 'Cash variance exceeds shop tolerance. Request supervisor authorization.'
        : 'Review reconciliation figures and finalize shift closeout.',
      primaryAction,
      closeWorkflowStep,
      showExpectedCash: true,
    };
  }

  if (snapshot.currentState === 'CLOSING_AUTHORIZATION') {
    return {
      isOperationalUnlocked: false,
      lockBannerTitle: 'Supervisor Variance Authorization Required',
      lockBannerGuidance: 'Awaiting authorized Owner or Supervisor sign-off before closing shift.',
      primaryAction,
      closeWorkflowStep,
      showExpectedCash: true,
    };
  }

  // Fail closed for any unrecognized or corrupted lifecycle state (never expose expected cash)
  return {
    isOperationalUnlocked: false,
    lockBannerTitle: 'Register Locked',
    lockBannerGuidance: 'Refresh shift status from the server before taking counter orders.',
    primaryAction: null,
    closeWorkflowStep: 'NONE',
    showExpectedCash: false,
  };
}
