import type {ReactNode} from 'react';

export interface CheckCardProps {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  disabled?: boolean;
  compact?: boolean;
  hint?: string;
  badge?: ReactNode;
  ariaLabel?: string;
}

/**
 * Accessible >= 44px checkbox card uniting visible label text and input into one hit target.
 */
export function CheckCard({
  label,
  checked,
  onChange,
  disabled = false,
  compact = false,
  hint,
  badge,
  ariaLabel,
}: CheckCardProps) {
  return (
    <label
      className={
        'check-card' +
        (compact ? ' compact' : '') +
        (checked ? ' checked' : '') +
        (disabled ? ' disabled' : '')
      }
    >
      <input
        type="checkbox"
        aria-label={ariaLabel}
        checked={checked}
        disabled={disabled}
        onChange={(e) => onChange(e.target.checked)}
      />
      <span className="check-card-copy">
        <span className="check-card-label">{label}</span>
        {hint && <small className="muted">{hint}</small>}
      </span>
      {badge && <span className="check-card-badge">{badge}</span>}
    </label>
  );
}

export interface AuditDisclosureProps {
  summary?: string;
  items?: ReadonlyArray<{label: string; value: string}>;
  children?: ReactNode;
}

/**
 * Collapsed technical audit disclosure keeping internal IDs, versions, and raw error details
 * out of primary business workflows while keeping them accessible for supervisors and auditors.
 */
export function AuditDisclosure({
  summary = 'Technical audit details',
  items = [],
  children,
}: AuditDisclosureProps) {
  const cleanItems = items.filter((item) => item.value.trim().length > 0);
  if (cleanItems.length === 0 && !children) return null;

  return (
    <details className="audit-disclosure">
      <summary>{summary}</summary>
      {cleanItems.length > 0 && (
        <dl className="audit-disclosure-list">
          {cleanItems.map((item) => (
            <div key={item.label} className="audit-disclosure-row">
              <dt>{item.label}</dt>
              <dd className="mono-num">{item.value}</dd>
            </div>
          ))}
        </dl>
      )}
      {children}
    </details>
  );
}
