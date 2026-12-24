const nzd = new Intl.NumberFormat('en-NZ', { style: 'currency', currency: 'NZD' });

/** Formats integer cents for display only. Arithmetic stays in integer cents. */
export function formatCents(cents: number): string {
  if (!Number.isInteger(cents)) throw new RangeError(`Money must be integer cents, got ${cents}`);
  return nzd.format(cents / 100);
}

/** Sums quantity x unit price in integer cents. */
export function lineTotalCents(lines: ReadonlyArray<{ quantity: number; priceCents: number }>): number {
  return lines.reduce((sum, l) => sum + l.quantity * l.priceCents, 0);
}
