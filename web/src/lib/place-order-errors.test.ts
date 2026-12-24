import { describe, expect, it } from 'vitest';
import { ApiError, parseProblem, parseRetryAfter } from '../api/problem.ts';
import { placeOrderOutcome } from './place-order-errors.ts';

const http = (status: number, body: unknown, retryAfter?: number) =>
  new ApiError('http', parseProblem(status, body), retryAfter);

describe('parseProblem', () => {
  it('reads code, title and correlation id', () => {
    const p = parseProblem(409, { code: 'slot_full', title: 'Full', status: 409, correlationId: 'abc' });
    expect(p).toMatchObject({ code: 'slot_full', title: 'Full', status: 409, correlationId: 'abc' });
  });

  it('marks unknown or missing codes, and survives a non-JSON body', () => {
    expect(parseProblem(500, { code: 'made_up' }).code).toBe('unknown');
    expect(parseProblem(502, undefined)).toMatchObject({ code: 'unknown', status: 502 });
  });

  it('keeps the current order from a stale_version body', () => {
    const order = { id: 'o1', code: 'ABC234', status: 'Accepted', version: 2, slotStartUtc: '2026-12-24T22:30:00Z' };
    expect(parseProblem(409, { code: 'stale_version', order }).order).toEqual(order);
  });

  it('reads validation errors', () => {
    const p = parseProblem(422, { code: 'validation_failed', errors: { customerPhone: ['Bad phone'] } });
    expect(p.errors).toEqual({ customerPhone: ['Bad phone'] });
  });
});

describe('parseRetryAfter', () => {
  it('reads seconds', () => {
    expect(parseRetryAfter('30')).toBe(30);
    expect(parseRetryAfter(null)).toBeUndefined();
    expect(parseRetryAfter('soon')).toBeUndefined();
  });
});

describe('placeOrderOutcome', () => {
  it('sends the customer back to choose a slot on slot_full and slot_closed', () => {
    expect(placeOrderOutcome(http(409, { code: 'slot_full', title: 'x' })).action).toBe('choose-slot');
    expect(placeOrderOutcome(http(409, { code: 'slot_closed', title: 'x' })).action).toBe('choose-slot');
  });

  it('branches on the code, not the message text', () => {
    const a = placeOrderOutcome(http(409, { code: 'slot_full', title: 'Anything at all' }));
    const b = placeOrderOutcome(http(409, { code: 'slot_full', title: 'Something else' }));
    expect(a).toEqual(b);
  });

  it('offers a retry with the same key after a dropped connection', () => {
    const e = new ApiError('network', { code: 'unknown', status: 0, title: 'offline' });
    expect(placeOrderOutcome(e).action).toBe('retry-same');
  });

  it('returns unavailable item ids so the cart can drop them', () => {
    const outcome = placeOrderOutcome(http(409, { code: 'item_unavailable', items: ['m9'] }));
    expect(outcome).toMatchObject({ action: 'review-cart', unavailableItemIds: ['m9'] });
  });

  it('maps validation errors to fields', () => {
    const outcome = placeOrderOutcome(http(422, { code: 'validation_failed', errors: { customerPhone: ['Enter a phone'] } }));
    expect(outcome).toMatchObject({ action: 'fix-details', fieldErrors: { customerPhone: 'Enter a phone' } });
  });

  it('includes Retry-After in the rate limit message', () => {
    const outcome = placeOrderOutcome(http(429, { code: 'rate_limited' }, 42));
    expect(outcome.action).toBe('retry-same');
    expect(outcome.message).toContain('42 seconds');
  });

  it('retries the same key while the first attempt with it is still in flight', () => {
    expect(placeOrderOutcome(http(409, { code: 'idempotency_key_reused' })).action).toBe('retry-same');
  });
});
