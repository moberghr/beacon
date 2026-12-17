import { useCallback, useEffect, useRef, useState } from 'react';
import { Outlet, useLocation } from 'react-router-dom';
import { Menu } from 'lucide-react';
import { Sidebar } from './Sidebar';
import { CommandPalette } from './CommandPalette';
import { useShellMode } from './shell';
import { useHubInvalidations } from '@/lib/useHubInvalidations';
import { FunctionalOnlyGate } from '@/auth/FunctionalOnlyGate';

/**
 * The signed-in frame: the sidebar (full, an icon rail on small screens, a drawer on phones), the page beside it,
 * and the command palette. There is no top bar; each page brings its own header.
 */
export function AppShell() {
  useHubInvalidations();
  const location = useLocation();
  const mode = useShellMode();
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const menuButtonRef = useRef<HTMLButtonElement>(null);
  const drawerRef = useRef<HTMLDivElement>(null);
  const isDrawer = mode === 'drawer';
  const drawerShown = isDrawer && drawerOpen;

  const closeDrawer = useCallback(() => {
    setDrawerOpen(false);
    menuButtonRef.current?.focus();
  }, []);

  // Opening a page closes the drawer; so does leaving the phone width.
  useEffect(() => {
    setDrawerOpen(false);
  }, [location.pathname, mode]);

  // ⌘K or Ctrl+K opens and closes the palette from anywhere, also from inside a text field.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setPaletteOpen(open => !open);
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, []);

  // While the drawer is open: focus moves into it and stays there, Escape closes it, the page does not scroll.
  useEffect(() => {
    if (!drawerShown) return undefined;
    const drawer = drawerRef.current;
    const focusable = () =>
      Array.from(drawer?.querySelectorAll<HTMLElement>('a[href], button:not([disabled])') ?? []).filter(
        element => element.offsetParent !== null,
      );
    focusable()[0]?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        // The command palette above the drawer already took this Escape.
        if (!e.defaultPrevented) closeDrawer();
        return;
      }
      if (e.key !== 'Tab') return;
      const items = focusable();
      if (items.length === 0) return;
      const first = items[0];
      const last = items[items.length - 1];
      if (e.shiftKey && document.activeElement === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && document.activeElement === last) {
        e.preventDefault();
        first.focus();
      }
    };
    document.addEventListener('keydown', onKey);
    const overflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      document.removeEventListener('keydown', onKey);
      document.body.style.overflow = overflow;
    };
  }, [drawerShown, closeDrawer]);

  return (
    <div className="grid min-h-dvh grid-cols-1 bg-bg text-text rail:grid-cols-[56px_minmax(0,1fr)] wide:grid-cols-[224px_minmax(0,1fr)]">
      <a
        href="#main"
        className="sr-only z-[70] rounded-sm bg-surface px-3 py-2 text-sm font-medium text-text shadow-pop focus:not-sr-only focus:fixed focus:left-3 focus:top-3"
      >
        Skip to the page
      </a>

      <div ref={drawerRef} className="contents" role={drawerShown ? 'dialog' : undefined} aria-modal={drawerShown || undefined} aria-label={drawerShown ? 'Menu' : undefined}>
        <Sidebar
          onOpenPalette={() => {
            setDrawerOpen(false);
            setPaletteOpen(true);
          }}
          drawerOpen={drawerOpen}
          onCloseDrawer={closeDrawer}
        />
      </div>
      {drawerShown && (
        <div aria-hidden className="fixed inset-0 z-30 bg-[oklch(20%_0.02_275/0.32)]" onClick={closeDrawer} />
      )}

      {/* Phones have no sidebar on screen: this button, at the page header's start, opens it as a drawer. */}
      <button
        ref={menuButtonRef}
        type="button"
        onClick={() => setDrawerOpen(true)}
        aria-label="Open menu"
        aria-expanded={drawerShown}
        aria-controls="app-sidebar"
        className="fixed left-4 top-4 z-30 grid size-10 place-items-center rounded-[11px] border border-border bg-surface text-text shadow-sm rail:hidden"
      >
        <Menu className="size-[18px]" strokeWidth={1.75} />
      </button>

      {/* Behind the open drawer the page takes no pointer, focus or reading position. */}
      <main id="main" tabIndex={-1} inert={drawerShown} className="min-w-0 overflow-x-clip outline-none">
        <FunctionalOnlyGate>
          <Outlet />
        </FunctionalOnlyGate>
      </main>

      <CommandPalette open={paletteOpen} onClose={() => setPaletteOpen(false)} />
    </div>
  );
}
