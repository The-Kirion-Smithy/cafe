import {useCallback,useEffect,useRef,useState} from 'react';
import {ApiError,has,reason as formatError,type Effective} from '../iam';
import {erp,id,money,read,uid,type Operation,type Receipt,type Row} from '../qualification-api';
import {operationalBuild} from '../qualification-mode';
import {businessProfile} from '../qualification-mode';
import {configureNativePrinter,dispatchNativePrintJob,getNativePrintBridgeAvailability,type NativePrintBridgeResponse} from '../native-print-bridge';
import {Dialog} from './Dialog';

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
  }, [terminalId, cfgTerminal]);

  const load = useCallback(async () => {
    const version = ++loadVersion.current;
    setSummaries([]);setJobs([]);setConfigs([]);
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

  // Software print queue renders in operational mode; native hardware auto-dispatch remains disabled.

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
      if (!config || !['BluetoothClassic','WindowsQueue'].includes(String(config.transportKind)) || !config.deviceAddress)
        throw new Error('Save a supported native printer configuration for this terminal first.');
      if (config.paperWidthMm !== 58 && config.paperWidthMm !== 80)
        throw new Error('Printer width must be 58mm or 80mm.');
      const target: Parameters<typeof configureNativePrinter>[0] = {branchId:id(branch),terminalId:id(job.terminalId),apiProfile:businessProfile,
        printerAddress:String(config.deviceAddress),printerName:String(config.deviceName),paperWidthMm:config.paperWidthMm as 58|80};
      const configured = await configureNativePrinter(target);
      if (scope !== nativeScope.current) return;
      if (!configured.ok) { setNativeResult(configured); return; }
      const result = await dispatchNativePrintJob({...target,jobId:id(job.jobId),isReprint:job.isReprint === true,copyNumber:Number(job.copyNumber)});
      if (scope !== nativeScope.current) return;
      setNativeResult(result);
      if (['DUPLICATE_JOB','JOB_UNCERTAIN','JOB_NOT_PENDING'].includes(result.code)) return;
      if (result.jobId !== job.jobId && result.outcome !== 'Uncertain') return;
      // Reporting uses the workspace's durable mutation recovery; never redispatch to retry a report.
      submitPrint('thermal-print-job-report', () => ({jobId:id(job.jobId),outcome:result.outcome,
        errorDetail:result.outcome === 'Delivered' ? null : `${result.code}: ${result.message}`.slice(0,300)}));
    } catch (e) { setLoadError(formatError(e)); }
    finally { nativeLock.current = false; setNativeBusy(false); }
  }

  return (
    <div className="thermal-stack">
      {loadError && (
        <div className="notice" role="alert">
          <strong>Thermal print data unavailable</strong>
          <span>{loadError}</span>
        </div>
      )}
      <div className="notice" role="status">
        <strong>{nativeAvailable ? 'Native terminal printing available' : 'Native terminal printing unavailable'}</strong>
        <span>{nativeAvailable ? 'Native dispatch verifies the current session, terminal and server job before sending to the configured printer. Verify physical paper output.' : 'This browser can queue and reconcile server print jobs. Queueing does not send paper.'}</span>
      </div>
      {nativeResult && <div className="notice" role="status"><strong>{nativeResult.code}</strong><span>{nativeResult.message}</span>{nativeResult.requiresPhysicalVerification && <span>Output is uncertain. Inspect the printer and resolve this job before any retry.</span>}</div>}
      <section className="panel" aria-labelledby="shift-close-summaries-heading">
        <div className="panel-head">
          <div>
            <h2 id="shift-close-summaries-heading">Closed Shift Summaries</h2>
            <p className="muted">
              Generated automatically only after shift closure (blind count remains confidential while shift is open). Non-fiscal internal control copy.
            </p>
          </div>
          <button type="button" className="secondary" disabled={loading || busy || !canReadJobs} onClick={() => void load()}>
            {loading ? 'Refreshing…' : 'Refresh'}
          </button>
        </div>
        {!canReadSummary ? (
          <p className="muted">Permission unavailable for shift-close summaries.</p>
        ) : summaries.length === 0 ? (
          <p className="muted">No closed shift summaries recorded yet for your authorized scope.</p>
        ) : (
          <>
            {summaries[0] && (
              <div className="review-confirm-box" style={{ marginBottom: 14 }} role="region" aria-label="Latest shift closing summary">
                {(() => {
                  const row = summaries[0];
                  const doc = (row.summary ?? {}) as Row;
                  const sid = String(row.shiftId ?? '');
                  const breakdown = Array.isArray(doc.tenderBreakdown) ? (doc.tenderBreakdown as Row[]) : [];
                  return (
                    <>
                      <div className="panel-head" style={{ marginBottom: 8 }}>
                        <div>
                          <strong>Latest Shift Receipt · {str(row.closingReference)}</strong>
                          <span className="muted" style={{ marginLeft: 8 }}>{str(doc.reconciliationStatus)} · {str(doc.registerLabel)}</span>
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
                      <dl className="report-detail">
                        <div><dt>Business date</dt><dd>{str(row.openingBusinessDate)}{row.closingBusinessDate && row.closingBusinessDate !== row.openingBusinessDate ? ` → ${str(row.closingBusinessDate)}` : ''}</dd></div>
                        <div><dt>Opened / Closed</dt><dd>{fmtTs(doc.openedAt ?? row.openedAt)} → {fmtTs(doc.closedAt ?? row.closedAt)}</dd></div>
                        <div><dt>Cashier</dt><dd>{str(doc.cashierName)}</dd></div>
                        <div><dt>Register</dt><dd>{str(doc.registerLabel)}</dd></div>
                        <div><dt>Opening float</dt><dd className="mono-num">{money(doc.openingFloatCentavos)}</dd></div>
                        <div><dt>Gross / Net sales</dt><dd className="mono-num">{money(doc.grossSalesCentavos)} / {money(doc.netSalesCentavos)}</dd></div>
                        <div><dt>Cash sales</dt><dd className="mono-num">{money(doc.totalCashTendersCentavos)}</dd></div>
                        <div><dt>Electronic sales</dt><dd className="mono-num">{money(doc.totalNonCashTendersCentavos)}</dd></div>
                        <div><dt>Refunds &amp; voids</dt><dd className="mono-num">{money(doc.refundsCentavos)} ({String(doc.voidedPaidOrderCount ?? 0)} paid void · {String(doc.unpaidVoidOrderCount ?? 0)} unpaid cancel)</dd></div>
                        <div><dt>Cash In / Out / Drop / Exp</dt><dd className="mono-num">+{money(doc.cashInCentavos)} / -{money(doc.cashOutCentavos)} / -{money(doc.cashDropCentavos)} / -{money(doc.cashExpensesCentavos)}</dd></div>
                        <div><dt>Expected cash</dt><dd className="mono-num">{money(doc.expectedClosingCashCentavos)}</dd></div>
                        <div><dt>Counted cash</dt><dd className="mono-num">{money(doc.actualCountedCashCentavos)}</dd></div>
                        <div><dt>Signed variance</dt><dd className="mono-num"><strong>{money(doc.signedVarianceCentavos)}</strong> ({str(doc.reconciliationStatus)})</dd></div>
                        <div><dt>Approval / Disposition</dt><dd>{doc.approvingSupervisorName ? `${str(doc.approvingSupervisorName)} · ` : ''}{str(doc.closeReason)}</dd></div>
                      </dl>
                      {breakdown.length > 0 && (
                        <div className="muted" style={{ fontSize: 13, marginTop: 6 }}>
                          Channel breakdown:{' '}
                          {breakdown.map((b, i) => (
                            <span key={i} style={{ marginRight: 12 }}>
                              <strong>{str(b.channel)}</strong>: {money(b.netCentavos)} ({String(b.tenderCount ?? 0)})
                            </span>
                          ))}
                        </div>
                      )}
                    </>
                  );
                })()}
              </div>
            )}
            <div className="table-scroll" role="region" tabIndex={0} aria-labelledby="shift-close-summaries-heading">
              <table>
                <thead>
                  <tr>
                    <th>Reference</th>
                    <th>Date</th>
                    <th>Cashier</th>
                    <th>Register</th>
                    <th>Gross Sales</th>
                    <th>Cash</th>
                    <th>Electronic</th>
                    <th>Net Sales</th>
                    <th>Refunds</th>
                    <th>Expected Cash</th>
                    <th>Counted Cash</th>
                    <th>Variance</th>
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  {summaries.map(row => {
                    const doc = (row.summary ?? {}) as Row;
                    const sid = String(row.shiftId ?? '');
                    return (
                      <tr key={String(row.summaryId)}>
                        <th scope="row">
                          {str(row.closingReference)}
                          {doc.crossesMidnight ? <span className="pill">Overnight</span> : null}
                        </th>
                        <td>{str(row.openingBusinessDate)}</td>
                        <td>{str(doc.cashierName)}</td>
                        <td>{str(doc.registerLabel)}</td>
                        <td>{money(doc.grossSalesCentavos)}</td>
                        <td>{money(doc.totalCashTendersCentavos)}</td>
                        <td>{money(doc.totalNonCashTendersCentavos)}</td>
                        <td>{money(doc.netSalesCentavos)}</td>
                        <td>{money(doc.refundsCentavos)}</td>
                        <td>{money(doc.expectedClosingCashCentavos)}</td>
                        <td>{money(doc.actualCountedCashCentavos)}</td>
                        <td>{money(doc.signedVarianceCentavos)}</td>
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
          </>
        )}
      </section>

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
                try {
                  setPrintAlert('');
                  window.print();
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
                  <strong>{str(doc.branchName, 'Café Yza')}</strong>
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
                    <span>{str(b.channel)} ({String(b.tenderCount ?? 0)})</span>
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
                <div className="thermal-line"><span>Status</span><span>{str(doc.reconciliationStatus)}</span></div>
                {typeof doc.approvingSupervisorName === 'string' && doc.approvingSupervisorName && (
                  <div className="thermal-line"><span>Approved by</span><span>{doc.approvingSupervisorName}</span></div>
                )}
                <div>Reason: {str(doc.closeReason)}</div>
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

      <section className="panel" aria-labelledby="thermal-queue-heading">
        <div className="panel-head">
          <div>
            <h2 id="thermal-queue-heading">Software Print Queue & Recovery</h2>
            {operationalBuild && (
              <p className="notice" role="status">
                <strong>Software print queue only:</strong> Physical thermal printer hardware is unqualified and disabled. Use browser receipt preview / PDF for paper output; queued jobs are never marked physically printed automatically.
              </p>
            )}
            <p className="muted">
              Original shift-close receipts enqueue automatically on close. Failed jobs can be retried safely; Uncertain jobs require physical paper verification first.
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
          <p className="muted">Permission unavailable for thermal print queue.</p>
        ) : jobs.length === 0 ? (
          <p className="muted">No thermal print jobs queued.</p>
        ) : (
          <div className="table-scroll" role="region" tabIndex={0} aria-labelledby="thermal-queue-heading">
            <table>
              <thead>
                <tr>
                  <th>Document</th>
                  <th>Copy</th>
                  <th>Status</th>
                  <th>Attempts</th>
                  <th>Detail / Error</th>
                  <th>Recovery Actions</th>
                </tr>
              </thead>
              <tbody>
                {jobs.map(j => {
                  const jid = String(j.jobId);
                  const status = String(j.status ?? '');
                  return (
                    <tr key={jid}>
                      <th scope="row">{str(j.documentKind)}</th>
                      <td>{j.isReprint ? `COPY #${String(j.copyNumber)}` : 'ORIGINAL'}</td>
                      <td>
                        <span className={`pill status-${status.toLowerCase()}`}>{status}</span>
                      </td>
                      <td>{String(j.attemptCount ?? 0)}</td>
                      <td>{str(j.lastError ?? j.resolutionNote ?? j.reason)}</td>
                      <td>
                        <div className="action-row">
                          {canWritePrint && nativeAvailable && status === 'Pending' && (
                            <button type="button" className="primary compact-btn" disabled={busy || nativeBusy} onClick={() => void printNative(j)}>
                              {nativeBusy ? 'Dispatching…' : 'Send to native printer'}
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

      {!compact && canManagePrinter && (
        <section className="panel" aria-labelledby="printer-config-heading">
          <h2 id="printer-config-heading">Terminal Thermal Printer Configuration (80mm / 58mm)</h2>
          <p className="muted">
            Brand-independent ESC/POS binding. Automatic shift-close summary printing is mandatory and always enabled.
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
            <label>
              Terminal ID
              <input required value={cfgTerminal} onChange={e => setCfgTerminal(e.target.value)} placeholder="Registered terminal UUID" />
            </label>
            <label>
              Transport
              <select value={transportKind} onChange={e => setTransportKind(e.target.value)}>
                <option value="BluetoothClassic">Bluetooth Classic (SPP / Android)</option>
                <option value="WindowsQueue">Windows RAW Queue</option>
                <option value="BluetoothLe">Bluetooth LE</option>
                <option value="None">None (Queue Only)</option>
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
                <option value="80">80mm (576 dots / 48 chars)</option>
                <option value="58">58mm (384 dots / 32 chars)</option>
              </select>
            </label>
            <label>
              Code Page
              <select value={encoding} onChange={e => setEncoding(e.target.value)}>
                <option value="CP437">CP437 (Standard ESC/POS)</option>
                <option value="CP858">CP858</option>
                <option value="UTF8">UTF-8</option>
              </select>
            </label>
            <div className="form-actions">
              <button type="submit" className="primary" disabled={busy}>
                Save Printer Config
              </button>
            </div>
          </form>
        </section>
      )}
    </div>
  );
}
