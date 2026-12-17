import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { THEME_STORAGE_KEY } from './theme';
import { useTheme } from './useTheme';

function mockSystemScheme(dark: boolean) {
  const handlers = new Set<() => void>();
  const query = {
    matches: dark,
    addEventListener: (_: string, handler: () => void) => handlers.add(handler),
    removeEventListener: (_: string, handler: () => void) => handlers.delete(handler),
  };
  vi.stubGlobal('matchMedia', vi.fn().mockReturnValue(query));
  return {
    change(next: boolean) {
      query.matches = next;
      for (const handler of [...handlers]) handler();
    },
    watchers: () => handlers.size,
  };
}

describe('useTheme', () => {
  afterEach(() => {
    window.localStorage.clear();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    delete document.documentElement.dataset.theme;
    document.documentElement.style.colorScheme = '';
  });

  it('gives every caller the same choice', () => {
    mockSystemScheme(false);
    const first = renderHook(() => useTheme());
    const second = renderHook(() => useTheme());

    act(() => first.result.current.setTheme('dark'));

    expect(first.result.current.theme).toBe('dark');
    expect(second.result.current.theme).toBe('dark');
    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
  });

  it('follows the operating system only while the choice is system, with one watcher', () => {
    const system = mockSystemScheme(false);
    const first = renderHook(() => useTheme());
    const second = renderHook(() => useTheme());
    expect(system.watchers()).toBe(1);

    act(() => first.result.current.setTheme('system'));
    act(() => system.change(true));
    expect(document.documentElement.dataset.theme).toBe('dark');

    act(() => second.result.current.setTheme('light'));
    act(() => system.change(true));
    expect(document.documentElement.dataset.theme).toBe('light');

    first.unmount();
    second.unmount();
    expect(system.watchers()).toBe(0);
  });

  it('keeps the choice for the visit when storage refuses the write', () => {
    mockSystemScheme(false);
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('denied');
    });
    const first = renderHook(() => useTheme());
    const second = renderHook(() => useTheme());

    act(() => first.result.current.setTheme('dark'));
    expect(second.result.current.theme).toBe('dark');
    expect(document.documentElement.dataset.theme).toBe('dark');

    vi.restoreAllMocks();
    act(() => first.result.current.setTheme('light'));
    expect(second.result.current.theme).toBe('light');
  });
});
