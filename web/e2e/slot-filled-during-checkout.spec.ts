import { expect, test } from '@playwright/test';
import { SHOP, chooseSlot, getSlots, goToConfirm, openSlots, placeOrderViaApi, publicApi, staffApi, staffOrdersNamed, uniqueName } from './helpers.ts';

// AC-20: a full slot is shown as unavailable. If the chosen slot fills while the customer is confirming, they are
// told so and can pick another slot without losing the cart.
test('AC-20 slot fills during checkout: customer is told, picks another slot, keeps the cart', async ({ page }) => {
  const api = await publicApi();
  const [first, second] = await openSlots(api);
  if (!first || !second) throw new Error('Need two open slots');
  const firstName = uniqueName('Full');

  const orderPosts: Array<{ key: string | undefined; slotId: string }> = [];
  page.on('request', (req) => {
    if (req.method() === 'POST' && new URL(req.url()).pathname === `/api/shops/${SHOP}/orders`) {
      orderPosts.push({ key: req.headers()['idempotency-key'], slotId: (req.postDataJSON() as { slotId: string }).slotId });
    }
  });

  await goToConfirm(page, { slotId: first.id, firstName });

  // Someone else takes the last places in that slot while this customer is on the Confirm step.
  for (let i = 0; i < first.capacity + 1; i++) {
    const res = await placeOrderViaApi(api, first.id, uniqueName('Other'));
    if (res.status() === 409) break;
    expect(res.status()).toBe(201);
  }
  const filled = (await getSlots(api)).find((s) => s.id === first.id);
  expect(filled?.remaining).toBe(0);

  await page.getByRole('button', { name: 'Place order' }).click();

  // Told what happened, sent back to choose a time, and the full slot is shown unavailable.
  await expect(page.getByRole('alert')).toContainText('that pick-up time just filled up');
  await expect(page.getByRole('heading', { level: 2, name: 'Pick-up time' })).toBeVisible();
  const fullRadio = page.locator(`#slot-${first.id}`);
  await expect(fullRadio).toBeDisabled();
  await expect(fullRadio).not.toBeChecked();
  await expect(page.locator(`label[for="slot-${first.id}"]`)).toContainText('Full');
  await expect(page.getByRole('button', { name: 'Continue' })).toBeDisabled();

  // Another slot; details and cart are still there.
  await chooseSlot(page, second.id);
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.getByLabel('First name')).toHaveValue(firstName);
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Confirm' })).toBeVisible();
  await expect(page.getByText('2 × Flat white')).toBeVisible();
  await expect(page.getByText('1 × Muffin')).toBeVisible();
  await expect(page.getByText('$15.50')).toBeVisible();

  await page.getByRole('button', { name: 'Place order' }).click();
  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-Z2-9]{6}$`));
  await expect(page.getByTestId('order-status')).toHaveText('Placed');

  // The new attempt had a different body (another slot), so it used a new Idempotency-Key.
  expect(orderPosts).toHaveLength(2);
  expect(orderPosts[0]?.slotId).toBe(first.id);
  expect(orderPosts[1]?.slotId).toBe(second.id);
  expect(orderPosts[0]?.key).toBeTruthy();
  expect(orderPosts[1]?.key).not.toBe(orderPosts[0]?.key);

  const staff = await staffApi();
  const mine = await staffOrdersNamed(staff, firstName);
  expect(mine).toHaveLength(1);
  expect(mine[0]?.slotId).toBe(second.id);
});

test('AC-20 a slot that is already full is shown unavailable and cannot be chosen', async ({ page }) => {
  const api = await publicApi();
  const [slot] = await openSlots(api);
  if (!slot) throw new Error('Need an open slot');
  for (let i = 0; i < slot.capacity + 1; i++) {
    const res = await placeOrderViaApi(api, slot.id, uniqueName('Fill'));
    if (res.status() === 409) break;
  }

  await page.goto(`/s/${SHOP}`);
  await page.getByRole('button', { name: 'One more Muffin' }).click();
  await page.getByRole('button', { name: /^Review order/ }).click();
  await page.getByRole('button', { name: 'Choose pick-up time' }).click();
  const radio = page.locator(`#slot-${slot.id}`);
  await expect(radio).toBeDisabled();
  await expect(page.locator(`label[for="slot-${slot.id}"]`)).toContainText('Full');
  await page.locator(`label[for="slot-${slot.id}"]`).click({ force: true });
  await expect(radio).not.toBeChecked();
});
