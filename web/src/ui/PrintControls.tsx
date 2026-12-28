import {useCallback,useEffect,useMemo,useRef,useState} from 'react';
import {ApiError,has,reason as formatError,type Effective} from '../iam';
import {erp,id,money,read,uid,type Operation,type Receipt,type Row} from '../qualification-api';
import {operationalBuild,businessProfile} from '../qualification-mode';
import {configureNativePrinter,dispatchNativePrintJob,getNativePrintBridgeAvailability,type NativePrintBridgeResponse} from '../native-print-bridge';
import {Dialog} from './Dialog';
import {humanStatus} from './Humanize';
import {buildShiftCloseInnerHtml,printIsolatedReceiptDocument,syncBodyReceiptPrintPortal} from './ReceiptPrint';

function str(v: unknown, fallback = '—') {
  return typeof v === 'string' && v.trim() ? v : fallback;
}

function fmtTs(v: unknown) {
  if (typeof v !== 'string' || !v) return '—';
  const d = new Date(v);
  if (Number.isNaN(d.getTime())) return v;
  return new Intl.DateTimeFormat('en-PH', {
    timeZone: 'Asia/Manila',
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  }).format(d);
}

function varianceClassification(centavos: unknown, statusRaw: unknown): { tone: 'balanced' | 'shortage' | 'overage'; label: string } {
  const n = typeof centavos === 'number' && Number.isSafeInteger(centavos) ? centavos : 0;
  if (n < 0) return { tone: 'shortage', label: `Cash shortage · ${humanStatus(statusRaw)}` };
  if (n > 0) return { tone: 'overage', label: `Cash overage · ${humanStatus(statusRaw)}` };
  return { tone: 'balanced', label: `Balanced · ${humanStatus(statusRaw)}` };
}

