import {useEffect,useId,useRef,type ReactNode} from 'react';

export interface DialogProps {
  open: boolean;
  onClose: () => void;
  title: string;
  subtitle?: string;
  variant?: 'modal' | 'drawer-right';
  size?: 'sm' | 'md' | 'lg';
  lightDismiss?: boolean;
  footer?: ReactNode;
  children: ReactNode;
}

/**
 * Native <dialog> modal and right-hand slide-over drawer adapted from the
 * Café Yza ERP donor design system (zero external runtime dependencies).
 */
export function Dialog({
  open,
  onClose,
  title,
  subtitle,
  variant = 'modal',
  size = 'md',
  lightDismiss = variant === 'drawer-right',
  footer,
  children,
}: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();

  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    if (open && !el.open) el.showModal();
    else if (!open && el.open) el.close();
  }, [open]);

  useEffect(() => {
    const el = ref.current;
    if (!el || !lightDismiss) return;
    if ('closedBy' in HTMLDialogElement.prototype) return;

    let pressedOutside = false;
    const isOutside = (e: PointerEvent) => {
      const r = el.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    const onDown = (e: PointerEvent) => { pressedOutside = isOutside(e); };
    const onUp = (e: PointerEvent) => {
      if (pressedOutside && isOutside(e)) el.close();
      pressedOutside = false;
    };
    el.addEventListener('pointerdown', onDown);
    el.addEventListener('pointerup', onUp);
    return () => {
      el.removeEventListener('pointerdown', onDown);
      el.removeEventListener('pointerup', onUp);
    };
  }, [lightDismiss]);

  const isDrawer = variant === 'drawer-right';
  const closedByValue = lightDismiss ? 'any' : 'closerequest';

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      data-scrim={isDrawer ? 'subtle' : 'blocking'}
      onClose={() => {
        if (ref.current) ref.current.returnValue = '';
        onClose();
      }}
      {...({closedby: closedByValue} as Record<string, string>)}
      className={`cafe-dialog cafe-dialog-${variant} cafe-dialog-${size}`}
    >
      <div className="cafe-dialog-header">
        <div>
          <h3 id={titleId}>{title}</h3>
          {subtitle && <p className="muted">{subtitle}</p>}
        </div>
        <button type="button" className="secondary cafe-dialog-close" aria-label="Close dialog" onClick={onClose}>
          ✕
        </button>
      </div>
      <div className="cafe-dialog-body">{children}</div>
      {footer && <div className="cafe-dialog-footer">{footer}</div>}
    </dialog>
  );
}

export interface ConfirmDialogProps {
  open: boolean;
  onClose: () => void;
  onConfirm: () => void;
  title: string;
  subtitle?: string;
  body: string;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: 'primary' | 'danger';
  busy?: boolean;
}

/**
 * Accessible in-app confirmation modal replacing blocking native window.confirm() calls.
 */
export function ConfirmDialog({
  open,
  onClose,
  onConfirm,
  title,
  subtitle,
  body,
  confirmLabel = 'Confirm',
  cancelLabel = 'Cancel',
  tone = 'primary',
  busy = false,
}: ConfirmDialogProps) {
  return (
    <Dialog open={open} onClose={onClose} title={title} subtitle={subtitle} size="sm">
      <p className="muted" style={{ marginTop: 0 }}>{body}</p>
      <div className="action-row">
        <button
          type="button"
          className={tone === 'danger' ? 'danger' : 'primary'}
          disabled={busy}
          onClick={onConfirm}
        >
          {confirmLabel}
        </button>
        <button type="button" className="secondary" disabled={busy} onClick={onClose}>
          {cancelLabel}
        </button>
      </div>
    </Dialog>
  );
}
