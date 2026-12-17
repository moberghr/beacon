import type { Config } from 'tailwindcss';

/**
 * Beacon — Tailwind config.
 *
 * Colors reference CSS variables defined in `src/index.css` so light/dark
 * mode + runtime tweaks keep working. Switch theme via
 *   document.documentElement.dataset.theme = 'dark'.
 */
export default {
  content: ['./index.html', './src/**/*.{ts,tsx,js,jsx}'],
  darkMode: ['selector', '[data-theme="dark"]'],
  theme: {
    extend: {
      // Shell breakpoints: the sidebar is a drawer below `rail`, an icon rail up to `wide`, full from there.
      screens: {
        rail: '701px',
        wide: '1101px',
      },
      colors: {
        brand: {
          50: 'var(--brand-50)',
          100: 'var(--brand-100)',
          200: 'var(--brand-200)',
          300: 'var(--brand-300)',
          400: 'var(--brand-400)',
          500: 'var(--brand-500)',
          600: 'var(--brand-600)',
          700: 'var(--brand-700)',
          800: 'var(--brand-800)',
          900: 'var(--brand-900)',
          DEFAULT: 'var(--brand-500)',
        },
        bg: 'var(--bg)',
        surface: 'var(--surface)',
        'surface-2': 'var(--surface-2)',
        'surface-sunk': 'var(--surface-sunk)',
        border: 'var(--border)',
        'border-strong': 'var(--border-strong)',
        text: 'var(--text)',
        'text-muted': 'var(--text-muted)',
        'text-subtle': 'var(--text-subtle)',
        ok: 'var(--ok)',
        warn: 'var(--warn)',
        crit: 'var(--crit)',
        info: 'var(--info)',
        'ok-bg': 'var(--ok-bg)',
        'warn-bg': 'var(--warn-bg)',
        'crit-bg': 'var(--crit-bg)',
        'info-bg': 'var(--info-bg)',
        'ok-fill': 'var(--ok-fill)',
        'warn-fill': 'var(--warn-fill)',
        'crit-fill': 'var(--crit-fill)',
      },
      fontFamily: {
        sans: ['Geist Variable', 'Geist', 'ui-sans-serif', 'system-ui', '-apple-system', 'Segoe UI', 'sans-serif'],
        mono: ['Geist Mono Variable', 'Geist Mono', 'ui-monospace', 'SF Mono', 'Menlo', 'monospace'],
      },
      fontSize: {
        '2xs': ['10px', { lineHeight: '1.3' }],
        xs: ['11px', { lineHeight: '1.4' }],
        sm: ['12.5px', { lineHeight: '1.5' }],
        base: ['14px', { lineHeight: '1.5' }],
        lg: ['16px', { lineHeight: '1.5' }],
      },
      borderRadius: {
        xs: '4px',
        sm: '6px',
        md: '8px',
        lg: '12px',
        xl: '16px',
      },
      boxShadow: {
        sm: '0 1px 2px oklch(20% 0.02 240 / 0.04), 0 1px 1px oklch(20% 0.02 240 / 0.03)',
        md: '0 2px 4px oklch(20% 0.02 240 / 0.04), 0 4px 12px oklch(20% 0.02 240 / 0.05)',
        pop: '0 8px 24px oklch(20% 0.02 240 / 0.08), 0 2px 4px oklch(20% 0.02 240 / 0.04)',
        ring: '0 0 0 3px oklch(43.5% 0.261 278 / 0.20)',
      },
      letterSpacing: {
        tightish: '-0.01em',
        tighter: '-0.025em',
        title: '-0.028em',
        label: '0.08em',
      },
      keyframes: {
        'skeleton': {
          '0%, 100%': { opacity: '1' },
          '50%': { opacity: '0.45' },
        },
      },
      animation: {
        skeleton: 'skeleton 1.6s ease-in-out infinite',
      },
    },
  },
  plugins: [],
} satisfies Config;
