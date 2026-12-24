import { expect, test, type Page } from '@playwright/test';
import {
  STAFF_EMAIL,
  SHOP,
  changeStatusViaApi,
  openSlots,
  placeOrderViaApi,
  publicApi,
  shopTime,
  staffApi,
  staffOrdersNamed,
  staffPassword,
  uniqueName,
} from './helpers.ts';

// AC-23: the staff board lists today's orders grouped by slot, updates live, changes status with one tap, and
// shows a clear message and the fresh order when an update was stale.

const RS = '\u001e'; // SignalR JSON record separator

async function signIn(page: Page) {
  await page.goto('/staff');
  await expect(page.getByRole('heading', { name: 'Staff sign-in' })).toBeVisible();
  await page.getByLabel('Shop').fill(SHOP);
  await page.getByLabel('Email').fill(STAFF_EMAIL);
  await page.getByLabel('Password').fill(staffPassword());
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { level: 1, name: "Today's orders" })).toBeVisible();
  await expect(page.getByTestId('live-status')).toHaveText('Live');
}

test('AC-23 staff board: live orders by slot, one-tap status, stale update shows the fresh order', async ({ page }) => {
  // Sit between the board and the real hub so one event can be held back later. Everything else passes through.
  let holdOrderChanged = false;
  let heldEvents = 0;
  await page.routeWebSocket(/\/hubs\/board/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((m) => server.send(m));
    server.onMessage((m) => {
      if (typeof m !== 'string') return ws.send(m);
      const records = m.split(RS).filter((r) => r !== '');
      const keep = records.filter((r) => {
        const drop = holdOrderChanged && r.includes('"target":"orderChanged"');
        if (drop) heldEvents++;
        return !drop;
      });
      if (keep.length > 0) ws.send(keep.map((r) => r + RS).join(''));
    });
  });

  // Not signed in: /api/auth/me is 401, so the sign-in form shows.
  await signIn(page);
  await page.evaluate(() => {
    (window as unknown as { boardMarker: string }).boardMarker = 'no reload';
  });

  const api = await publicApi();
  const staff = await staffApi();
  const [slot] = await openSlots(api, 2);
  if (!slot) throw new Error('Need a slot with two places');

  // An order placed elsewhere appears without a reload, under its slot's time (shop time zone).
  const name = uniqueName('Live');
  expect((await placeOrderViaApi(api, slot.id, name)).status()).toBe(201);
  const card = page.getByRole('article', { name: new RegExp(name) });
  await expect(card).toBeVisible({ timeout: 5_000 });
  const group = page.getByRole('region', { name: new RegExp(`^${shopTime(slot.startUtc)}`) });
  await expect(group.getByRole('article', { name: new RegExp(name) })).toBeVisible();
  await expect(card.getByTestId('staff-order-status')).toHaveText('New');

  // One tap per step: Placed -> Accepted -> Ready -> Collected.
  await card.getByRole('button', { name: /^Accept/ }).click();
  await expect(card.getByTestId('staff-order-status')).toHaveText('Accepted');
  await card.getByRole('button', { name: /^Ready/ }).click();
  await expect(card.getByTestId('staff-order-status')).toHaveText('Ready');
  await card.getByRole('button', { name: /^Collected/ }).click();
  await expect(card.getByTestId('staff-order-status')).toHaveText('Collected');
  await expect(card.getByRole('button')).toHaveCount(0);
  const [collected] = await staffOrdersNamed(staff, name);
  expect(collected?.status).toBe('Collected');

  // Stale: another tablet accepts the order while this board misses the event, then this board taps Accept.
  const staleName = uniqueName('Stale');
  expect((await placeOrderViaApi(api, slot.id, staleName)).status()).toBe(201);
  const staleCard = page.getByRole('article', { name: new RegExp(staleName) });
  await expect(staleCard.getByTestId('staff-order-status')).toHaveText('New');

  holdOrderChanged = true;
  const [seen] = await staffOrdersNamed(staff, staleName);
  await changeStatusViaApi(staff, seen!, 'Accepted');
  await expect.poll(() => heldEvents, { message: 'the orderChanged event was held back' }).toBeGreaterThan(0);
  await expect(staleCard.getByTestId('staff-order-status')).toHaveText('New');

  await staleCard.getByRole('button', { name: /^Accept/ }).click();
  await expect(staleCard.getByRole('alert')).toContainText('Someone else changed order');
  await expect(staleCard.getByRole('alert')).toContainText('It is now Accepted');
  await expect(staleCard.getByTestId('staff-order-status')).toHaveText('Accepted');
  await expect(staleCard.getByRole('button', { name: /^Ready/ })).toBeVisible();
  await expect(staleCard.getByRole('button', { name: /^Accept/ })).toHaveCount(0);
  holdOrderChanged = false;

  // The server was not changed by the stale tap.
  const [after] = await staffOrdersNamed(staff, staleName);
  expect(after?.status).toBe('Accepted');
  expect(after?.version).toBe(seen!.version + 1);

  // All of that happened without a page reload.
  expect(await page.evaluate(() => (window as unknown as { boardMarker?: string }).boardMarker)).toBe('no reload');

  // Sign out clears the cookie session.
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { name: 'Staff sign-in' })).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Password')).toBeVisible();
  expect(await page.evaluate(() => Object.keys(window.localStorage))).toEqual([]);
});
