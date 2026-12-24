import { describe, expect, it } from 'vitest';
import { cartCount, pruneCart, setQuantity, toOrderLines } from './cart.ts';

const items = [
  { id: 'fw', name: 'Flat white', priceCents: 550 },
  { id: 'mu', name: 'Muffin', priceCents: 450 },
];

describe('cart', () => {
  it('clamps quantities to 0..20 and removes zero lines', () => {
    let cart = setQuantity({}, 'fw', 25);
    expect(cart.fw).toBe(20);
    cart = setQuantity(cart, 'fw', 0);
    expect(cart).toEqual({});
  });

  it('builds request lines in menu order whatever order items were added', () => {
    const cart = setQuantity(setQuantity({}, 'mu', 1), 'fw', 2);
    expect(toOrderLines(cart, items)).toEqual([
      { menuItemId: 'fw', quantity: 2 },
      { menuItemId: 'mu', quantity: 1 },
    ]);
    expect(cartCount(cart)).toBe(3);
  });

  it('drops items that are off the menu or reported unavailable', () => {
    const cart = { fw: 1, mu: 2, gone: 1 };
    expect(pruneCart(cart, items, ['mu'])).toEqual({ fw: 1 });
  });
});
