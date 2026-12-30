import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { Dialog } from './Dialog';
import { ToasterHost } from './ToasterHost';

// Focus containment, the inert page and the top layer are the browser's own and are covered in e2e/dialogs.spec.ts.
describe('Dialog', () => {
  it('opens as a labelled native modal dialog, outside the element that rendered it', () => {
    const { container } = render(
      <Dialog open onClose={() => {}} title="Settings">
        <button>Inside</button>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog', { name: 'Settings' });
    expect(dialog.tagName).toBe('DIALOG');
    expect(dialog).toHaveAttribute('open');
    expect(dialog).toHaveAttribute('closedby', 'any');
    expect(dialog).not.toHaveAttribute('aria-modal');
    expect(container.contains(dialog)).toBe(false);
  });

  it('closes on Escape', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <button>Inside</button>
      </Dialog>,
    );
    fireEvent.keyDown(screen.getByRole('button', { name: 'Inside' }), { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('leaves an Escape that a control inside it already took', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <input
          aria-label="Picker"
          onKeyDown={e => {
            if (e.key === 'Escape') e.preventDefault();
          }}
        />
      </Dialog>,
    );
    fireEvent.keyDown(screen.getByLabelText('Picker'), { key: 'Escape' });
    expect(onClose).not.toHaveBeenCalled();
  });

  it('closes in no way while it may not be closed', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Upload" closable={false}>
        <button>Inside</button>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveAttribute('closedby', 'none');
    fireEvent.keyDown(screen.getByRole('button', { name: 'Inside' }), { key: 'Escape' });
    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));
    fireEvent.pointerDown(dialog);
    fireEvent.click(dialog);
    expect(screen.getByRole('button', { name: 'Close dialog' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Close dialog' }));
    expect(onClose).not.toHaveBeenCalled();
  });

  it('closes on a close request that is not a key', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <p>content</p>
      </Dialog>,
    );
    const request = new Event('cancel', { cancelable: true });
    screen.getByRole('dialog').dispatchEvent(request);
    expect(onClose).toHaveBeenCalledTimes(1);
    // The dialog closes by leaving the page, never by the browser's own close.
    expect(request.defaultPrevented).toBe(true);
  });

  it('stays open on Escape, a close request and a press outside when it must not close that way', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Key" closeOnEscape={false} closeOnBackdrop={false}>
        <button>Inside</button>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveAttribute('closedby', 'none');

    const escape = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    screen.getByRole('button', { name: 'Inside' }).dispatchEvent(escape);
    // Taken, so the browser does not close the dialog either.
    expect(escape.defaultPrevented).toBe(true);

    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));
    fireEvent.pointerDown(dialog, { clientX: 500, clientY: 500 });
    fireEvent.pointerUp(dialog, { clientX: 500, clientY: 500 });
    expect(onClose).not.toHaveBeenCalled();
  });

  it('closes on a press outside its box where the browser does not do that itself, not on a press inside', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <p>content</p>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog');
    vi.spyOn(dialog, 'getBoundingClientRect').mockReturnValue(new DOMRect(100, 100, 400, 300));

    // On the content, and on the dialog's own padding.
    fireEvent.pointerDown(screen.getByText('content'), { clientX: 200, clientY: 200 });
    fireEvent.pointerUp(screen.getByText('content'), { clientX: 200, clientY: 200 });
    fireEvent.pointerDown(dialog, { clientX: 200, clientY: 200 });
    fireEvent.pointerUp(dialog, { clientX: 200, clientY: 200 });
    // A selection dragged from inside the dialog out onto the backdrop.
    fireEvent.pointerDown(dialog, { clientX: 200, clientY: 200 });
    fireEvent.pointerUp(dialog, { clientX: 20, clientY: 20 });
    expect(onClose).not.toHaveBeenCalled();

    fireEvent.pointerDown(dialog, { clientX: 20, clientY: 20 });
    fireEvent.pointerUp(dialog, { clientX: 20, clientY: 20 });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('does not steal focus when the parent re-renders with a fresh onClose arrow', () => {
    const { rerender } = render(
      <Dialog open onClose={() => {}} title="Settings">
        <input aria-label="Name" />
      </Dialog>,
    );
    const input = screen.getByLabelText('Name');
    input.focus();

    rerender(
      <Dialog open onClose={() => {}} title="Settings">
        <input aria-label="Name" />
      </Dialog>,
    );
    expect(document.activeElement).toBe(input);
  });

  it('closes the native dialog when it leaves the page, without reporting that as a dismissal', () => {
    const onClose = vi.fn();
    function Harness({ open }: { open: boolean }) {
      return (
        <>
          <button>Opener</button>
          <Dialog open={open} onClose={onClose} title="Settings">
            <p>content</p>
          </Dialog>
        </>
      );
    }
    const { rerender } = render(<Harness open={false} />);
    const opener = screen.getByRole('button', { name: 'Opener' });
    opener.focus();
    rerender(<Harness open />);
    const close = vi.spyOn(screen.getByRole('dialog') as HTMLDialogElement, 'close');
    rerender(<Harness open={false} />);

    // close() is what makes the browser return focus to the opener.
    expect(close).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(opener);
    expect(onClose).not.toHaveBeenCalled();
  });

  it('renders the close button as type=button', () => {
    render(
      <Dialog open onClose={() => {}} title="Settings">
        <p>content</p>
      </Dialog>,
    );
    expect(screen.getByRole('button', { name: 'Close dialog' })).toHaveAttribute('type', 'button');
  });
});

describe('ToasterHost', () => {
  it('keeps its content in the newest open dialog, and in the page when none is open', () => {
    function Harness({ first, second }: { first: boolean; second: boolean }) {
      return (
        <>
          <ToasterHost>
            <p>Saved</p>
          </ToasterHost>
          <Dialog open={first} onClose={() => {}} title="First">
            <p>one</p>
          </Dialog>
          <Dialog open={second} onClose={() => {}} title="Second">
            <p>two</p>
          </Dialog>
        </>
      );
    }
    const { rerender, unmount } = render(<Harness first={false} second={false} />);
    const toast = screen.getByText('Saved');
    expect(toast.closest('dialog')).toBeNull();
    expect(document.body.contains(toast)).toBe(true);

    rerender(<Harness first second={false} />);
    expect(toast.closest('dialog')).toBe(screen.getByRole('dialog', { name: 'First' }));

    rerender(<Harness first second />);
    expect(toast.closest('dialog')).toBe(screen.getByRole('dialog', { name: 'Second' }));

    rerender(<Harness first second={false} />);
    expect(toast.closest('dialog')).toBe(screen.getByRole('dialog', { name: 'First' }));

    // The same element all along: a toast on screen is not rendered again by the move.
    rerender(<Harness first={false} second={false} />);
    expect(screen.getByText('Saved')).toBe(toast);
    expect(toast.closest('dialog')).toBeNull();
    expect(document.body.contains(toast)).toBe(true);

    unmount();
    expect(document.body.contains(toast)).toBe(false);
  });
});
