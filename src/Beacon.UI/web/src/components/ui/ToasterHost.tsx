import { useEffect, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useTopModal } from './modal';

/**
 * Keeps the toasts usable while a modal dialog is open. A modal makes everything outside it inert and covers it, so
 * the toasts live in one element that moves into the newest open dialog and back to the body when the last one
 * closes. The element itself never unmounts: a toast on screen stays on screen through the move.
 */
export function ToasterHost({ children }: { children: ReactNode }) {
  const [host] = useState(() => document.createElement('div'));
  const modal = useTopModal();

  useEffect(() => {
    (modal ?? document.body).append(host);
  }, [host, modal]);

  useEffect(() => () => host.remove(), [host]);

  return createPortal(children, host);
}
