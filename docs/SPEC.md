# Specification: cafe-preorder

Order-ahead and pickup for independent cafes. A customer picks items and a
pickup time on their phone; staff see the order on a live board and move it
through to collected. Several cafes share one deployment and never see each
other's data.

The app is small on purpose. What it is meant to show is the part that is
hard to get right: no overselling a pickup slot under concurrent orders, no
duplicate orders on a retried request, no lost updates between two staff
tablets, no data crossing between tenants, and a notification that is sent
at least once without being sent twice.

## Stack

| Layer | Choice |
|---|---|
| API | ASP.NET Core Web API on the current .NET LTS, C# |
| Data | PostgreSQL, EF Core, migrations checked in |
| Realtime | SignalR |
| Web | React, TypeScript (strict), Vite |
| API tests | xUnit, `WebApplicationFactory`, Testcontainers for PostgreSQL |
| Web tests | Vitest for units, Playwright for end-to-end and accessibility |
| Delivery | Docker Compose locally, GitHub Actions CI, Azure for hosting |

## Domain

- **Shop**: a tenant. Has a slug, a name, a time zone, opening hours, slot length and slot capacity.
- **MenuItem**: belongs to a shop. Name, price in integer cents (NZD), available or not.
- **PickupSlot**: a start time on a given day for a shop, with a capacity in orders.
- **Order**: belongs to a shop and a slot. Lines (item, quantity, unit price at time of order), customer first name and phone, a short order code, a status and a version.
- **Staff user**: belongs to exactly one shop.

Order status: `Placed → Accepted → Ready → Collected`. `Placed` and `Accepted` may also go to `Cancelled`. Nothing else is allowed.

## API contract

All errors are Problem Details (RFC 9457) with a stable machine-readable `code`.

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

Error codes used below: `slot_full`, `slot_closed`, `item_unavailable`, `validation_failed`, `idempotency_key_reused`, `invalid_transition`, `stale_version`, `rate_limited`, `not_found`.
Also used for framework-level errors: `unauthorized` (401, not signed in), `invalid_credentials` (401, wrong shop, email or password), `method_not_allowed` (405), `internal_error` (500, no detail leaks).

Contract notes (decided while building; see `docs/decisions/`):

- The public status lookup is under the shop's slug. A path with no shop would need a cross-tenant query, which the tenancy rule forbids. Codes are unique per shop.
- Staff sign in to one shop: the login body names the shop by slug, and the tenant for every staff request comes from the cookie, never from the URL or body.
- Every Problem Details body has `code`, `status`, `title` and `correlationId`. Every response has an `X-Correlation-Id` header; a caller may send its own (8 to 64 letters, digits or dashes).
- A replayed order response has the header `Idempotent-Replayed: true` and a body identical to the original. `Idempotency-Key` is 8 to 100 characters; a missing or malformed key is `400 validation_failed`.

### Payloads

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

## Acceptance criteria

Each criterion names the test that proves it. A criterion is done when that
test exists, fails before the change, and passes after it.

### Tenancy

| ID | Criterion | Test |
|---|---|---|
| AC-01 | A staff user of shop A who requests an order of shop B gets `404 not_found`, never the order and never a `403` that confirms it exists. | `Tenancy_StaffCannotReadOtherShopsOrder` |
| AC-02 | Every shop-scoped entity has an EF Core global query filter on `ShopId`. A test enumerates the model and fails when a new shop-scoped entity has none. | `Tenancy_AllShopScopedEntitiesHaveQueryFilter` |

### Menu and slots

| ID | Criterion | Test |
|---|---|---|
| AC-03 | The public menu returns only available items of that shop, with prices as integer cents. | `Menu_ReturnsOnlyAvailableItems` |
| AC-04 | The slot list excludes slots in the past and slots starting within the 10-minute lead time, and shows remaining capacity for the rest. | `Slots_ExcludePastAndInsideLeadTime` |
| AC-05 | Slot times are computed in the shop's time zone and are correct on the days daylight saving starts and ends in `Pacific/Auckland`. | `Slots_CorrectAcrossDaylightSavingChange` |

### Placing an order

