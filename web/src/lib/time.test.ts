import { describe, expect, it } from 'vitest';
import { formatShopDateTime, formatShopTime, shopToday } from './time.ts';

describe('formatShopTime', () => {
  it('shows a UTC instant in the shop time zone, not the browser or server zone', () => {
    // 22:30 UTC on 24 Dec is 11:30 am on 25 Dec in Auckland (NZDT, UTC+13).
    expect(formatShopTime('2026-12-24T22:30:00Z', 'Pacific/Auckland')).toBe('11:30 am');
    expect(formatShopTime('2026-12-24T22:30:00Z', 'UTC')).toBe('10:30 pm');
  });

  it('follows daylight saving in Pacific/Auckland', () => {
    // NZST (UTC+12) in winter, NZDT (UTC+13) in summer: the same UTC clock time reads an hour apart.
    expect(formatShopTime('2026-07-01T20:00:00Z', 'Pacific/Auckland')).toBe('8:00 am');
    expect(formatShopTime('2026-01-01T20:00:00Z', 'Pacific/Auckland')).toBe('9:00 am');
    // DST ends 5 Apr 2026 at 3:00 am NZDT -> 2:00 am NZST (14:00 UTC on 4 Apr).
    expect(formatShopTime('2026-04-04T13:30:00Z', 'Pacific/Auckland')).toBe('2:30 am');
    expect(formatShopTime('2026-04-04T14:30:00Z', 'Pacific/Auckland')).toBe('2:30 am');
  });

  it('includes the day when asked', () => {
    expect(formatShopDateTime('2026-12-24T22:30:00Z', 'Pacific/Auckland')).toContain('25 Dec');
  });
});

describe('shopToday', () => {
  it("returns the shop's local date, which can differ from the UTC date", () => {
    const now = new Date('2026-12-24T22:30:00Z');
    expect(shopToday('Pacific/Auckland', now)).toBe('2026-12-25');
    expect(shopToday('UTC', now)).toBe('2026-12-24');
  });
});
