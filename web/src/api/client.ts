import { ApiError, parseProblem, parseRetryAfter } from './problem.ts';
import type {
  LoginRequest,
  Menu,
  OrderStatus,
  OrderStatusView,
  PlaceOrderRequest,
  PlacedOrder,
  Slots,
  StaffMe,
  StaffOrder,
} from './types.ts';

export { ApiError } from './problem.ts';
export type { Problem } from './problem.ts';

interface RequestOptions {
  method?: 'GET' | 'POST';
  body?: unknown;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

/** The only place in the app that calls fetch. Same-origin: the staff cookie goes along automatically. */
async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json', ...options.headers };
  const init: RequestInit = { method: options.method ?? 'GET', headers, credentials: 'same-origin' };
  if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(options.body);
  }
  if (options.signal) init.signal = options.signal;

  let response: Response;
  try {
    response = await fetch(path, init);
  } catch {
    throw new ApiError('network', { code: 'unknown', status: 0, title: 'Could not reach the cafe.' });
  }

  if (response.status === 204) return undefined as T;

  let body: unknown = undefined;
  const text = await response.text().catch(() => '');
  if (text !== '') {
    try {
      body = JSON.parse(text);
    } catch {
      body = undefined;
    }
  }

  if (!response.ok) {
    throw new ApiError('http', parseProblem(response.status, body), parseRetryAfter(response.headers.get('Retry-After')));
  }
  return body as T;
}

const shopPath = (slug: string) => `/api/shops/${encodeURIComponent(slug)}`;

export const api = {
  getMenu: (slug: string, signal?: AbortSignal) =>
    request<Menu>(`${shopPath(slug)}/menu`, signal ? { signal } : {}),

  getSlots: (slug: string, signal?: AbortSignal) =>
    request<Slots>(`${shopPath(slug)}/slots`, signal ? { signal } : {}),

  /** The caller owns the key: one per "place order" intent, reused on retry (see lib/idempotency.ts). */
  placeOrder: (slug: string, body: PlaceOrderRequest, idempotencyKey: string) =>
    request<PlacedOrder>(`${shopPath(slug)}/orders`, {
      method: 'POST',
      body,
      headers: { 'Idempotency-Key': idempotencyKey },
    }),

  getOrderStatus: (slug: string, code: string, signal?: AbortSignal) =>
    request<OrderStatusView>(`${shopPath(slug)}/orders/${encodeURIComponent(code)}`, signal ? { signal } : {}),

  login: (body: LoginRequest) => request<StaffMe>('/api/auth/login', { method: 'POST', body }),

  logout: () => request<void>('/api/auth/logout', { method: 'POST' }),

  me: () => request<StaffMe>('/api/auth/me'),

  staffOrders: (date?: string) =>
    request<StaffOrder[]>(date ? `/api/staff/orders?date=${encodeURIComponent(date)}` : '/api/staff/orders'),

  changeStatus: (id: string, status: OrderStatus, version: number) =>
    request<StaffOrder>(`/api/staff/orders/${encodeURIComponent(id)}/status`, {
      method: 'POST',
      body: { status, version },
    }),
};
