import { useSyncExternalStore } from 'react';

/**
 * How the sidebar is shown at the current width: a drawer on phones, an icon rail on small screens, full from there.
 * The numbers match the `rail` and `wide` screens in tailwind.config.ts.
 */
export type ShellMode = 'drawer' | 'rail' | 'full';

const RAIL_QUERY = '(min-width: 701px)';
const WIDE_QUERY = '(min-width: 1101px)';

function read(): ShellMode {
  if (typeof window.matchMedia !== 'function') return 'full';
  if (window.matchMedia(WIDE_QUERY).matches) return 'full';
  return window.matchMedia(RAIL_QUERY).matches ? 'rail' : 'drawer';
}

function subscribe(listener: () => void): () => void {
  if (typeof window.matchMedia !== 'function') return () => {};
  const queries = [window.matchMedia(RAIL_QUERY), window.matchMedia(WIDE_QUERY)];
  for (const query of queries) query.addEventListener('change', listener);
  return () => {
    for (const query of queries) query.removeEventListener('change', listener);
  };
}

export function useShellMode(): ShellMode {
  return useSyncExternalStore(subscribe, read, () => 'full');
}

/** "⌘" on Apple devices, "Ctrl" elsewhere: the modifier of the command palette's shortcut. */
export function paletteModifier(): string {
  return /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘' : 'Ctrl';
}
