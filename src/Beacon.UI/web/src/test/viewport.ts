import { vi } from 'vitest';

/**
 * Answers `min-width` media queries as a window of the given width would, until the test's globals are restored
 * (`vi.unstubAllGlobals()`). jsdom evaluates media queries against a fixed 1024 px window, which is the icon rail.
 */
export function stubViewportWidth(width: number): void {
  vi.stubGlobal('matchMedia', (query: string) => {
    const min = /\(min-width:\s*(\d+)px\)/.exec(query);
    return {
      media: query,
      matches: min != null && width >= Number(min[1]),
      addEventListener: () => {},
      removeEventListener: () => {},
    };
  });
}
