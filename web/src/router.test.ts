import { describe, expect, it } from 'vitest';
import { matchRoute } from './router.tsx';

describe('matchRoute', () => {
  it('matches the app routes', () => {
    expect(matchRoute('/')).toEqual({ name: 'home' });
    expect(matchRoute('/staff/')).toEqual({ name: 'staff' });
    expect(matchRoute('/s/demo')).toEqual({ name: 'shop', slug: 'demo' });
    expect(matchRoute('/s/demo/orders/ABC234')).toEqual({ name: 'order', slug: 'demo', code: 'ABC234' });
    expect(matchRoute('/nope/here')).toEqual({ name: 'not-found' });
  });
});
