# API contract

Shared by the back end and the front end. A change here goes in the same
commit as the code that needs it, and the other side is told.

All errors are Problem Details (RFC 9457) with a stable machine-readable `code`.

## Endpoints

| Method and path | Who | Purpose |
|---|---|---|
| `GET /api/shops/{slug}/menu` | public | Available menu items |
| `GET /api/shops/{slug}/slots` | public | Upcoming slots today with remaining capacity |
| `POST /api/shops/{slug}/orders` | public | Place an order. Requires `Idempotency-Key` |
| `GET /api/shops/{slug}/orders/{code}` | public | Order status for the customer |
| `POST /api/auth/login`, `POST /api/auth/logout` | staff | Cookie sign-in. Login body: `shopSlug`, `email`, `password` |
| `GET /api/auth/me` | staff | The signed-in staff member and their shop, or `401` |
| `GET /api/staff/orders?date=` | staff | Orders for the staff member's shop |
| `POST /api/staff/orders/{id}/status` | staff | Change status. Body carries the `version` last seen |
| `/hubs/board` | staff | SignalR: order created and order changed events |
| `GET /healthz`, `GET /readyz` | ops | Liveness, and readiness including the database |

## Error codes

Domain: `slot_full`, `slot_closed`, `item_unavailable`, `validation_failed`,
`idempotency_key_reused`, `invalid_transition`, `stale_version`,
`rate_limited`, `not_found`.

Framework level: `unauthorized` (401, not signed in), `invalid_credentials`
(401, wrong shop, email or password), `method_not_allowed` (405),
`internal_error` (500, no detail leaks), `cross_origin` (403, a browser request from another
origin to the board hub or a state-changing endpoint).

## Contract notes

Decided while building; see `docs/decisions/`.

- The public status lookup is under the shop's slug. A path with no shop would need a cross-tenant query, which the tenancy rule forbids. Codes are unique per shop.
- Staff sign in to one shop: the login body names the shop by slug, and the tenant for every staff request comes from the cookie, never from the URL or body.
- Every Problem Details body has `code`, `status`, `title` and `correlationId`. Every response has an `X-Correlation-Id` header; a caller may send its own (8 to 64 letters, digits or dashes).
- A replayed order response has the header `Idempotent-Replayed: true` and a body identical to the original. `Idempotency-Key` is 8 to 100 characters; a missing or malformed key is `400 validation_failed`.

## Payloads

All JSON is camelCase. Money is integer cents. Times are UTC ISO-8601; the client shows them in the shop's `timeZone`.

```
GET  /api/shops/{slug}/menu    -> { shop: {slug, name, timeZone}, items: [{id, name, priceCents}] }
GET  /api/shops/{slug}/slots   -> { shop: {...}, date: "yyyy-MM-dd", slots: [{id, startUtc, capacity, remaining}] }
                                  (remaining 0 = full, still listed so the client can show it unavailable)
POST /api/shops/{slug}/orders  <- { slotId, customerFirstName, customerPhone, lines: [{menuItemId, quantity}] }
                               -> 201 { id, code, status, slotStartUtc, totalCents, lines: [{menuItemId, name, quantity, unitPriceCents}] }
                                  Location: /api/shops/{slug}/orders/{code}
GET  /api/shops/{slug}/orders/{code} -> { code, firstName, status, slotStartUtc }   (no phone number)
POST /api/auth/login           <- { shopSlug, email, password }  -> { displayName, email, shop: {...} } + cookie
GET  /api/auth/me              -> { displayName, email, shop: {...} }
GET  /api/staff/orders?date=   -> [{ id, code, status, version, slotId, slotStartUtc, customerFirstName,
                                     customerPhone, totalCents, lines, createdUtc }]   (date defaults to today, shop time)
POST /api/staff/orders/{id}/status <- { status, version } -> 200 the order, as in the staff list
                                  409 stale_version carries the current order in `order`
/hubs/board                    server-to-client only: orderCreated(order), orderChanged(order), same shape as the staff list
```

Status values are the strings `Placed`, `Accepted`, `Ready`, `Collected`, `Cancelled`.
