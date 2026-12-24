import { expect, request as playwrightRequest, type APIRequestContext, type Locator, type Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { randomUUID } from 'node:crypto';

/** The seeded e2e shop: open 00:00-23:55, 5-minute slots, capacity 2. */
export const SHOP = 'e2e';
export const STAFF_EMAIL = 'staff@e2e.test';
export const TIME_ZONE = 'Pacific/Auckland';

export const baseURL = () => process.env.E2E_BASE_URL ?? 'http://localhost:8080';

export function staffPassword(): string {
  const value = process.env.SEED_STAFF_PASSWORD;
  if (!value) throw new Error('SEED_STAFF_PASSWORD is not set. Add it to the repo-root .env or the environment.');
  return value;
}

/** A first name nobody else will use, letters only so it passes validation. */
export function uniqueName(prefix: string): string {
  const letters = 'abcdefghijkmnpqrstuvwxyz';
  let tail = '';
  for (let i = 0; i < 8; i++) tail += letters[Math.floor(Math.random() * letters.length)];
  return `${prefix}${tail}`;
}

export interface ApiSlot {
  id: string;
  startUtc: string;
  capacity: number;
  remaining: number;
}

export interface ApiStaffOrder {
  id: string;
  code: string;
  status: string;
  version: number;
  customerFirstName: string;
  slotId: string;
  slotStartUtc: string;
}

export async function publicApi(): Promise<APIRequestContext> {
  return playwrightRequest.newContext({ baseURL: baseURL() });
}

export async function getSlots(api: APIRequestContext): Promise<ApiSlot[]> {
  const res = await api.get(`/api/shops/${SHOP}/slots`);
  expect(res.status()).toBe(200);
  return ((await res.json()) as { slots: ApiSlot[] }).slots;
}

/**
 * Open slots far enough ahead that the 10-minute lead time cannot close them while the test runs.
 * Slots fill up across runs, so never assume a particular one.
 */
export async function openSlots(api: APIRequestContext, minRemaining = 1): Promise<ApiSlot[]> {
  const earliest = Date.now() + 16 * 60_000;
  const open = (await getSlots(api)).filter((s) => s.remaining >= minRemaining && Date.parse(s.startUtc) >= earliest);
  if (open.length === 0) throw new Error('No open slot in the e2e shop far enough ahead. Is it nearly midnight in Auckland?');
  return open;
}

export async function getMenu(api: APIRequestContext) {
  const res = await api.get(`/api/shops/${SHOP}/menu`);
  expect(res.status()).toBe(200);
  return (await res.json()) as { items: Array<{ id: string; name: string; priceCents: number }> };
}

/** Places an order straight through the API (not the UI), with its own Idempotency-Key. */
export async function placeOrderViaApi(api: APIRequestContext, slotId: string, firstName: string) {
  const menu = await getMenu(api);
  const item = menu.items.find((i) => i.name === 'Flat white') ?? menu.items[0];
  if (!item) throw new Error('The e2e shop has no menu items');
  return api.post(`/api/shops/${SHOP}/orders`, {
    headers: { 'Idempotency-Key': randomUUID() },
    data: { slotId, customerFirstName: firstName, customerPhone: '021 555 0101', lines: [{ menuItemId: item.id, quantity: 1 }] },
  });
}

export async function staffApi(): Promise<APIRequestContext> {
  const ctx = await playwrightRequest.newContext({ baseURL: baseURL() });
  const res = await ctx.post('/api/auth/login', { data: { shopSlug: SHOP, email: STAFF_EMAIL, password: staffPassword() } });
  expect(res.status(), 'staff sign-in through the API').toBe(200);
  return ctx;
}

export async function staffOrdersNamed(staff: APIRequestContext, firstName: string): Promise<ApiStaffOrder[]> {
  const res = await staff.get('/api/staff/orders');
  expect(res.status()).toBe(200);
  return ((await res.json()) as ApiStaffOrder[]).filter((o) => o.customerFirstName === firstName);
}

export async function changeStatusViaApi(staff: APIRequestContext, order: ApiStaffOrder, status: string) {
  const res = await staff.post(`/api/staff/orders/${order.id}/status`, { data: { status, version: order.version } });
  expect(res.status(), `change ${order.code} to ${status}`).toBe(200);
  return (await res.json()) as ApiStaffOrder;
}

export function shopTime(utcIso: string): string {
  return new Intl.DateTimeFormat('en-NZ', { timeZone: TIME_ZONE, hour: 'numeric', minute: '2-digit' }).format(new Date(utcIso));
}

/** Clicks through the customer flow up to the Confirm step, using the given slot. */
export async function goToConfirm(page: Page, opts: { slotId: string; firstName: string; phone?: string }) {
  await page.goto(`/s/${SHOP}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Test Kitchen' })).toBeVisible();
  await page.getByRole('button', { name: 'One more Flat white' }).click();
  await page.getByRole('button', { name: 'One more Flat white' }).click();
  await page.getByRole('button', { name: 'One more Muffin' }).click();
  await page.getByRole('button', { name: /^Review order/ }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Your order' })).toBeVisible();
  await page.getByRole('button', { name: 'Choose pick-up time' }).click();
  await chooseSlot(page, opts.slotId);
  await page.getByRole('button', { name: 'Continue' }).click();
  await page.getByLabel('First name').fill(opts.firstName);
  await page.getByLabel('Mobile number').fill(opts.phone ?? '021 123 4567');
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Confirm' })).toBeVisible();
}

export async function chooseSlot(page: Page, slotId: string) {
  await expect(page.getByRole('heading', { level: 2, name: 'Pick-up time' })).toBeVisible();
  const label = page.locator(`label[for="slot-${slotId}"]`);
  await label.scrollIntoViewIfNeeded();
  await label.click();
  await expect(page.locator(`#slot-${slotId}`)).toBeChecked();
}

/** Presses Tab (only the keyboard) until the target has focus. */
export async function tabTo(page: Page, target: Locator, maxPresses = 60) {
  for (let i = 0; i < maxPresses; i++) {
    if (await target.evaluate((el) => el === document.activeElement).catch(() => false)) return;
    await page.keyboard.press('Tab');
  }
  throw new Error(`Could not reach ${target.toString()} with Tab in ${maxPresses} presses`);
}

/** Runs axe and fails on any serious or critical violation. */
export async function expectNoSeriousA11yViolations(page: Page, step: string) {
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  const bad = results.violations
    .filter((v) => v.impact === 'serious' || v.impact === 'critical')
    .map((v) => `${v.impact}: ${v.id} (${v.help}) at ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`);
  expect(bad, `axe on "${step}"`).toEqual([]);
}
