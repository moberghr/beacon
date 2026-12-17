import { useCallback, useEffect, useState } from 'react';
import { applyTheme, setTheme as storeTheme, storedTheme, watchSystemTheme, type Theme } from './theme';

/** The user's theme choice and a setter. While the choice is `system`, the page follows the operating system live. */
export function useTheme(): { theme: Theme; setTheme: (theme: Theme) => void } {
  const [theme, setThemeState] = useState<Theme>(storedTheme);

  useEffect(() => {
    if (theme !== 'system') return undefined;
    return watchSystemTheme(() => applyTheme('system'));
  }, [theme]);

  const setTheme = useCallback((next: Theme) => {
    storeTheme(next);
    setThemeState(next);
  }, []);

  return { theme, setTheme };
}
