import {useCallback,useEffect,useState} from 'react';
import {has,type Effective} from '../iam';
import {execute,money,read,uid,type Row} from '../qualification-api';
import {operationalBuild} from '../qualification-mode';

function str(v: unknown, fallback = '—') {
  return typeof v === 'string' && v.trim() ? v : fallback;
}

export function ShiftCloseThermalPanel({
  branch,
  effective,
  terminalId,
  onError,
  onMessage,
  compact = false,
}: {
  branch: string;
  effective: Effective;
  terminalId?: string;
  onError: (e: unknown) => void;
  onMessage: (msg: string) => void;
  compact?: boolean;
}) {
  const [summaries, setSummaries] = useState<Row[]>([]);
  const [jobs, setJobs] = useState<Row[]>([]);
  const [configs, setConfigs] = useState<Row[]>([]);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [reason, setReason] = useState('');
  const [cfgTerminal, setCfgTerminal] = useState(terminalId ?? '');
  const [transportKind, setTransportKind] = useState('BluetoothClassic');
  const [deviceName, setDeviceName] = useState('80mm Thermal Printer');
  const [deviceAddress, setDeviceAddress] = useState('');
  const [paperWidth, setPaperWidth] = useState('80');
  const [encoding, setEncoding] = useState('CP437');

  const canReadSummary = has(effective, 'sales', 'report.read') || has(effective, 'sales', 'shift.read');
  const canReadJobs = canReadSummary || has(effective, 'sales', 'approve-close') || has(effective, 'sales', 'register.manage');
  const canWritePrint = has(effective, 'sales', 'close') || has(effective, 'sales', 'approve-close') || has(effective, 'sales', 'register.manage');
  const canManagePrinter = has(effective, 'sales', 'register.manage');

  useEffect(() => {
    if (terminalId && !cfgTerminal) setCfgTerminal(terminalId);
  }, [terminalId, cfgTerminal]);

  const load = useCallback(async () => {
    if (operationalBuild || !canReadJobs) return;
    setLoading(true);
    try {
      const [s, j, c] = await Promise.all([
        canReadSummary ? read<Row[]>(branch, 'erp', 'shift-close-summaries?limit=20&offset=0') : Promise.resolve([]),
        read<Row[]>(branch, 'erp', `thermal-print-jobs?limit=30&offset=0${terminalId ? `&terminalId=${encodeURIComponent(terminalId)}` : ''}`),
        canManagePrinter || has(effective, 'sales', 'shift.read')
          ? read<Row[]>(branch, 'erp', 'printer-configs?limit=20&offset=0')
          : Promise.resolve([]),
      ]);
      setSummaries(Array.isArray(s) ? s : []);
      setJobs(Array.isArray(j) ? j : []);
      setConfigs(Array.isArray(c) ? c : []);
    } catch (e) {
      onError(e);
    } finally {
      setLoading(false);
    }
  }, [branch, canManagePrinter, canReadJobs, canReadSummary, effective, onError, terminalId]);

  useEffect(() => {
    void load();
  }, [load]);

  if (operationalBuild) return null;

  async function postPrint(path: string, command: Row, okMessage: string) {
    setBusy(true);
    try {
      const r = await execute(branch, {module: 'erp', path, method: 'POST', body: {key: uid(), command}});
      onMessage(r.replayed ? `${okMessage} (replayed)` : okMessage);
      setReason('');
      await load();
    } catch (e) {
      onError(e);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="thermal-stack">
      <section className="panel" aria-labelledby="shift-close-summaries-heading">
        <div className="panel-head">
          <div>
            <h2 id="shift-close-summaries-heading">Closed Shift Summaries</h2>
            <p className="muted">
              Generated automatically only after shift closure (blind count remains confidential while shift is open). Non-fiscal internal control copy.
            </p>
          </div>
          <button type="button" className="secondary" disabled={loading || busy} onClick={() => void load()}>
            {loading ? 'Refreshing…' : 'Refresh'}
          </button>
        </div>
        {summaries.length === 0 ? (
          <p className="muted">No closed shift summaries recorded yet for your authorized scope.</p>
        ) : (
          <div className="table-scroll" role="region" tabIndex={0} aria-labelledby="shift-close-summaries-heading">
            <table>
              <thead>
                <tr>
                  <th>Reference</th>
                  <th>Date</th>
                  <th>Cashier</th>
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
                      <td>{money(doc.netSalesCentavos)}</td>
                      <td>{money(doc.refundsCentavos)}</td>
                      <td>{money(doc.expectedClosingCashCentavos)}</td>
                      <td>{money(doc.actualCountedCashCentavos)}</td>
                      <td>{money(doc.signedVarianceCentavos)}</td>
                      <td>
                        {canWritePrint && (
                          <button
                            type="button"
                            className="secondary compact-btn"
                            disabled={busy}
                            onClick={() => {
                              const why = reason.trim() || 'Manager binder reprint copy';
                              const src = uid();
                              void postPrint(
                                'shift-close-reprint',
                                {sourceId: src, jobId: uid(), shiftId: sid, reason: why},
                                `Audited COPY/REPRINT queued for ${str(row.closingReference)}`,
                              );
                            }}
                          >
                            Queue Reprint Copy
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="panel" aria-labelledby="thermal-queue-heading">
        <div className="panel-head">
          <div>
            <h2 id="thermal-queue-heading">Thermal Print Queue & Recovery</h2>
            <p className="muted">
              Original shift-close receipts enqueue automatically on close. Failed jobs can be retried safely; Uncertain jobs require physical paper verification first.
            </p>
          </div>
          {canWritePrint && (cfgTerminal || terminalId) && (
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() => {
                const targetTerm = (cfgTerminal || terminalId || '').trim();
                const src = uid();
                void postPrint(
                  'thermal-test-print',
                  {sourceId: src, jobId: uid(), terminalId: targetTerm, reason: reason.trim() || '80mm printer connectivity test'},
                  'Thermal test print queued',
                );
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

        {jobs.length === 0 ? (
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
                          {canWritePrint && status === 'Failed' && (
                            <button
                              type="button"
                              className="primary compact-btn"
                              disabled={busy}
                              onClick={() => {
                                const src = uid();
                                void postPrint(
                                  'thermal-print-job-retry',
                                  {sourceId: src, jobId: jid, reason: reason.trim() || 'Operator retried failed print'},
                                  'Failed print job re-queued',
                                );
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
                                  void postPrint(
                                    'thermal-print-job-resolve',
                                    {sourceId: src, jobId: jid, resolution: 'ConfirmedDelivered', reason: reason.trim() || 'Operator confirmed paper printed'},
                                    'Marked print job Confirmed Delivered',
                                  );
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
                                  void postPrint(
                                    'thermal-print-job-resolve',
                                    {sourceId: src, jobId: jid, resolution: 'ConfirmedNotPrinted', reason: reason.trim() || 'Operator verified no paper output'},
                                    'Marked Not Printed (ready for Retry)',
                                  );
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
              void postPrint(
                'printer-config',
                {
                  sourceId: rev,
                  revisionId: rev,
                  terminalId: targetTerm,
                  expectedRevisionId: existing ? String(existing.revisionId) : null,
                  transportKind,
                  deviceName: transportKind === 'None' ? null : deviceName.trim(),
                  deviceAddress: transportKind === 'None' ? null : deviceAddress.trim(),
                  paperWidthMm: widthNum,
                  dotWidth: widthNum === 58 ? 384 : 576,
                  charsPerLine: widthNum === 58 ? 32 : 48,
                  encoding,
                  autoPrintShiftClose: true,
                },
                `Saved ${widthNum}mm printer configuration`,
              );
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