export function ShiftCloseThermalPanel({
  branch,
  effective,
  terminalId,
  rev,
  last,
  busy,
  run,
  onError,
  compact = false,
  view = 'all',
  footerNote,
  registers = [],
}: {
  branch: string;
  effective: Effective;
  terminalId?: string;
  rev: number;
  last: Receipt | null;
  busy: boolean;
  run: (op: () => Operation) => void;
  onError: (e: unknown) => void;
  compact?: boolean;
  view?: 'all' | 'latest-only' | 'history-and-queue' | 'printer-config';
  footerNote?: string;
  registers?: Row[];
}) {
  const [summaries, setSummaries] = useState<Row[]>([]);
  const [jobs, setJobs] = useState<Row[]>([]);
  const [configs, setConfigs] = useState<Row[]>([]);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [reason, setReason] = useState('');
  const [previewSummary, setPreviewSummary] = useState<Row | null>(null);
  const [previewWidth, setPreviewWidth] = useState<'58' | '80'>('80');
  const [printAlert, setPrintAlert] = useState('');
  const awaitingReceipt = useRef(false);
  const [cfgTerminal, setCfgTerminal] = useState(terminalId ?? '');
  const [transportKind, setTransportKind] = useState('BluetoothClassic');
  const [deviceName, setDeviceName] = useState('80mm Thermal Printer');
  const [deviceAddress, setDeviceAddress] = useState('');
  const [paperWidth, setPaperWidth] = useState('80');
  const [encoding, setEncoding] = useState('CP437');
  const [nativeBusy, setNativeBusy] = useState(false);
  const [nativeResult, setNativeResult] = useState<NativePrintBridgeResponse | null>(null);
  const nativeLock = useRef(false);
  const nativeScope = useRef(0);
  const loadVersion = useRef(0);
  const automaticAttempts = useRef(new Set<string>());
  const nativeAvailable = getNativePrintBridgeAvailability().available;
  useEffect(() => () => { nativeScope.current++; }, [branch, effective, terminalId]);

  const canReadSummary = has(effective, 'sales', 'report.read') || has(effective, 'sales', 'shift.read');
  const canReadJobs = canReadSummary || has(effective, 'sales', 'approve-close') || has(effective, 'sales', 'register.manage');
  const canWritePrint = has(effective, 'sales', 'close') || has(effective, 'sales', 'approve-close') || has(effective, 'sales', 'register.manage');
  const canTestPrint = has(effective, 'sales', 'close') || has(effective, 'sales', 'register.manage');
  const canManagePrinter = has(effective, 'sales', 'register.manage');

  useEffect(() => {
    if (terminalId && !cfgTerminal) setCfgTerminal(terminalId);
    else if (!cfgTerminal && registers.length > 0 && typeof registers[0].terminalId === 'string') {
      setCfgTerminal(String(registers[0].terminalId));
    }
  }, [terminalId, cfgTerminal, registers]);

  useEffect(() => {
    const activeCfg = configs.find(c => !terminalId || c.terminalId === terminalId);
    if (activeCfg && (activeCfg.paperWidthMm === 58 || activeCfg.paperWidthMm === 80)) {
      setPreviewWidth(activeCfg.paperWidthMm === 58 ? '58' : '80');
    }
  }, [configs, terminalId]);

  const load = useCallback(async () => {
    const version = ++loadVersion.current;
    setSummaries([]); setJobs([]); setConfigs([]);
    if (!canReadJobs) return;
    setLoading(true);
    setLoadError('');
    try {
      const [s, j, c] = await Promise.all([
        canReadSummary ? read<Row[]>(branch, 'erp', 'shift-close-summaries?limit=20&offset=0') : Promise.resolve([]),
        read<Row[]>(branch, 'erp', `thermal-print-jobs?limit=30&offset=0${terminalId ? `&terminalId=${encodeURIComponent(terminalId)}` : ''}`),
        canManagePrinter || has(effective, 'sales', 'shift.read')
          ? read<Row[]>(branch, 'erp', 'printer-configs?limit=20&offset=0')
          : Promise.resolve([]),
      ]);
      if (version !== loadVersion.current) return;
      setSummaries(Array.isArray(s) ? s : []);
      setJobs(Array.isArray(j) ? j : []);
      setConfigs(Array.isArray(c) ? c : []);
    } catch (e) {
      if (version !== loadVersion.current) return;
      setLoadError(formatError(e));
      if (e instanceof ApiError && (e.status === 401 || e.status === 403)) onError(e);
    } finally {
      if (version === loadVersion.current) setLoading(false);
    }
  }, [branch, canManagePrinter, canReadJobs, canReadSummary, effective, onError, terminalId]);

  useEffect(() => {
    void load();
    return () => { loadVersion.current++; };
  }, [load, rev]);

  useEffect(() => {
    if (awaitingReceipt.current && last) {
      awaitingReceipt.current = false;
      setReason('');
    }
  }, [last]);

  useEffect(() => {
    if (operationalBuild || loading || busy || nativeBusy || !nativeAvailable || !terminalId || !canWritePrint) return;
    const job = jobs.find(j => j.terminalId === terminalId && j.status === 'Pending' && j.documentKind === 'ShiftClose' && j.isReprint === false &&
      !automaticAttempts.current.has(`${branch}/${String(j.jobId)}`) && configs.some(c => c.terminalId === terminalId && c.autoPrintShiftClose === true));
    if (job) {
      automaticAttempts.current.add(`${branch}/${String(job.jobId)}`);
      void printNative(job);
    }
  }, [jobs, configs, loading, busy, nativeBusy, nativeAvailable, terminalId, canWritePrint, branch]);

  function submitPrint(path: string, buildCommand: () => Row) {
    setLoadError('');
    awaitingReceipt.current = true;
    run(() => erp(path, buildCommand()));
  }

  async function printNative(job: Row) {
    if (nativeLock.current || busy || !nativeAvailable || !canWritePrint) return;
    nativeLock.current = true;
    const scope = nativeScope.current;
    setNativeBusy(true);
    setNativeResult(null);
    try {
      const config = configs.find(c => c.terminalId === job.terminalId);
      if (!config || !['BluetoothClassic', 'WindowsQueue'].includes(String(config.transportKind)) || !config.deviceAddress)
        throw new Error('Save a supported native printer configuration for this counter register first.');
      if (config.paperWidthMm !== 58 && config.paperWidthMm !== 80)
        throw new Error('Printer width must be 58mm or 80mm.');
      const target: Parameters<typeof configureNativePrinter>[0] = {
        branchId: id(branch), terminalId: id(job.terminalId), apiProfile: businessProfile,
        printerAddress: String(config.deviceAddress), printerName: String(config.deviceName), paperWidthMm: config.paperWidthMm as 58 | 80
      };
      const configured = await configureNativePrinter(target);
      if (scope !== nativeScope.current) return;
      if (!configured.ok) { setNativeResult(configured); return; }
      const result = await dispatchNativePrintJob({ ...target, jobId: id(job.jobId), isReprint: job.isReprint === true, copyNumber: Number(job.copyNumber) });
      if (scope !== nativeScope.current) return;
      setNativeResult(result);
      if (['DUPLICATE_JOB', 'JOB_UNCERTAIN', 'JOB_NOT_PENDING'].includes(result.code)) return;
      if (result.jobId !== job.jobId && result.outcome !== 'Uncertain') return;
      submitPrint('thermal-print-job-report', () => ({
        jobId: id(job.jobId), outcome: result.outcome,
        errorDetail: result.outcome === 'Delivered' ? null : `${result.code}: ${result.message}`.slice(0, 300)
      }));
    } catch (e) { setLoadError(formatError(e)); }
    finally { nativeLock.current = false; setNativeBusy(false); }
  }

  const showLatest = view === 'all' || view === 'latest-only';
  const showHistoryTable = view === 'all' || view === 'history-and-queue';
  const showQueue = view === 'all' || view === 'history-and-queue';
  const showPrinterConfig = (view === 'printer-config' || (!compact && view === 'all')) && canManagePrinter;
  const registerOptions = Array.from(new Map(registers.filter(r => typeof r.terminalId === 'string').map(r => [String(r.terminalId), r])).values());

  const shiftPreviewHtml = useMemo(() => {
    if (!previewSummary) return '';
    const doc = (previewSummary.summary ?? {}) as Row;
    const breakdown = Array.isArray(doc.tenderBreakdown) ? (doc.tenderBreakdown as Row[]) : [];
    const num = (v: unknown) => (typeof v === 'number' && Number.isFinite(v) ? v : 0);
    return buildShiftCloseInnerHtml({
      widthMm: previewWidth,
      branchName: str(doc.branchName, 'Café Branch'),
      closingReference: str(previewSummary.closingReference),
      businessDate: str(previewSummary.openingBusinessDate),
      cashierName: str(doc.cashierName),
      registerLabel: str(doc.registerLabel),
      openedAt: fmtTs(doc.openedAt ?? previewSummary.openedAt),
      closedAt: fmtTs(doc.closedAt ?? previewSummary.closedAt),
      openingFloatCentavos: num(doc.openingFloatCentavos),
      grossSalesCentavos: num(doc.grossSalesCentavos),
      refundsCentavos: num(doc.refundsCentavos),
      netSalesCentavos: num(doc.netSalesCentavos),
      tenderBreakdown: breakdown.map((b) => ({
        label: humanStatus(b.channel),
        count: num(b.tenderCount),
        netCentavos: num(b.netCentavos),
      })),
      voidedPaidCount: num(doc.voidedPaidOrderCount),
      unpaidVoidCount: num(doc.unpaidVoidOrderCount),
      cashInCentavos: num(doc.cashInCentavos),
      cashOutCentavos: num(doc.cashOutCentavos),
      cashDropCentavos: num(doc.cashDropCentavos),
      cashExpensesCentavos: num(doc.cashExpensesCentavos),
      expectedClosingCashCentavos: num(doc.expectedClosingCashCentavos),
      actualCountedCashCentavos: num(doc.actualCountedCashCentavos),
      signedVarianceCentavos: num(doc.signedVarianceCentavos),
      reconciliationStatus: humanStatus(doc.reconciliationStatus),
      approvingSupervisorName:
        typeof doc.approvingSupervisorName === 'string' && doc.approvingSupervisorName
          ? doc.approvingSupervisorName
          : undefined,
      closeReason: str(doc.closeReason, ''),
      footerNote,
    });
  }, [previewSummary, previewWidth, footerNote]);

  useEffect(() => {
    if (!previewSummary || !shiftPreviewHtml) {
      syncBodyReceiptPrintPortal(false, '', previewWidth);
      return;
    }
    syncBodyReceiptPrintPortal(true, shiftPreviewHtml, previewWidth);
    return () => {
      syncBodyReceiptPrintPortal(false, '', previewWidth);
    };
  }, [previewSummary, shiftPreviewHtml, previewWidth]);

  return (
    <div className="thermal-stack">
      {loadError && (
        <div className="notice" role="alert">
          <strong>Shift print data unavailable</strong>
          <span>{loadError}</span>
        </div>
      )}

      {showQueue && (
        <div className="notice" role="status">
          <strong>{nativeAvailable ? 'Native thermal printing ready' : 'Browser & PDF printing mode'}</strong>
          <span>{nativeAvailable ? 'Native dispatch checks your session, terminal, and server print job before sending to paper. Verify physical output.' : 'Physical thermal printer hardware is not attached to this browser. Use Print / Save PDF preview, or queue a reprint copy on the server.'}</span>
        </div>
      )}

      {nativeResult && <div className="notice" role="status"><strong>{humanStatus(nativeResult.code)}</strong><span>{nativeResult.message}</span>{nativeResult.requiresPhysicalVerification && <span>Paper output is uncertain. Inspect the printer and confirm result before retrying.</span>}</div>}

      {(showLatest || showHistoryTable) && (
        <section className="panel" aria-labelledby="shift-close-summaries-heading">
          <div className="panel-head">
            <div>
              <h2 id="shift-close-summaries-heading">{view === 'latest-only' ? 'Shift-Closing Receipt' : 'Closed Shift Receipts & Summaries'}</h2>
              <p className="muted">
                Generated automatically only after shift closure (expected cash stays private while a shift is open). Non-fiscal internal control copy.
              </p>
            </div>
            <button type="button" className="secondary" disabled={loading || busy || !canReadJobs} onClick={() => void load()}>
              {loading ? 'Refreshing…' : 'Refresh'}
            </button>
          </div>
          {!canReadSummary ? (
            <p className="muted">You do not have permission to view shift-close summaries.</p>
          ) : summaries.length === 0 ? (
            <p className="muted">No closed shift receipts recorded yet.</p>
          ) : (
            <>
              {showLatest && summaries[0] && (() => {
                const row = summaries[0];
                const doc = (row.summary ?? {}) as Row;
                const sid = String(row.shiftId ?? '');
                const breakdown = Array.isArray(doc.tenderBreakdown) ? (doc.tenderBreakdown as Row[]) : [];
                const varInfo = varianceClassification(doc.signedVarianceCentavos, doc.reconciliationStatus);
                return (
                  <div className="review-confirm-box" style={{ marginBottom: showHistoryTable ? 14 : 0 }} role="region" aria-label="Latest shift closing summary">
                    <div className="panel-head" style={{ marginBottom: 10 }}>
                      <div>
                        <strong>Latest Shift Receipt · {str(row.closingReference)}</strong>
                        <span className="muted" style={{ marginLeft: 8 }}>{humanStatus(doc.reconciliationStatus)} · {str(doc.registerLabel)}</span>
                      </div>
                      <div className="action-row">
                        <button type="button" className="primary compact-btn" onClick={() => { setPrintAlert(''); setPreviewSummary(row); }}>
                          Print Shift Receipt
                        </button>
                        {canWritePrint && (
                          <button
                            type="button"
                            className="secondary compact-btn"
                            disabled={busy}
                            onClick={() => {
                              const why = reason.trim() || 'Shift closing binder copy';
                              const src = uid();
                              submitPrint('shift-close-reprint', () => ({
                                sourceId: src,
                                jobId: uid(),
                                shiftId: id(sid),
                                reason: why,
                              }));
                            }}
                          >
                            Queue Reprint Copy
                          </button>
                        )}
                      </div>
                    </div>

                    <div className={`variance-banner ${varInfo.tone}`} role="status">
                      <div>
                        <strong>{varInfo.label}</strong>
                        <div style={{ fontSize: 13 }}>
                          Expected cash: <span className="mono-num">{money(doc.expectedClosingCashCentavos)}</span> · Actual counted: <span className="mono-num">{money(doc.actualCountedCashCentavos)}</span>
                        </div>
                      </div>
                      <strong className="mono-num" style={{ fontSize: '1.15rem' }}>
                        {typeof doc.signedVarianceCentavos === 'number' && doc.signedVarianceCentavos > 0 ? '+' : ''}
                        {money(doc.signedVarianceCentavos)}
                      </strong>
                    </div>

                    <dl className="report-detail">
                      <div><dt>Business date</dt><dd>{str(row.openingBusinessDate)}{row.closingBusinessDate && row.closingBusinessDate !== row.openingBusinessDate ? ` → ${str(row.closingBusinessDate)}` : ''}</dd></div>
                      <div><dt>Shift hours</dt><dd>{fmtTs(doc.openedAt ?? row.openedAt)} → {fmtTs(doc.closedAt ?? row.closedAt)}</dd></div>
                      <div><dt>Cashier</dt><dd>{str(doc.cashierName)}</dd></div>
                      <div><dt>Register</dt><dd>{str(doc.registerLabel)}</dd></div>
                      <div><dt>Opening float</dt><dd className="mono-num">{money(doc.openingFloatCentavos)}</dd></div>
                      <div><dt>Gross sales</dt><dd className="mono-num">{money(doc.grossSalesCentavos)}</dd></div>
                      <div><dt>Net sales</dt><dd className="mono-num">{money(doc.netSalesCentavos)}</dd></div>
                      <div><dt>Cash sales</dt><dd className="mono-num">{money(doc.totalCashTendersCentavos)}</dd></div>
                      <div><dt>Electronic sales</dt><dd className="mono-num">{money(doc.totalNonCashTendersCentavos)}</dd></div>
                      <div><dt>Refunds &amp; voids</dt><dd className="mono-num">{money(doc.refundsCentavos)} · {String(doc.voidedPaidOrderCount ?? 0)} paid void · {String(doc.unpaidVoidOrderCount ?? 0)} unpaid cancel</dd></div>
                      <div><dt>Cash added / removed</dt><dd className="mono-num">+{money(doc.cashInCentavos)} in · -{money(doc.cashOutCentavos)} out</dd></div>
                      <div><dt>Drops &amp; expenses</dt><dd className="mono-num">-{money(doc.cashDropCentavos)} drop · -{money(doc.cashExpensesCentavos)} exp</dd></div>
                      <div><dt>Variance status</dt><dd className="mono-num"><strong>{money(doc.signedVarianceCentavos)}</strong> ({humanStatus(doc.reconciliationStatus)})</dd></div>
                      <div><dt>Approval / close note</dt><dd>{doc.approvingSupervisorName ? `${str(doc.approvingSupervisorName)} · ` : ''}{str(doc.closeReason)}</dd></div>
                    </dl>
                    {breakdown.length > 0 && (
                      <div className="muted" style={{ fontSize: 13, marginTop: 10 }}>
                        Payment channel breakdown:{' '}
                        {breakdown.map((b, i) => (
                          <span key={i} style={{ marginRight: 14 }}>
                            <strong>{humanStatus(b.channel)}</strong>: {money(b.netCentavos)} ({String(b.tenderCount ?? 0)})
                          </span>
                        ))}
                      </div>
                    )}
                  </div>
                );
              })()}

              {showHistoryTable && (
                <div className="table-scroll" role="region" tabIndex={0} aria-labelledby="shift-close-summaries-heading">
                  <table>
                    <thead>
                      <tr>
                        <th>Reference</th>
                        <th>Date</th>
                        <th>Cashier</th>
                        <th>Register</th>
                        <th className="col-num">Gross Sales</th>
                        <th className="col-num">Cash</th>
                        <th className="col-num">Electronic</th>
                        <th className="col-num">Net Sales</th>
                        <th className="col-num">Refunds</th>
                        <th className="col-num">Expected Cash</th>
                        <th className="col-num">Counted Cash</th>
                        <th className="col-num">Variance</th>
                        <th>Status</th>
                        <th>Action</th>
                      </tr>
                    </thead>
                    <tbody>
                      {summaries.map(row => {
                        const doc = (row.summary ?? {}) as Row;
                        const sid = String(row.shiftId ?? '');
                        const varInfo = varianceClassification(doc.signedVarianceCentavos, doc.reconciliationStatus);
                        return (
                          <tr key={String(row.summaryId)}>
                            <th scope="row">
                              {str(row.closingReference)}
                              {doc.crossesMidnight ? <span className="pill" style={{ marginLeft: 6 }}>Overnight</span> : null}
                            </th>
                            <td>{str(row.openingBusinessDate)}</td>
                            <td>{str(doc.cashierName)}</td>
                            <td>{str(doc.registerLabel)}</td>
                            <td className="cell-num">{money(doc.grossSalesCentavos)}</td>
                            <td className="cell-num">{money(doc.totalCashTendersCentavos)}</td>
                            <td className="cell-num">{money(doc.totalNonCashTendersCentavos)}</td>
                            <td className="cell-num">{money(doc.netSalesCentavos)}</td>
                            <td className="cell-num">{money(doc.refundsCentavos)}</td>
                            <td className="cell-num">{money(doc.expectedClosingCashCentavos)}</td>
                            <td className="cell-num">{money(doc.actualCountedCashCentavos)}</td>
                            <td className="cell-num">{money(doc.signedVarianceCentavos)}</td>
                            <td><span className={`row-pill ${varInfo.tone === 'shortage' ? 'row-pill-danger' : varInfo.tone === 'overage' ? 'row-pill-warn' : 'row-pill-active'}`}>{humanStatus(doc.reconciliationStatus)}</span></td>
                            <td>
                              <div className="action-row">
                                <button type="button" className="primary compact-btn" onClick={() => { setPrintAlert(''); setPreviewSummary(row); }}>
                                  Print Shift Receipt
                                </button>
                                {canWritePrint && (
                                  <button
                                    type="button"
                                    className="secondary compact-btn"
                                    disabled={busy}
                                    onClick={() => {
                                      const why = reason.trim() || 'Manager binder reprint copy';
                                      const src = uid();
                                      submitPrint('shift-close-reprint', () => ({
                                        sourceId: src,
                                        jobId: uid(),
                                        shiftId: id(sid),
                                        reason: why,
                                      }));
                                    }}
                                  >
                                    Queue Reprint
                                  </button>
                                )}
                              </div>
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </section>
      )}

      <Dialog
        open={!!previewSummary}
        onClose={() => setPreviewSummary(null)}
        title="Shift-Closing Receipt Preview"
        subtitle="Authoritative non-fiscal internal control summary · Browser print / PDF"
        variant="modal"
        size="md"
        footer={
          <>
            <button
              type="button"
              className="primary"
              onClick={() => {
                if (!shiftPreviewHtml || !previewSummary) return;
                try {
                  setPrintAlert('');
                  printIsolatedReceiptDocument(
                    shiftPreviewHtml,
                    previewWidth,
                    `Shift-Close-${str(previewSummary.closingReference, 'Summary')} (${previewWidth}mm)`,
                  );
                } catch {
                  setPrintAlert('Browser print could not open. Your authoritative shift summary remains saved; export or print via browser PDF.');
                }
              }}
            >
              Print / Save PDF ({previewWidth}mm)
            </button>
            <button type="button" className="secondary" onClick={() => setPreviewSummary(null)}>
              Close
            </button>
          </>
        }
      >
        {previewSummary && (() => {
          const doc = (previewSummary.summary ?? {}) as Row;
          const breakdown = Array.isArray(doc.tenderBreakdown) ? (doc.tenderBreakdown as Row[]) : [];
          return (
            <div>
              <div className="action-row" style={{ marginBottom: 10 }}>
                <button type="button" className={previewWidth === '58' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setPreviewWidth('58')}>58mm</button>
                <button type="button" className={previewWidth === '80' ? 'primary compact-btn' : 'secondary compact-btn'} onClick={() => setPreviewWidth('80')}>80mm</button>
              </div>
              {printAlert && <div className="notice compact-notice" role="alert"><span>{printAlert}</span></div>}
              <div className={`thermal-preview thermal-preview-${previewWidth} printable-receipt`}>
                <div className="thermal-center">
                  <strong>{str(doc.branchName, 'Café Branch')}</strong>
                  <div>SHIFT-CLOSING SUMMARY</div>
                  <div>REF: {str(previewSummary.closingReference)}</div>
                  <div>DATE: {str(previewSummary.openingBusinessDate)}</div>
                </div>
                <hr />
                <div className="thermal-line"><span>Cashier</span><span>{str(doc.cashierName)}</span></div>
                <div className="thermal-line"><span>Register</span><span>{str(doc.registerLabel)}</span></div>
                <div className="thermal-line"><span>Opened</span><span>{fmtTs(doc.openedAt ?? previewSummary.openedAt)}</span></div>
                <div className="thermal-line"><span>Closed</span><span>{fmtTs(doc.closedAt ?? previewSummary.closedAt)}</span></div>
                <hr />
                <div className="thermal-line"><span>Opening Float</span><span className="mono-num">{money(doc.openingFloatCentavos)}</span></div>
                <div className="thermal-line"><span>Gross Sales</span><span className="mono-num">{money(doc.grossSalesCentavos)}</span></div>
                <div className="thermal-line"><span>Refunds</span><span className="mono-num">{money(doc.refundsCentavos)}</span></div>
                <div className="thermal-line"><strong>Net Sales</strong><strong className="mono-num">{money(doc.netSalesCentavos)}</strong></div>
                <hr />
                {breakdown.map((b, i) => (
                  <div key={i} className="thermal-line">
                    <span>{humanStatus(b.channel)} ({String(b.tenderCount ?? 0)})</span>
                    <span className="mono-num">{money(b.netCentavos)}</span>
                  </div>
                ))}
                <div className="thermal-line"><span>Voids (Paid/Unpaid)</span><span>{String(doc.voidedPaidOrderCount ?? 0)} / {String(doc.unpaidVoidOrderCount ?? 0)}</span></div>
                <hr />
                <div className="thermal-line"><span>Cash In / Out</span><span className="mono-num">+{money(doc.cashInCentavos)} / -{money(doc.cashOutCentavos)}</span></div>
                <div className="thermal-line"><span>Drops / Expenses</span><span className="mono-num">-{money(doc.cashDropCentavos)} / -{money(doc.cashExpensesCentavos)}</span></div>
                <div className="thermal-line"><span>Expected Cash</span><span className="mono-num">{money(doc.expectedClosingCashCentavos)}</span></div>
                <div className="thermal-line"><span>Actual Count</span><span className="mono-num">{money(doc.actualCountedCashCentavos)}</span></div>
                <div className="thermal-line"><strong>Variance</strong><strong className="mono-num">{money(doc.signedVarianceCentavos)}</strong></div>
                <hr />
                <div className="thermal-line"><span>Status</span><span>{humanStatus(doc.reconciliationStatus)}</span></div>
                {typeof doc.approvingSupervisorName === 'string' && doc.approvingSupervisorName && (
                  <div className="thermal-line"><span>Approved by</span><span>{doc.approvingSupervisorName}</span></div>
                )}
                <div>Reason: {str(doc.closeReason)}</div>
                {footerNote && footerNote.trim() && (
                  <>
                    <hr />
                    <div className="thermal-center receipt-footer-preview">{footerNote.trim()}</div>
                  </>
                )}
                <hr />
                <div className="thermal-center thermal-disclaimer">
                  INTERNAL NON-FISCAL SHIFT REPORT.<br />
                  PHYSICAL THERMAL PRINTER UNQUALIFIED — BROWSER/PDF OUTPUT ONLY.
                </div>
              </div>
            </div>
          );
        })()}
      </Dialog>

      {showQueue && (
        <section className="panel" aria-labelledby="thermal-queue-heading">
          <div className="panel-head">
            <div>
              <h2 id="thermal-queue-heading">Print Queue &amp; Job Recovery</h2>
              {operationalBuild && (
                <p className="notice" role="status">
                  <strong>Software print queue only:</strong> Physical thermal hardware is not verified; queued jobs are never marked physically printed automatically.
                </p>
              )}
              <p className="muted">
                Original shift-close summaries enqueue automatically on shift close. Failed jobs can be retried safely; Uncertain jobs require checking the paper tray first.
              </p>
            </div>
            {canTestPrint && (cfgTerminal || terminalId) && (
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => {
                  const targetTerm = (cfgTerminal || terminalId || '').trim();
                  const src = uid();
                  submitPrint('thermal-test-print', () => ({
                    sourceId: src,
                    jobId: uid(),
                    terminalId: id(targetTerm),
                    reason: reason.trim() || '80mm printer connectivity test',
                  }));
                }}
              >
                Queue Test Print
              </button>
            )}
          </div>

          {canWritePrint && (
            <div className="inline-field">
              <label htmlFor="thermal-action-reason">Reason for retry, resolution, reprint, or test print</label>
              <input
                id="thermal-action-reason"
                type="text"
                value={reason}
                onChange={e => setReason(e.target.value)}
                placeholder="e.g., Loaded new 80mm paper roll / Verified paper output"
                maxLength={160}
              />
            </div>
          )}

          {!canReadJobs ? (
            <p className="muted">You do not have permission to view the print queue.</p>
          ) : jobs.length === 0 ? (
            <p className="muted">No print jobs queued yet.</p>
          ) : (
            <div className="table-scroll" role="region" tabIndex={0} aria-labelledby="thermal-queue-heading">
              <table>
                <thead>
                  <tr>
                    <th>Document</th>
                    <th>Copy</th>
                    <th>Status</th>
                    <th>Attempts</th>
                    <th>Detail / Notes</th>
                    <th>Recovery Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {jobs.map(j => {
                    const jid = String(j.jobId);
                    const status = String(j.status ?? '');
                    return (
                      <tr key={jid}>
                        <th scope="row">{j.documentKind === 'ShiftClose' ? 'Shift Close Summary' : j.documentKind === 'CustomerReceipt' ? 'Customer Receipt' : j.documentKind === 'TestPrint' ? 'Test Print' : str(j.documentKind)}</th>
                        <td>{j.isReprint ? `COPY #${String(j.copyNumber)}` : 'ORIGINAL'}</td>
                        <td>
                          <span className={`pill status-${status.toLowerCase()}`}>{humanStatus(status)}</span>
                        </td>
                        <td>{String(j.attemptCount ?? 0)}</td>
                        <td>{str(j.lastError ?? j.resolutionNote ?? j.reason)}</td>
                        <td>
                          <div className="action-row">
                            {canWritePrint && nativeAvailable && status === 'Pending' && (
                              <button type="button" className="primary compact-btn" disabled={busy || nativeBusy} onClick={() => void printNative(j)}>
                                {nativeBusy ? 'Dispatching…' : 'Send to printer'}
                              </button>
                            )}
                            {canWritePrint && status === 'Failed' && (
                              <button
                                type="button"
                                className="primary compact-btn"
                                disabled={busy}
                                onClick={() => {
                                  const src = uid();
                                  submitPrint('thermal-print-job-retry', () => ({
                                    sourceId: src,
                                    jobId: id(jid),
                                    reason: reason.trim() || 'Operator retried failed print',
                                  }));
                                }}
                              >
                                Retry Failed
                              </button>
                            )}
                            {canWritePrint && status === 'Uncertain' && (
                              <>
                                <button
                                  type="button"
                                  className="primary compact-btn"
                                  disabled={busy}
                                  onClick={() => {
                                    const src = uid();
                                    submitPrint('thermal-print-job-resolve', () => ({
                                      sourceId: src,
                                      jobId: id(jid),
                                      resolution: 'ConfirmedDelivered',
                                      reason: reason.trim() || 'Operator confirmed paper printed',
                                    }));
                                  }}
                                >
                                  Confirm Printed
                                </button>
                                <button
                                  type="button"
                                  className="secondary compact-btn"
                                  disabled={busy}
                                  onClick={() => {
                                    const src = uid();
                                    submitPrint('thermal-print-job-resolve', () => ({
                                      sourceId: src,
                                      jobId: id(jid),
                                      resolution: 'ConfirmedNotPrinted',
                                      reason: reason.trim() || 'Operator verified no paper output',
                                    }));
                                  }}
                                >
                                  Not Printed
                                </button>
                              </>
                            )}
                          </div>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}

      {showPrinterConfig && (
        <section className="panel" aria-labelledby="printer-config-heading">
          <h2 id="printer-config-heading">Counter Terminal Printer Setup (80mm / 58mm)</h2>
          <p className="muted">
            Brand-independent ESC/POS binding per counter register. Automatic shift-close summary queueing is always enabled.
          </p>
          {configs.length > 0 && (
            <div className="rows">
              {configs.map(c => (
                <div key={String(c.revisionId)}>
                  <strong>{str(c.deviceName, 'Unassigned printer')}</strong>
                  <span className="pill">
                    {str(c.transportKind)} · {String(c.paperWidthMm)}mm · {str(c.encoding)}
                  </span>
                </div>
              ))}
            </div>
          )}
          <form
            className="form-stack form-grid-2"
            onSubmit={e => {
              e.preventDefault();
              const targetTerm = cfgTerminal.trim();
              const existing = configs.find(c => String(c.terminalId) === targetTerm);
              const rev = uid();
              const widthNum = paperWidth === '58' ? 58 : 80;
              submitPrint('printer-config', () => {
                const validatedTerminal = id(targetTerm);
                const cleanName = transportKind === 'None' ? null : deviceName.trim();
                const cleanAddress = transportKind === 'None' ? null : deviceAddress.trim();
                if (transportKind !== 'None' && (!cleanName || !cleanAddress)) {
                  throw new Error('Printer name and Bluetooth address / Windows queue name are required.');
                }
                return {
                  sourceId: rev,
                  revisionId: rev,
                  terminalId: validatedTerminal,
                  expectedRevisionId: existing ? id(existing.revisionId) : null,
                  transportKind,
                  deviceName: cleanName,
                  deviceAddress: cleanAddress,
                  paperWidthMm: widthNum,
                  dotWidth: widthNum === 58 ? 384 : 576,
                  charsPerLine: widthNum === 58 ? 32 : 48,
                  encoding,
                  autoPrintShiftClose: true,
                };
              });
            }}
          >
            {registerOptions.length > 0 ? (
              <label>
                Counter register
                <select required value={cfgTerminal} onChange={e => setCfgTerminal(e.target.value)}>
                  <option value="">Select counter register…</option>
                  {registerOptions.map(reg => (
                    <option key={String(reg.terminalId)} value={String(reg.terminalId)}>
                      {typeof reg.label === 'string' && reg.label.trim() ? reg.label : 'Front Counter'}
                    </option>
                  ))}
                </select>
              </label>
            ) : (
              <label>
                Counter terminal reference
                <input required value={cfgTerminal} onChange={e => setCfgTerminal(e.target.value)} placeholder="Select or enter terminal reference" />
              </label>
            )}
            <label>
              Connection type
              <select value={transportKind} onChange={e => setTransportKind(e.target.value)}>
                <option value="BluetoothClassic">Bluetooth Classic (SPP / Android)</option>
                <option value="WindowsQueue">Windows RAW Queue</option>
                <option value="BluetoothLe">Bluetooth LE</option>
                <option value="None">Browser / PDF Only (No ESC/POS Hardware)</option>
              </select>
            </label>
            <label>
              Printer Name
              <input value={deviceName} onChange={e => setDeviceName(e.target.value)} disabled={transportKind === 'None'} />
            </label>
            <label>
              Bluetooth Address / Windows Queue
              <input
                value={deviceAddress}
                onChange={e => setDeviceAddress(e.target.value)}
                disabled={transportKind === 'None'}
                placeholder="AA:BB:CC:DD:EE:FF or POS-80"
              />
            </label>
            <label>
              Paper Width
              <select value={paperWidth} onChange={e => setPaperWidth(e.target.value)}>
                <option value="80">80mm (Wide counter roll · 48 chars)</option>
                <option value="58">58mm (Compact roll · 32 chars)</option>
              </select>
            </label>
            <label>
              Character Encoding
              <select value={encoding} onChange={e => setEncoding(e.target.value)}>
                <option value="CP437">CP437 (Standard ESC/POS)</option>
                <option value="CP858">CP858</option>
                <option value="UTF8">UTF-8</option>
              </select>
            </label>
            <div className="form-actions">
              <button type="submit" className="primary" disabled={busy || !cfgTerminal}>
                Save Printer Config
              </button>
            </div>
          </form>
        </section>
      )}
    </div>
  );
}
