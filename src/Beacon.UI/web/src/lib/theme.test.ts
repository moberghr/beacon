import { afterEach, describe, expect, it, vi } from 'vitest';
import { applyTheme, resolveTheme, setTheme, storedTheme, THEME_STORAGE_KEY } from './theme';

function mockSystemScheme(dark: boolean) {
  vi.stubGlobal(
    'matchMedia',
    vi.fn().mockReturnValue({ matches: dark, addEventListener: vi.fn(), removeEventListener: vi.fn() }),
  );
}

describe('theme', () => {
  afterEach(() => {
    window.localStorage.clear();
    vi.unstubAllGlobals();
    delete document.documentElement.dataset.theme;
    document.documentElement.style.colorScheme = '';
  });

  it('is light when nothing is stored or the stored value is not a theme', () => {
    expect(storedTheme()).toBe('light');
    window.localStorage.setItem(THEME_STORAGE_KEY, 'purple');
    expect(storedTheme()).toBe('light');
  });

  it('stores the choice and applies it to the root element with color-scheme', () => {
    setTheme('dark');
    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
    expect(storedTheme()).toBe('dark');
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(document.documentElement.style.colorScheme).toBe('dark');
  });

  it('follows the operating system when the choice is system', () => {
    mockSystemScheme(true);
    expect(resolveTheme('system')).toBe('dark');
    applyTheme('system');
    expect(document.documentElement.dataset.theme).toBe('dark');

    mockSystemScheme(false);
    applyTheme('system');
    expect(document.documentElement.dataset.theme).toBe('light');
    expect(document.documentElement.style.colorScheme).toBe('light');
  });

  it('still applies the theme when storage refuses the write', () => {
    const setItem = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    setTheme('dark');
    expect(document.documentElement.dataset.theme).toBe('dark');
    setItem.mockRestore();
  });
});
