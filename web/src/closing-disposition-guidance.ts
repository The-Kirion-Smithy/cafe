export function closingDispositionGuidance(mode: string, retainedFloat: string): string {
  switch (mode) {
    case 'FullTurnover':
      return 'Full turnover: independently approve and complete a drawer drop before counting, then count zero cash.';
    case 'RetainedFloat':
      return `Retained float: count ${retainedFloat} remaining cash. Drop only the excess through the approved drawer workflow.`;
    case 'NextShiftTransfer':
      return 'Next shift transfer: verify the transfer of counted cash before close.';
    case 'TreasuryDeposit':
      return 'Treasury deposit: count zero cash after approved drops and verify the deposit reference before close.';
    default:
      return 'Closing disposition mode requires manager review.';
  }
}
