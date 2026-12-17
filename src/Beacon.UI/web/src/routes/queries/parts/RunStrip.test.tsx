import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { RunStrip, describeRuns } from './RunStrip';

const twelve = (fill: string) => Array.from({ length: 12 }, () => fill);

describe('RunStrip', () => {
  it('says a mixed strip in words, newest last', () => {
    const runs = [...twelve('ok').slice(0, 9), 'warn', 'ok', 'crit'];
    render(<RunStrip runs={runs} />);

    const strip = screen.getByRole('img', {
      name: 'Last 12 runs: 10 succeeded, 1 skipped, 1 failed. Newest run failed.',
    });
    const bars = strip.querySelectorAll('[data-outcome]');
    expect(bars).toHaveLength(12);
    expect(bars[9]).toHaveAttribute('data-outcome', 'warn');
    expect(bars[11]).toHaveAttribute('data-outcome', 'crit');
    expect(bars[11]).toHaveClass('bg-crit-fill');
  });

  it('says an all-ok strip without counts that are zero', () => {
    render(<RunStrip runs={twelve('ok')} />);

    expect(
      screen.getByRole('img', { name: 'Last 12 runs: 12 succeeded. Newest run succeeded.' }),
    ).toBeInTheDocument();
  });

  it('draws fewer than 12 runs at the right and leaves the leading slots empty', () => {
    render(<RunStrip runs={['ok', 'crit', 'warn']} />);

    const strip = screen.getByRole('img', {
      name: 'Last 3 runs: 1 succeeded, 1 skipped, 1 failed. Newest run was skipped.',
    });
    const outcomes = [...strip.querySelectorAll('[data-outcome]')].map(x => x.getAttribute('data-outcome'));
    expect(outcomes).toEqual([...Array.from({ length: 9 }, () => 'none'), 'ok', 'crit', 'warn']);
    expect(strip.querySelector('[data-outcome="none"]')).toHaveClass('bg-surface-sunk');
  });

  it('says a single run on its own', () => {
    expect(describeRuns(['crit'])).toBe('Last run failed.');
  });

  it('keeps only the newest 12 runs', () => {
    expect(describeRuns([...twelve('crit'), ...twelve('ok')])).toBe('Last 12 runs: 12 succeeded. Newest run succeeded.');
  });

  it('shows "No runs yet" instead of an empty strip', () => {
    render(<RunStrip runs={[]} />);

    expect(screen.getByText('No runs yet')).toBeInTheDocument();
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    expect(describeRuns([])).toBe('');
  });

  it('is hidden from assistive technology when decorative', () => {
    const { container } = render(<RunStrip runs={['ok']} decorative />);

    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    expect(container.firstElementChild).toHaveAttribute('aria-hidden', 'true');
  });
});