| ID | Criterion | Test |
|---|---|---|
| AC-06 | An order needs at least one line, quantities from 1 to 20, and items that belong to the shop and are available. Otherwise `422 validation_failed` or `409 item_unavailable`. | `Order_RejectsInvalidLines` |
| AC-07 | The total is computed on the server from current prices. A total sent by the client is ignored. | `Order_TotalIsComputedServerSide` |
| AC-08 | With one place left in a slot, 20 simultaneous orders produce exactly one `201` and nineteen `409 slot_full`. The slot is never oversold. | `Order_ConcurrentRequestsNeverOversellSlot` |
| AC-09 | Repeating a request with the same `Idempotency-Key` and the same body returns the original response and creates one order. | `Order_RepeatWithSameKeyCreatesOneOrder` |
| AC-10 | The same `Idempotency-Key` with a different body is rejected with `422 idempotency_key_reused`. | `Order_SameKeyDifferentBodyRejected` |
| AC-11 | The order code is 6 characters from an alphabet without look-alikes (no 0, O, 1, I, L). The public status lookup returns the code, first name, status and pickup time only, never the phone number. | `Order_LookupDoesNotExposePhoneNumber` |
| AC-12 | The public order endpoint is rate limited per client address and answers `429 rate_limited` with `Retry-After`. | `Order_RateLimited` |

### Staff workflow

| ID | Criterion | Test |
|---|---|---|
| AC-13 | Only the transitions in the status diagram are accepted. Any other returns `409 invalid_transition` and changes nothing. | `Order_InvalidTransitionRejected` |
| AC-14 | A status change carrying a stale `version` returns `409 stale_version` with the current order, and changes nothing. | `Order_StaleVersionRejected` |
| AC-15 | Cancelling an order returns its place to the slot. | `Order_CancelReturnsSlotCapacity` |
| AC-16 | The staff board receives created and changed events for its own shop within 2 seconds, and none for other shops. | `Board_ReceivesOnlyOwnShopEvents` |

### Notifications (transactional outbox)

| ID | Criterion | Test |
|---|---|---|
| AC-17 | Moving an order to `Ready` writes an outbox message in the same database transaction. If the transaction rolls back there is no message. | `Outbox_WrittenInSameTransaction` |
| AC-18 | The dispatcher delivers each message at least once, and redelivering the same message does not produce a second notification. | `Outbox_RedeliveryDoesNotDuplicateNotification` |

The notification channel is a logged stub behind an interface. No real SMS is sent.

### Web

| ID | Criterion | Test |
|---|---|---|
| AC-19 | A customer can go from menu to cart to slot to confirmation to the status page on a 360 px wide screen. | `e2e/order-pickup.spec.ts` |
| AC-20 | A full slot is shown as unavailable. If the chosen slot fills while the customer is confirming, they are told so and can pick another slot without losing the cart. | `e2e/slot-filled-during-checkout.spec.ts` |
| AC-21 | A double tap on "Place order", or a retry after a dropped connection, creates one order. | `e2e/no-duplicate-order.spec.ts` |
| AC-22 | The customer flow can be completed with the keyboard alone and has no serious or critical axe violations. | `e2e/a11y.spec.ts` |
| AC-23 | The staff board lists today's orders grouped by slot, updates live, changes status with one tap, and shows a clear message and the fresh order when an update was stale. | `e2e/staff-board.spec.ts` |

### Operations

| ID | Criterion | Test |
|---|---|---|
| AC-24 | `/readyz` fails when the database is unreachable; `/healthz` still succeeds. | `Health_ReadyFailsWhenDatabaseDown` |
| AC-25 | Every error response is Problem Details with one of the listed codes, and every response carries a correlation id that also appears in the logs for that request. | `Errors_UseProblemDetailsWithCode` |
| AC-26 | `docker compose up` starts the database, API and web app with a seeded demo shop. | checked by the CI smoke job |
| AC-27 | CI runs build, API tests, web unit tests and end-to-end tests on every pull request, and all must pass to merge. | the workflow itself |
| AC-28 | No secret is committed. Configuration comes from the environment, and `.env.example` lists every variable. | secret scan in CI |

## Not in scope

Payments, customer accounts, real SMS or email, loyalty, multiple languages,
menu editing screens (menu and shops are seeded), native apps.

## Milestones

1. **Skeleton**: solution layout, database, migrations, health checks, error format, CI. AC-24, 25, 26, 27, 28.
2. **Read side**: tenancy, menu, slots. AC-01 to 05.
3. **Ordering**: AC-06 to 12. The concurrency test (AC-08) is written first.
4. **Staff**: transitions, optimistic concurrency, board, outbox. AC-13 to 18.
5. **Web**: customer flow, staff board, accessibility. AC-19 to 23.
6. **Deploy**: Azure, with the README showing the live address and the test and CI status.

## Decisions to record as they are made

Write a short note in `docs/decisions/` for each: how slot capacity is
enforced (row lock, conditional update, or constraint) and why; where
idempotency keys are stored and how long they are kept; how the tenant is
resolved for public and for staff requests; how the outbox dispatcher avoids
two instances sending the same message.
