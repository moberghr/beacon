import { useSyncExternalStore } from 'react';

/** Row density of every list. One choice for the whole app, kept in localStorage. */
export type Density = 'comfortable' | 'compact';

export const DENSITY_STORAGE_KEY = 'beacon.density';

const listeners = new Set<() => void>();

function read(): Density {
  try {
    return window.localStorage.getItem(DENSITY_STORAGE_KEY) === 'compact' ? 'compact' : 'comfortable';
  } catch {
    return 'comfortable';
  }
}

/**
 * Writes the choice on the root element, where the row padding token reads it: `DataTable` and every native table
 * built from `tableStyles` follow it.
 */
export function applyDensity(): void {
  document.documentElement.dataset.density = read();
}

function subscribe(listener: () => void): () => void {
  const onStorage = () => {
    applyDensity();
    listener();
  };
  listeners.add(listener);
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

export function setDensity(density: Density): void {
  try {
    window.localStorage.setItem(DENSITY_STORAGE_KEY, density);
  } catch {
    // Storage is unavailable: nothing to keep, and nothing to tell the lists either.
    return;
  }
  applyDensity();
  for (const listener of listeners) listener();
}

export function useDensity(): Density {
  return useSyncExternalStore(subscribe, read, () => 'comfortable');
}
