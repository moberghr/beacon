import '@testing-library/jest-dom/vitest';
import { afterAll, afterEach, beforeAll } from 'vitest';
import { setupServer } from 'msw/node';
import { handlers } from './src/test/handlers';

export const mswServer = setupServer(...handlers);

beforeAll(() => mswServer.listen({ onUnhandledFrame: 'error' }));
afterEach(() => mswServer.resetHandlers());
afterAll(() => mswServer.close());

// jsdom has no modal dialogs. This is the part the components use: showModal() opens the dialog and remembers where
// focus was, close() closes it, returns focus and fires "close". Focus containment and the top layer are the
// browser's and are covered by the Playwright tests.
if (typeof HTMLDialogElement !== 'undefined' && typeof HTMLDialogElement.prototype.showModal !== 'function') {
  const focusBefore = new WeakMap<HTMLDialogElement, Element | null>();
  HTMLDialogElement.prototype.showModal = function showModal(this: HTMLDialogElement) {
    focusBefore.set(this, document.activeElement);
    this.setAttribute('open', '');
  };
  HTMLDialogElement.prototype.close = function close(this: HTMLDialogElement) {
    if (!this.hasAttribute('open')) {
      return;
    }
    this.removeAttribute('open');
    const before = focusBefore.get(this);
    if (before instanceof HTMLElement) {
      before.focus();
    }
    this.dispatchEvent(new Event('close'));
  };
}
