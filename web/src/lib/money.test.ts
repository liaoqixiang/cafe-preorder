import { describe, expect, it } from 'vitest';
import { formatCents, lineTotalCents } from './money.ts';

describe('formatCents', () => {
  it('formats integer cents as NZD', () => {
    expect(formatCents(550)).toBe('$5.50');
    expect(formatCents(0)).toBe('$0.00');
    expect(formatCents(5)).toBe('$0.05');
    expect(formatCents(123456)).toBe('$1,234.56');
  });

  it('refuses non-integer amounts instead of rounding them silently', () => {
    expect(() => formatCents(5.5)).toThrow(RangeError);
  });
});

describe('lineTotalCents', () => {
  it('adds in integer cents, with no floating-point drift', () => {
    // 0.1 + 0.2 style drift would show up as 30.000000000000004 in dollars.
    expect(lineTotalCents([{ quantity: 1, priceCents: 10 }, { quantity: 1, priceCents: 20 }])).toBe(30);
    expect(lineTotalCents([{ quantity: 3, priceCents: 550 }, { quantity: 2, priceCents: 450 }])).toBe(2550);
    expect(lineTotalCents([])).toBe(0);
  });
});
