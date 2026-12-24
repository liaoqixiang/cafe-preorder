/**
 * One Idempotency-Key per "place order" intent.
 *
 * The same body (a retry, a double tap, a retry after a dropped connection) gets the same key, so the server
 * replays the first response instead of creating a second order. A different body (the customer picked another
 * slot after slot_full) is a new intent and gets a new key, because reusing a key with a different body is
 * rejected with idempotency_key_reused.
 */
export class OrderIntent {
  private body: string | undefined;
  private key: string | undefined;
  private readonly newKey: () => string;

  constructor(newKey: () => string = () => crypto.randomUUID()) {
    this.newKey = newKey;
  }

  keyFor(body: unknown): string {
    const serialised = canonicalJson(body);
    if (this.key === undefined || this.body !== serialised) {
      this.key = this.newKey();
      this.body = serialised;
    }
    return this.key;
  }

  /** After an order is placed, or the attempt is abandoned, the next attempt is a new intent. */
  reset(): void {
    this.key = undefined;
    this.body = undefined;
  }
}

/** JSON with object keys sorted, so property order does not make two equal bodies look different. */
export function canonicalJson(value: unknown): string {
  return JSON.stringify(value, (_k, v: unknown) => {
    if (v !== null && typeof v === 'object' && !Array.isArray(v)) {
      const sorted: Record<string, unknown> = {};
      for (const k of Object.keys(v).sort()) sorted[k] = (v as Record<string, unknown>)[k];
      return sorted;
    }
    return v;
  });
}
