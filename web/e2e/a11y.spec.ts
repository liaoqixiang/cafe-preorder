import { expect, test } from '@playwright/test';
import { SHOP, expectNoSeriousA11yViolations, getSlots, openSlots, placeOrderViaApi, publicApi, tabTo, uniqueName } from './helpers.ts';

// AC-22: the customer flow can be completed with the keyboard alone and has no serious or critical axe violations.
test('AC-22 customer flow with the keyboard only, no serious or critical axe violations', async ({ page }) => {
  const api = await publicApi();
  const open = await openSlots(api);
  const target = open[0]!;
  // Make sure at least one Full slot is on screen so its styling is checked too.
  const toFill = open[1];
  if (toFill) {
    for (let i = 0; i < toFill.capacity + 1; i++) {
      if ((await placeOrderViaApi(api, toFill.id, uniqueName('Axe'))).status() === 409) break;
    }
  }
  expect((await getSlots(api)).some((s) => s.remaining === 0)).toBe(true);
  const firstName = uniqueName('Keys');

  // Menu
  await page.goto(`/s/${SHOP}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Test Kitchen' })).toBeVisible();
  await expectNoSeriousA11yViolations(page, 'menu');
  const more = page.getByRole('button', { name: 'One more Flat white' });
  await tabTo(page, more);
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await expect(page.locator('output', { hasText: '2' })).toHaveCount(1);
  await tabTo(page, page.getByRole('button', { name: /^Review order/ }));
  await page.keyboard.press('Enter');

  // Cart: focus moves to the step heading.
  const cartHeading = page.getByRole('heading', { level: 2, name: 'Your order' });
  await expect(cartHeading).toBeFocused();
  await expectNoSeriousA11yViolations(page, 'cart');
  await tabTo(page, page.getByRole('button', { name: 'Choose pick-up time' }));
  await page.keyboard.press('Space');

  // Slot: Tab into the radio group, then arrow keys to the wanted time (disabled Full slots are skipped).
  await expect(page.getByRole('heading', { level: 2, name: 'Pick-up time' })).toBeFocused();
  const targetRadio = page.locator(`#slot-${target.id}`);
  await expect(targetRadio).toBeEnabled();
  await expectNoSeriousA11yViolations(page, 'pick-up time');
  await tabTo(page, page.locator('input[name="slot"]:enabled').first());
  for (let i = 0; i < 400 && !(await targetRadio.isChecked()); i++) {
    const onTarget = await targetRadio.evaluate((el) => el === document.activeElement);
    await page.keyboard.press(onTarget ? 'Space' : 'ArrowDown');
  }
  await expect(targetRadio).toBeChecked();
  await tabTo(page, page.getByRole('button', { name: 'Continue' }));
  await page.keyboard.press('Enter');

  // Details: submit empty first so the error state is checked as well.
  await expect(page.getByRole('heading', { level: 2, name: 'Your details' })).toBeFocused();
  await expectNoSeriousA11yViolations(page, 'details');
  await tabTo(page, page.getByRole('button', { name: 'Continue' }));
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('First name')).toBeFocused();
  await expect(page.getByText('Enter your first name')).toBeVisible();
  await expectNoSeriousA11yViolations(page, 'details with errors');
  await page.keyboard.type(firstName);
  await page.keyboard.press('Tab');
  await expect(page.getByLabel('Mobile number')).toBeFocused();
  await page.keyboard.type('021 123 4567');
  await page.keyboard.press('Enter');

  // Confirm
  await expect(page.getByRole('heading', { level: 2, name: 'Confirm' })).toBeFocused();
  await expectNoSeriousA11yViolations(page, 'confirm');
  await tabTo(page, page.getByRole('button', { name: 'Place order' }));
  await page.keyboard.press('Enter');

  // Status page
  await expect(page).toHaveURL(new RegExp(`/s/${SHOP}/orders/[A-Z2-9]{6}$`));
  await expect(page.getByTestId('order-status')).toHaveText('Placed');
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  await expectNoSeriousA11yViolations(page, 'status');
});
