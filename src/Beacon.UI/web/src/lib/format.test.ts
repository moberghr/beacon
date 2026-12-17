import { describe, expect, it } from 'vitest';
import { formatDuration } from './format';

describe('formatDuration', () => {
  it('returns a dash for a missing or invalid value', () => {
    expect(formatDuration(null)).toBe('—');
    expect(formatDuration(undefined)).toBe('—');
    expect(formatDuration(Number.NaN)).toBe('—');
    expect(formatDuration(-5)).toBe('—');
  });

  it('shows whole milliseconds below a second', () => {
    expect(formatDuration(0)).toBe('0 ms');
    expect(formatDuration(38.4)).toBe('38 ms');
    expect(formatDuration(999)).toBe('999 ms');
  });

  it('shows seconds with two decimals below ten seconds and one above', () => {
    expect(formatDuration(1000)).toBe('1.00 s');
    expect(formatDuration(1980)).toBe('1.98 s');
    expect(formatDuration(12_440)).toBe('12.4 s');
  });

  it('shows minutes and seconds from a minute on', () => {
    expect(formatDuration(60_000)).toBe('1 min');
    expect(formatDuration(95_000)).toBe('1 min 35 s');
    expect(formatDuration(119_600)).toBe('2 min');
  });
});
