import {businessPath} from '../qualification-api';
import {operationalBuild} from '../qualification-mode';

/**
 * Administrative digital report download bar:
 * Defaults to real PDF and Excel (.xlsx) exports (Printing & Digital Reports Amendment F/G3),
 * keeping CSV as an explicit secondary option alongside A4 print.
 * Only renders qualification export links in the qualification profile (never in operational staging).
 */
export function ExportBar({
  branch,
  reportBase,
  query,
  hasCsv = true,
  allowPrint = false,
}: {
  branch: string;
  reportBase:
    | 'trial-balance'
    | 'financial-position'
    | 'income-statement'
    | 'general-ledger'
    | 'historical-profitability'
    | 'aging'
    | 'party-statement';
  query: string;
  hasCsv?: boolean;
  allowPrint?: boolean;
}) {
  if (operationalBuild) return null;
  const qs = query ? `?${query}` : '';
  const pdfHref = '/api/v1' + businessPath(branch, 'erp', `${reportBase}.pdf${qs}`);
  const xlsxHref = '/api/v1' + businessPath(branch, 'erp', `${reportBase}.xlsx${qs}`);
  const csvHref = '/api/v1' + businessPath(branch, 'erp', `${reportBase}.csv${qs}`);

  return (
    <div className="export-bar" role="group" aria-label={`Export ${reportBase.replace(/-/g, ' ')}`}>
      <a className="primary export-btn" href={pdfHref} target="_blank" rel="noopener noreferrer">
        Download PDF
      </a>
      <a className="secondary export-btn" href={xlsxHref} download>
        Download Excel (.xlsx)
      </a>
      {hasCsv && (
        <a className="ghost-link" href={csvHref} download>
          CSV
        </a>
      )}
      {allowPrint && (
        <button type="button" className="secondary export-btn" onClick={() => window.print()}>
          Print A4
        </button>
      )}
    </div>
  );
}
