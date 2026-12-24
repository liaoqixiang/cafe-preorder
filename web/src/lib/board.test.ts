import { describe, expect, it } from 'vitest';
import type { StaffOrder } from '../api/types.ts';
import { groupBySlot, nextActions, upsertOrder } from './board.ts';

const order = (over: Partial<StaffOrder>): StaffOrder => ({
  id: 'o1',
  code: 'ABC234',
  status: 'Placed',
  version: 1,
  slotId: 's1',
  slotStartUtc: '2026-12-24T22:30:00Z',
  customerFirstName: 'Ana',
  customerPhone: '0211234567',
  totalCents: 550,
  lines: [],
  createdUtc: '2026-12-24T22:00:00Z',
  ...over,
});

describe('nextActions', () => {
  it('follows the status diagram', () => {
    expect(nextActions('Placed').map((a) => a.status)).toEqual(['Accepted', 'Cancelled']);
    expect(nextActions('Accepted').map((a) => a.status)).toEqual(['Ready', 'Cancelled']);
    expect(nextActions('Ready').map((a) => a.status)).toEqual(['Collected']);
    expect(nextActions('Collected')).toEqual([]);
    expect(nextActions('Cancelled')).toEqual([]);
  });
});

describe('groupBySlot', () => {
  it('groups by slot in time order', () => {
    const groups = groupBySlot([
      order({ id: 'a', slotId: 's2', slotStartUtc: '2026-12-24T23:00:00Z' }),
      order({ id: 'b', slotId: 's1', createdUtc: '2026-12-24T22:05:00Z' }),
      order({ id: 'c', slotId: 's1', createdUtc: '2026-12-24T22:01:00Z' }),
    ]);
    expect(groups.map((g) => g.slotId)).toEqual(['s1', 's2']);
    expect(groups[0]?.orders.map((o) => o.id)).toEqual(['c', 'b']);
  });
});

describe('upsertOrder', () => {
  it('adds a new order and replaces an existing one with a newer version', () => {
    const list = upsertOrder([], order({}));
    expect(list).toHaveLength(1);
    const updated = upsertOrder(list, order({ status: 'Accepted', version: 2 }));
    expect(updated[0]?.status).toBe('Accepted');
  });

  it('never lets an older version overwrite a newer one (a late event)', () => {
    const list = [order({ status: 'Ready', version: 3 })];
    expect(upsertOrder(list, order({ status: 'Accepted', version: 2 }))[0]?.status).toBe('Ready');
  });
});
