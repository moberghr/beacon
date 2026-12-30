import { useMemo, type KeyboardEvent, type ReactNode, type SyntheticEvent } from 'react';
import { createPortal } from 'react-dom';
import { X } from 'lucide-react';
import { cn } from '@/lib/utils';
import { outsidePress, supportsClosedBy, useModalRef } from './modal';

export type DialogSize = 'sm' | 'md' | 'lg' | 'xl';

interface DialogProps {
  open: boolean;
  onClose: () => void;
  title: ReactNode;
  sub?: ReactNode;
  size?: DialogSize;
  children: ReactNode;
  footer?: ReactNode;
  closeOnBackdrop?: boolean;
  closeOnEscape?: boolean;
  /** False while closing would lose something still going on: nothing closes it then, its own button included. */
  closable?: boolean;
  ariaLabel?: string;
}

const sizeWidth: Record<DialogSize, number> = {
  sm: 420,
  md: 580,
  lg: 760,
  xl: 960,
};

/**
 * Reusable dialog shell: a native modal `<dialog>`. The browser keeps focus inside it, makes the page behind it inert
 * and returns focus to where it was on close. Escape closes it and so does a press on the backdrop (each
 * configurable).
 */
export function Dialog(props: DialogProps) {
  if (!props.open) {
    return null;
  }
  return <OpenDialog {...props} />;
}

function OpenDialog({
  onClose,
  title,
  sub,
  size = 'md',
  children,
  footer,
  closeOnBackdrop: backdropCloses = true,
  closeOnEscape: escapeCloses = true,
  closable = true,
  ariaLabel,
}: DialogProps) {
  const closeOnBackdrop = closable && backdropCloses;
  const closeOnEscape = closable && escapeCloses;
  const modalRef = useModalRef(onClose, true);

  // What the browser may close on its own: a press outside and a close request (Escape, the back gesture), a close
  // request only, or nothing.
  const closedBy = closeOnBackdrop && closeOnEscape ? 'any' : closeOnEscape ? 'closerequest' : 'none';
  const browserClosesOnBackdrop = closedBy === 'any' && supportsClosedBy();
  const backdropPress = useMemo(() => outsidePress(() => onClose()), [onClose]);

  const onKeyDown = (e: KeyboardEvent<HTMLDialogElement>) => {
    if (e.key !== 'Escape') {
      return;
    }
    // Escape is answered here and not left to the browser: a control inside (a picker, an editor) that already took
    // it keeps the dialog open, and a dialog that must not close on Escape stays open in every browser.
    if (e.defaultPrevented) {
      return;
    }
    e.preventDefault();
    e.stopPropagation();
    if (closeOnEscape) {
      onClose();
    }
  };

  // A close request that is not a key (the back gesture, a press on the backdrop). The dialog closes by leaving the
  // page, so the browser's own close is always cancelled.
  const onCancel = (e: SyntheticEvent<HTMLDialogElement>) => {
    if (e.target !== e.currentTarget) {
      return;
    }
    e.preventDefault();
    if (closeOnEscape || closeOnBackdrop) {
      onClose();
    }
  };

  return createPortal(
    // oxlint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape and the press on the backdrop, the dialog's own keys and pointer
    <dialog
      ref={modalRef}
      {...{ closedby: closedBy }}
      aria-label={ariaLabel ?? (typeof title === 'string' ? title : undefined)}
      tabIndex={-1}
      onKeyDown={onKeyDown}
      onCancel={onCancel}
      {...(closeOnBackdrop && !browserClosesOnBackdrop ? backdropPress : {})}
      style={{ width: `min(100% - 2rem, ${sizeWidth[size]}px)` }}
      className={cn(
        'm-0 mx-auto mt-[8vh] max-h-[84vh] max-w-none flex-col overflow-hidden rounded-lg border border-border bg-surface p-0 text-text shadow-pop outline-hidden open:flex',
        'backdrop:bg-black/35 backdrop:backdrop-blur-xs',
      )}
    >
      <div className="flex items-start gap-3 px-5 pt-4 pb-3 border-b border-border bg-linear-to-b from-surface to-surface-2">
        <div className="flex-1 min-w-0">
          <h2 className="m-0 text-base font-semibold text-text tracking-tighter">{title}</h2>
          {sub && <p className="m-0 mt-1 text-sm text-text-muted">{sub}</p>}
        </div>
        <button
          type="button"
          onClick={onClose}
          disabled={!closable}
          aria-label="Close dialog"
          className="shrink-0 -mr-1 -mt-1 size-8 grid place-items-center rounded-sm text-text-muted hover:bg-surface-2 hover:text-text transition disabled:pointer-events-none disabled:opacity-50"
        >
          <X size={16} />
        </button>
      </div>
      <div className="dialog-body p-5 overflow-y-auto flex-1 [--page-head:0px]">{children}</div>
      {footer && (
        <div className="flex items-center justify-end gap-1.5 px-5 py-3 border-t border-border bg-surface-2">
          {footer}
        </div>
      )}
    </dialog>,
    document.body,
  );
}
