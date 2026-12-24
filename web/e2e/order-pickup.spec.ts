import { expect, test } from '@playwright/test';
import {
  SHOP,
  changeStatusViaApi,
  chooseSlot,
  openSlots,
  publicApi,
  shopTime,
  staffApi,
  staffOrdersNamed,
  uniqueName,
} from './helpers.ts';

// AC-19: a customer can go from menu to cart to slot to confirmation to the status page on a 360 px wide screen.
test('AC-19 customer orders from menu to status page at 360 px', async ({ page }) => {
  expect(page.viewportSize()?.width).toBe(360);
  const api = await publicApi();
  const slot = (await openSlots(api))[0]!;
  const firstName = uniqueName('Pick');

  const noSideScroll = async () =>
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);

  // Menu
  await page.goto(`/s/${SHOP}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Test Kitchen' })).toBeVisible();
  await expect(page.getByText('Flat white')).toBeVisible();
  await expect(page.getByText('$5.50')).toBeVisible();
  await expect(page.getByText('Sold-out special')).toHaveCount(0);
  await noSideScroll();
  await page.getByRole('button', { name: 'One more Flat white' }).click();
  await page.getByRole('button', { name: 'One more Flat white' }).click();
  await page.getByRole('button', { name: 'One more Muffin' }).click();
  await page.getByRole('button', { name: 'Review order (3 items, $15.50)' }).click();

  // Cart
  await expect(page.getByRole('heading', { level: 2, name: 'Your order' })).toBeVisible();
  await expect(page.getByText('2 × Flat white')).toBeVisible();
  await expect(page.getByText('1 × Muffin')).toBeVisible();
  await expect(page.getByText('$15.50')).toBeVisible();
  await noSideScroll();
  await page.getByRole('button', { name: 'Choose pick-up time' }).click();

  // Slot
  await chooseSlot(page, slot.id);
  await expect(page.locator(`label[for="slot-${slot.id}"]`)).toContainText(shopTime(slot.startUtc));
  await noSideScroll();
  await page.getByRole('button', { name: 'Continue' }).click();

  // Details
  await expect(page.getByRole('heading', { level: 2, name: 'Your details' })).toBeVisible();
  await page.getByLabel('First name').fill(firstName);
  await page.getByLabel('Mobile number').fill('021 123 4567');
  await noSideScroll();
  await page.getByRole('button', { name: 'Continue' }).click();

  // Confirm
  await expect(page.getByRole('heading', { level: 2, name: 'Confirm' })).toBeVisible();
  await expect(page.getByText(shopTime(slot.startUtc))).toBeVisible();
  await expect(page.getByText(firstName)).toBeVisible();
  await expect(page.getByText('$15.50')).toBeVisible();
  await noSideScroll();
  await page.getByRole('button', { name: 'Place order' }).click();

  // Status page
  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-HJKMNP-Z2-9]{6}$`));
  const code = page.url().split('/').pop()!;
  await expect(page.getByTestId('order-code')).toHaveText(code);
  await expect(page.getByTestId('order-status')).toHaveText('Placed');
  await expect(page.getByText(shopTime(slot.startUtc))).toBeVisible();
  await noSideScroll();

  // The page polls: a change made by staff shows up, and is announced, without a reload.
  const staff = await staffApi();
  const [order] = await staffOrdersNamed(staff, firstName);
  expect(order?.code).toBe(code);
  await changeStatusViaApi(staff, order!, 'Accepted');
  await expect(page.getByTestId('order-status')).toHaveText('Being made', { timeout: 12_000 });
  await expect(page.getByTestId('status-announcer')).toContainText('accepted your order');
});
