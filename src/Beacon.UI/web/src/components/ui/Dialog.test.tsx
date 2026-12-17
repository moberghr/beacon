import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { Dialog } from './Dialog';

describe('Dialog accessibility', () => {
  it('renders as a labelled modal dialog', () => {
    render(
      <Dialog open onClose={() => {}} title="Settings">
        <button>Inside</button>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog', { name: 'Settings' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
  });

  it('closes on Escape', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <button>Inside</button>
      </Dialog>,
    );
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('leaves an Escape that a layer above already handled', () => {
    const onClose = vi.fn();
    render(
      <Dialog open onClose={onClose} title="Settings">
        <button>Inside</button>
      </Dialog>,
    );
    const handled = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    handled.preventDefault();
    document.dispatchEvent(handled);
    expect(onClose).not.toHaveBeenCalled();
  });

  it('traps Tab focus within the dialog', () => {
    render(
      <Dialog open onClose={() => {}} title="Settings">
        <button>First</button>
        <button>Last</button>
      </Dialog>,
    );

    const first = screen.getByRole('button', { name: 'First' });
    const closeBtn = screen.getByRole('button', { name: 'Close dialog' });

    // Forward Tab from the last focusable wraps to the first.
    const focusables = screen.getAllByRole('button');
    const last = focusables[focusables.length - 1];
    last.focus();
    fireEvent.keyDown(document, { key: 'Tab' });
    expect(document.activeElement).toBe(closeBtn);

    // Shift+Tab from the first focusable wraps to the last.
    closeBtn.focus();
    fireEvent.keyDown(document, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(last);

    // Sanity: first button is inside the dialog and reachable.
    expect(first).toBeInTheDocument();
  });

  it('renders via portal and closes on backdrop mousedown but not on panel mousedown', () => {
    const onClose = vi.fn();
    const { container } = render(
      <Dialog open onClose={onClose} title="Settings">
        <p>content</p>
      </Dialog>,
    );
    const dialog = screen.getByRole('dialog', { name: 'Settings' });
    expect(container.contains(dialog)).toBe(false);

    fireEvent.mouseDown(dialog);
    fireEvent.mouseDown(screen.getByText('content'));
    expect(onClose).not.toHaveBeenCalled();

    fireEvent.mouseDown(dialog.parentElement as HTMLElement);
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

  it('returns focus to the opener when it closes', () => {
    function Harness({ open }: { open: boolean }) {
      return (
        <>
          <button>Opener</button>
          <Dialog open={open} onClose={() => {}} title="Settings">
            <p>content</p>
          </Dialog>
        </>
      );
    }
    const { rerender } = render(<Harness open={false} />);
    const opener = screen.getByRole('button', { name: 'Opener' });
    opener.focus();
    rerender(<Harness open />);
    rerender(<Harness open={false} />);
    expect(document.activeElement).toBe(opener);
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
