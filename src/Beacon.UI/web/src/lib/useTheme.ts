import { useSyncExternalStore } from 'react';
import { applyTheme, setTheme as storeTheme, storedTheme, watchSystemTheme, type Theme } from './theme';

/**
 * One theme choice for the whole app: every caller reads the same value, and one watcher follows the operating
 * system while the choice is `system`.
 */
const listeners = new Set<() => void>();

/** The choice of this visit when the browser refuses storage; null while storage holds it. */
let unstored: Theme | null = null;
let stopWatching: (() => void) | null = null;

function read(): Theme {
  return unstored ?? storedTheme();
}

function notify(): void {
  for (const listener of listeners) listener();
}

function onStorage(): void {
  applyTheme(read());
  notify();
}

function subscribe(listener: () => void): () => void {
  if (listeners.size === 0) {
    stopWatching = watchSystemTheme(() => {
      if (read() === 'system') applyTheme('system');
    });
    window.addEventListener('storage', onStorage);
  }
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) {
      stopWatching?.();
      stopWatching = null;
      window.removeEventListener('storage', onStorage);
    }
  };
}

function setTheme(next: Theme): void {
  storeTheme(next);
  unstored = storedTheme() === next ? null : next;
  notify();
}

/** The user's theme choice and a setter. While the choice is `system`, the page follows the operating system live. */
export function useTheme(): { theme: Theme; setTheme: (theme: Theme) => void } {
  const theme = useSyncExternalStore(subscribe, read, () => 'light' as Theme);
  return { theme, setTheme };
}
