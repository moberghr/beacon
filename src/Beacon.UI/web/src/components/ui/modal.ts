import { useCallback, useEffect, useRef, useSyncExternalStore } from 'react';

/**
 * Modal dialogs are native: a `<dialog>` opened with `showModal()`. The browser puts it in the top layer, makes the
 * rest of the page inert, keeps focus inside it and returns focus to where it was when the dialog closes.
 *
 * The open ones are listed here, oldest first, because everything outside the newest is inert: what must stay usable
 * while a dialog is open (the toasts) moves into it (see `ToasterHost`).
 */
const openModals: HTMLDialogElement[] = [];
const listeners = new Set<() => void>();

function notify() {
  for (const listener of listeners) {
    listener();
  }
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

function topModal(): HTMLDialogElement | null {
  return openModals.at(-1) ?? null;
}

/** Whether a native modal dialog is open. Everything outside the newest one is inert. */
export function hasOpenModal(): boolean {
  return openModals.length > 0;
}

/** The newest open modal dialog, or null. */
export function useTopModal(): HTMLDialogElement | null {
  return useSyncExternalStore(subscribe, topModal, () => null);
}

/** Whether the browser closes a dialog on a press outside it (`closedby="any"`). Safari does not yet. */
export function supportsClosedBy(): boolean {
  return typeof HTMLDialogElement !== 'undefined' && 'closedBy' in HTMLDialogElement.prototype;
}

/**
 * The ref of a `<dialog>` that is a modal for as long as it is rendered: it opens when the element mounts and closes
 * when it unmounts. `onDismissed` runs when the browser closed it on its own (a close request the page did not
 * answer), so the owner's state follows.
 */
export function useModalRef(onDismissed: () => void, focusSelf = false): (element: HTMLDialogElement) => () => void {
  const latest = useRef(onDismissed);
  useEffect(() => {
    latest.current = onDismissed;
  });

  return useCallback(
    (element: HTMLDialogElement) => {
      if (!element.open) {
        element.showModal();
      }
      if (focusSelf) {
        element.focus();
      }
      openModals.push(element);
      notify();

      let closing = false;
      // The "close" event arrives a task after close(). One still on its way from an earlier mount of this element
      // (React's development double mount closes and opens it again) finds the dialog open: that is not a dismissal.
      const onClose = () => {
        if (!closing && !element.open) {
          latest.current();
        }
      };
      element.addEventListener('close', onClose);

      return () => {
        closing = true;
        element.removeEventListener('close', onClose);
        const index = openModals.indexOf(element);
        if (index >= 0) {
          openModals.splice(index, 1);
        }
        // Closed while still in the document, so the browser returns focus to where it was.
        if (element.open) {
          element.close();
        }
        notify();
      };
    },
    [focusSelf],
  );
}

/**
 * A press that starts and ends outside the dialog's box, on the dialog itself (its backdrop): the fallback for
 * browsers without `closedby`. Returns the two handlers to put on the `<dialog>`.
 */
export function outsidePress(onOutside: () => void) {
  let pressedOutside = false;
  const isOutside = (e: { target: EventTarget; currentTarget: EventTarget; clientX: number; clientY: number }) => {
    if (e.target !== e.currentTarget) {
      return false;
    }
    const box = (e.currentTarget as HTMLElement).getBoundingClientRect();
    return e.clientX < box.left || e.clientX > box.right || e.clientY < box.top || e.clientY > box.bottom;
  };
  return {
    onPointerDown: (e: React.PointerEvent<HTMLDialogElement>) => {
      pressedOutside = isOutside(e);
    },
    onPointerUp: (e: React.PointerEvent<HTMLDialogElement>) => {
      if (pressedOutside && isOutside(e)) {
        onOutside();
      }
      pressedOutside = false;
    },
  };
}
