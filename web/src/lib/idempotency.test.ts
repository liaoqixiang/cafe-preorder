import { describe, expect, it } from 'vitest';
import { OrderIntent, canonicalJson } from './idempotency.ts';

function counterKeys() {
  let n = 0;
  return () => `key-${++n}`.padEnd(12, '0');
}

const body = { slotId: 's1', customerFirstName: 'Ana', customerPhone: '021 123 4567', lines: [{ menuItemId: 'm1', quantity: 2 }] };

describe('OrderIntent', () => {
  it('reuses the same key for a retry or double tap with the same body', () => {
    const intent = new OrderIntent(counterKeys());
    const first = intent.keyFor(body);
    expect(intent.keyFor(body)).toBe(first);
    expect(intent.keyFor(structuredClone(body))).toBe(first);
  });

  it('treats a reordered but equal body as the same intent', () => {
    const intent = new OrderIntent(counterKeys());
    const first = intent.keyFor(body);
    const reordered = { lines: body.lines, customerPhone: body.customerPhone, customerFirstName: 'Ana', slotId: 's1' };
    expect(intent.keyFor(reordered)).toBe(first);
  });

  it('uses a new key when the body changes, for example another slot after slot_full', () => {
    const intent = new OrderIntent(counterKeys());
    const first = intent.keyFor(body);
    const second = intent.keyFor({ ...body, slotId: 's2' });
    expect(second).not.toBe(first);
    // Going back to the first body is a third attempt, not the first one again.
    expect(intent.keyFor(body)).not.toBe(first);
  });

  it('starts a new intent after reset', () => {
    const intent = new OrderIntent(counterKeys());
    const first = intent.keyFor(body);
    intent.reset();
    expect(intent.keyFor(body)).not.toBe(first);
  });

  it('defaults to random UUID keys the API accepts (8 to 100 characters)', () => {
    const a = new OrderIntent().keyFor(body);
    const b = new OrderIntent().keyFor(body);
    expect(a).toMatch(/^[0-9a-f-]{36}$/);
    expect(a).not.toBe(b);
  });
});

describe('canonicalJson', () => {
  it('sorts object keys but keeps array order', () => {
    expect(canonicalJson({ b: 1, a: [2, 1] })).toBe('{"a":[2,1],"b":1}');
  });
});
