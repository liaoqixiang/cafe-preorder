import type { MenuItem, OrderLineRequest } from '../api/types.ts';

/** Cart: menu item id to quantity. Quantities from 1 to 20, as the API accepts. */
export type Cart = Readonly<Record<string, number>>;

export const MAX_QUANTITY = 20;

export function setQuantity(cart: Cart, itemId: string, quantity: number): Cart {
  const next: Record<string, number> = { ...cart };
  const q = Math.max(0, Math.min(MAX_QUANTITY, Math.trunc(quantity)));
  if (q === 0) delete next[itemId];
  else next[itemId] = q;
  return next;
}

export function cartLines(cart: Cart, items: readonly MenuItem[]): Array<MenuItem & { quantity: number }> {
  return items.flatMap((item) => {
    const quantity = cart[item.id];
    return quantity ? [{ ...item, quantity }] : [];
  });
}

export function cartCount(cart: Cart): number {
  return Object.values(cart).reduce((n, q) => n + q, 0);
}

/** Lines for the request, in menu order so the same cart always produces the same body. */
export function toOrderLines(cart: Cart, items: readonly MenuItem[]): OrderLineRequest[] {
  return cartLines(cart, items).map((l) => ({ menuItemId: l.id, quantity: l.quantity }));
}

/** Drops items that are no longer on the menu (or were reported unavailable). */
export function pruneCart(cart: Cart, items: readonly MenuItem[], unavailable: readonly string[] = []): Cart {
  const onMenu = new Set(items.map((i) => i.id));
  const next: Record<string, number> = {};
  for (const [id, q] of Object.entries(cart)) if (onMenu.has(id) && !unavailable.includes(id)) next[id] = q;
  return next;
}
