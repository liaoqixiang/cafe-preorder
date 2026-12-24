import { expect, test, type Page } from '@playwright/test';
import { SHOP, goToConfirm, openSlots, publicApi, staffApi, staffOrdersNamed, uniqueName } from './helpers.ts';

// AC-21: a double tap on "Place order", or a retry after a dropped connection, creates one order.

const ORDERS_PATH = `/api/shops/${SHOP}/orders`;

function recordOrderPosts(page: Page) {
  const keys: Array<string | undefined> = [];
  page.on('request', (req) => {
    if (req.method() === 'POST' && new URL(req.url()).pathname === ORDERS_PATH) keys.push(req.headers()['idempotency-key']);
  });
  return keys;
}

async function expectExactlyOneOrder(firstName: string) {
  const staff = await staffApi();
  // Give any stray second request time to land before counting.
  await new Promise((r) => setTimeout(r, 500));
  expect(await staffOrdersNamed(staff, firstName)).toHaveLength(1);
}

test('AC-21 double tap on Place order creates one order', async ({ page }) => {
  const slot = (await openSlots(await publicApi()))[0]!;
  const firstName = uniqueName('Dbl');
  const keys = recordOrderPosts(page);
  await goToConfirm(page, { slotId: slot.id, firstName });

  await page.getByRole('button', { name: 'Place order' }).dblclick();

  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-Z2-9]{6}$`));
  // Whatever reached the network carried one key.
  expect(keys.length).toBeGreaterThanOrEqual(1);
  expect(new Set(keys).size).toBe(1);
  await expectExactlyOneOrder(firstName);
});

test('AC-21 retry after the response was lost reuses the key and creates one order', async ({ page }) => {
  const slot = (await openSlots(await publicApi()))[0]!;
  const firstName = uniqueName('Lost');
  const keys = recordOrderPosts(page);
  const replayed: string[] = [];
  page.on('response', (res) => {
    if (res.request().method() === 'POST' && new URL(res.url()).pathname === ORDERS_PATH) {
      replayed.push(res.headers()['idempotent-replayed'] ?? 'false');
    }
  });

  // Once: let the request reach the real API (the order is created), then drop the connection before the
  // browser sees the response. That is the worst case: the customer cannot tell whether it worked.
  let dropped = false;
  await page.route(`**${ORDERS_PATH}`, async (route) => {
    if (!dropped && route.request().method() === 'POST') {
      dropped = true;
      await route.fetch();
      await route.abort('connectionreset');
      return;
    }
    await route.continue();
  });

  await goToConfirm(page, { slotId: slot.id, firstName });
  await page.getByRole('button', { name: 'Place order' }).click();

  await expect(page.getByRole('alert')).toContainText("We couldn't reach the cafe");
  const tryAgain = page.getByRole('button', { name: 'Try again' });
  await expect(tryAgain).toBeEnabled();
  await tryAgain.click();

  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-Z2-9]{6}$`));
  expect(keys).toHaveLength(2);
  expect(keys[1]).toBe(keys[0]);
  // The server recognised the retry and replayed the first response.
  expect(replayed).toEqual(['true']);
  await expectExactlyOneOrder(firstName);
});

test('AC-21 retry after the request was aborted reuses the key and creates one order', async ({ page }) => {
  const slot = (await openSlots(await publicApi()))[0]!;
  const firstName = uniqueName('Abrt');
  const keys = recordOrderPosts(page);

  let aborted = false;
  await page.route(`**${ORDERS_PATH}`, async (route) => {
    if (!aborted && route.request().method() === 'POST') {
      aborted = true;
      await route.abort('internetdisconnected');
      return;
    }
    await route.continue();
  });

  await goToConfirm(page, { slotId: slot.id, firstName });
  await page.getByRole('button', { name: 'Place order' }).click();
  await expect(page.getByRole('alert')).toContainText("We couldn't reach the cafe");
  await page.getByRole('button', { name: 'Try again' }).click();

  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-Z2-9]{6}$`));
  expect(keys).toHaveLength(2);
  expect(keys[1]).toBe(keys[0]);
  await expectExactlyOneOrder(firstName);
});
