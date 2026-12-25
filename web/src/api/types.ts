// Response and request shapes from specs/api-contract.md, "Payloads". Money is integer cents; times are UTC ISO-8601.

export type OrderStatus = 'Placed' | 'Accepted' | 'Ready' | 'Collected' | 'Cancelled';

export interface Shop {
  slug: string;
  name: string;
  timeZone: string;
}

export interface MenuItem {
  id: string;
  name: string;
  priceCents: number;
}

export interface Menu {
  shop: Shop;
  items: MenuItem[];
}

export interface Slot {
  id: string;
  startUtc: string;
  capacity: number;
  remaining: number;
}

export interface Slots {
  shop: Shop;
  date: string;
  slots: Slot[];
}

export interface OrderLineRequest {
  menuItemId: string;
  quantity: number;
}

export interface PlaceOrderRequest {
  slotId: string;
  customerFirstName: string;
  customerPhone: string;
  lines: OrderLineRequest[];
}

export interface OrderLine {
  menuItemId: string;
  name: string;
  quantity: number;
  unitPriceCents: number;
}

export interface PlacedOrder {
  id: string;
  code: string;
  status: OrderStatus;
  slotStartUtc: string;
  totalCents: number;
  lines: OrderLine[];
}

export interface OrderStatusView {
  code: string;
  firstName: string;
  status: OrderStatus;
  slotStartUtc: string;
}

export interface StaffMe {
  displayName: string;
  email: string;
  shop: Shop;
}

export interface LoginRequest {
  shopSlug: string;
  email: string;
  password: string;
}

export interface StaffOrder {
  id: string;
  code: string;
  status: OrderStatus;
  version: number;
  slotId: string;
  slotStartUtc: string;
  customerFirstName: string;
  customerPhone: string;
  totalCents: number;
  lines: OrderLine[];
  createdUtc: string;
}

/** The machine-readable codes listed in the spec. Clients branch on these, never on message text. */
export const ERROR_CODES = [
  'slot_full',
  'slot_closed',
  'item_unavailable',
  'validation_failed',
  'idempotency_key_reused',
  'invalid_transition',
  'stale_version',
  'rate_limited',
  'not_found',
  'unauthorized',
  'invalid_credentials',
  'method_not_allowed',
  'internal_error',
] as const;

export type ErrorCode = (typeof ERROR_CODES)[number];
