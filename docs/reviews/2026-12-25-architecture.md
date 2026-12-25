# Architecture review

Reviewer: `architecture-reviewer` (`.claude/agents/architecture-reviewer.md`), first run, 25 Dec 2026, at commit 257a4f7.
What was done about each finding is in [`2026-12-25-triage.md`](2026-12-25-triage.md).

**Scope:** `api/` (all `.cs` except bin/obj and the migration designer/snapshot), `web/src/` (non-test), `docker-compose.yml`, `infra/main.bicep`, `web/nginx/default.conf.template`, both Dockerfiles. Read first: `CLAUDE.md`, `.claude/rules/backend.md`, `.claude/rules/frontend.md`, `specs/README.md`, `specs/api-contract.md`, `docs/decisions/0001`–`0005`.

**Deployment as reviewed:** one API replica (`infra/main.bicep:172`, `minReplicas: 0, maxReplicas: 1`) behind an nginx web container, on PostgreSQL Flexible Server B1ms.

## Summary

The core invariants are designed well and match the decision notes:

- Slot capacity is held by the database.
- Idempotency is in the same transaction as the order.
- Lost updates are blocked by a version token.
- The outbox uses `SKIP LOCKED` with an idempotent receiver.

There are no High findings at the current one-replica size. Most findings are about what breaks when the API scales out. The README already admits the SignalR backplane gap. It does not mention three other things that would fail at three replicas: the Data Protection key ring, the database connection budget and the in-memory rate limiter.

## Consistency with the decisions

| Decision | Matches code? | Evidence |
|---|---|---|
| 0001 Slot capacity | Yes | Conditional UPDATE `api/Features/Ordering.cs:109-112`; CHECK constraint `api/Data/AppDbContext.cs:56`; decrement on cancel in the same transaction `api/Features/StaffWorkflow.cs:52-56` |
| 0002 Idempotency keys | Yes, with one wrinkle (L-3) | Key inserted first `Ordering.cs:92-105`; slot claimed second `:109`; response saved with the order `:146-151`; PK `(ShopId, Key)` `AppDbContext.cs:88`; no cleanup job (known, in README) |
| 0003 Tenant resolution | Yes | Slug filter `api/Features/Tenancy.cs:23-35`; cookie filter `:38-50`; login goes through the normal filter `api/Features/Endpoints.cs:77-79`; `IgnoreQueryFilters()` only in `api/Features/Outbox.cs:64,77,80,89`; every raw SQL statement carries `ShopId` |
| 0004 Outbox dispatch | Yes | Claim SQL `Outbox.cs:53-63` matches the note word for word; outbox row added in the same `SaveChanges` as `Ready` `StaffWorkflow.cs:58-72`; `ON CONFLICT DO NOTHING` receiver `Outbox.cs:25-29` |
| 0005 Stale updates | Yes | Concurrency token `AppDbContext.cs:67`; explicit version check `StaffWorkflow.cs:43-44`; `DbUpdateConcurrencyException` returns stale `:74-80`; the board takes the server's copy `web/src/staff/Board.tsx:112-115` |

## Findings

### Medium

**M-1. No shared Data Protection key ring, so staff cookies don't survive a restart.** `api/Program.cs:37-50` (cookie auth); a grep finds no `AddDataProtection()` anywhere in `api/`.

- **Today:** the auth cookie is encrypted with keys kept inside the container (`$HOME/.aspnet/DataProtection-Keys`, or in memory). Every new revision (every deploy), restart or cold start from `minReplicas: 0` (`infra/main.bicep:172`) creates a new key ring. Every signed-in tablet then gets `401`, and `Board.tsx:45-47` signs the user out.
- **At three replicas:** a cookie issued by one replica can't be read by another, so staff are signed out at random, and SignalR negotiate can fail for the same reason. That is High at that size, and the README's known limits (`README.md:104-111`) don't mention it.
- **Fix:** `AddDataProtection().SetApplicationName("cafe-preorder").PersistKeysToDbContext<AppDbContext>()` with a key table added by a migration, or Azure Blob plus Key Vault.

**M-2. The database connection budget isn't set.** `infra/main.bicep:144`, `api/Program.cs:23-25`.

- **What is wrong:** the connection string has no `Maximum Pool Size`, so Npgsql defaults to 100 per replica. B1ms allows about 50 connections in total, some of them reserved by Azure.
- **Why it bites here:** decision 0001 makes concurrent orders for one slot queue on the slot row. Each waiting request holds an open connection and transaction, so 20 parallel orders hold 20 connections (the AC-08 test does exactly this). Today the 0.25 CPU replica limits concurrency, but three replicas can exhaust the server. The result is `53300 too_many_connections`, which surfaces as `500 internal_error` on every endpoint, `/readyz` included.
- **Fix:** set `Maximum Pool Size` per replica so that replicas × pool stays under the server limit, with headroom for migrations and admin. Enable the built-in PgBouncer on Flexible Server (it works with the Npgsql driver in transaction mode, using `No Reset On Close`), or move off Burstable.

**M-3. The rate limiter is in memory per replica, and keyed by client IP only.** `api/Program.cs:53-62`.

- Each replica keeps its own fixed window, so at three replicas a client effectively gets up to 3 × `OrdersPerMinute`, depending on load balancing.
- The partition is the client address alone (`:56`). Customers on a cafe's guest Wi-Fi share one NAT address, so the whole cafe gets 10 orders a minute during a rush. At ten cafes this is the first customer-visible failure. Requests with no address all share one `"unknown"` bucket.
- **Fix:** keep the client address as the key (as `security.md` requires), but partition by `(shop, ip)` and raise the per-address limit. With more replicas, move the counter to shared state (a Redis-backed limiter or a PostgreSQL counter table), or rate-limit at the edge, where it is shared by design (nginx `limit_req` or Azure Front Door).

**M-4. HTTP types leak into feature services.** `api/Features/StaffWorkflow.cs:30` (`Task<IResult> ChangeStatusAsync`), `:94-97` (builds Problem Details), and `api/Features/Ordering.cs:33` (`PlaceOrderResult.Failed(IResult Problem)`) with every `Problems.Create(...)` call in `PlaceAsync`.

- **What is wrong:** the brief and `backend.md` say services hold the rules and endpoints hold HTTP ("Endpoints stay thin; rules in the feature's service"). Here the services decide status codes and Problem Details.
- **Why it matters:** that couples the domain flow to ASP.NET, makes the services hard to reuse from a background job or another transport, and forces tests through HTTP results.
- **Fix:** return a domain result, e.g. `Result<StaffOrderDto, OrderError>` where `OrderError` is `{ Stale(order) | InvalidTransition | NotFound | SlotFull | ... }`, and map it to Problem Details in one place in `Endpoints.cs`. This gets more expensive to change with every feature added.

### Low

**L-1. Login logic sits in the endpoint.** `api/Features/Endpoints.cs:72-91` does the shop lookup, sets the tenant, normalises the email, verifies the password and builds the claims, all in the lambda. Move this into an `AuthService.SignInAsync` that returns a domain result; the endpoint should only do the `HttpContext` sign-in.

**L-2. The slot row lock is held across more round trips than needed.** `api/Features/Ordering.cs:109-151`.

- After the conditional UPDATE takes the slot row lock, the transaction still runs `NewCodeAsync` (`:127`, a SELECT per attempt at `:175`), then `SaveChangesAsync` (order, lines and the key-row UPDATE), then commits.
- Every order waiting on that slot waits through all of that.
- **Fix:** generate the code and build the order before the claim, so the claim is the last statement before `SaveChanges` and commit. Correctness is unchanged and the queue is shorter. It only matters for a hot slot during a rush.

**L-3. One error code is used for two different cases.** `api/Features/Ordering.cs:102-104` returns `409 idempotency_key_reused` ("still being processed"). The contract and decision 0002 define `idempotency_key_reused` as a `422`: same key, different body (`:162-164`).

- The client maps both to "still being sent, tap Try again" (`web/src/lib/place-order-errors.ts:57-60`), so a real 422 would make the user retry for ever.
- The web never sends one (`OrderIntent` makes a new key whenever the body changes), but another client could.
- **Fix:** the 409 branch is practically unreachable, because after the unique violation the first transaction has already committed. Either treat a null replay there as `500`, or document the 409 case in `specs/api-contract.md` and have the client branch on status as well as code.

**L-4. The outbox has no poison-message handling and no retention.** `api/Features/Outbox.cs:85-91`.

- A message that always fails (for example, the order lookup's `SingleAsync` at `:77` throws) is retried every 30 seconds for ever, with an error log each time.
- `Attempts` is incremented but never read.
- Processed `OutboxMessages` and `SentNotifications` rows are never deleted.
- **Fix:** stop claiming after N attempts by adding `"Attempts" < @max` to the claim, which acts as a dead letter. Delete processed rows older than a few days in the same daily job that should clean up idempotency keys.

**L-5. Some settings are hard-coded instead of using options.** Outbox lease and batch size (`Outbox.cs:48,50`), cookie lifetime (`Program.cs:45`) and the rate-limit window (`Program.cs:60`) are fixed in code. `SlotService` reads `IConfiguration` on every call (`api/Features/Slots.cs:12`) instead of using bound options. Bind small `OutboxOptions`, `OrderingOptions` and `RateLimitOptions` with `ValidateOnStart`.

**L-6. A test seam sits in production code.** `api/Features/StaffWorkflow.cs:36`, `:85`.

- The "join an ambient transaction" branch exists for tests.
- When a caller owns the transaction, it also silently skips the board push. If a real caller ever wraps this call, the board will miss events with no sign of it.
- **Fix:** prefer a fixture-level rollback in tests, or make the push the caller's job after commit.

**L-7. A redundant index.** `IX_Orders_SlotId` (`api/Data/Migrations/20261224220449_Initial.cs:208-211`) is EF's convention FK index. `IX_Orders_ShopId_SlotId` (`AppDbContext.cs:62`) already serves the board join, because the tenant filter puts `ShopId` first. Every order pays a small write cost for the extra index. It can be dropped in a new migration, as long as the FK delete check still has an index it can use.

**L-8. The contract makes the status page fetch twice.** `web/src/customer/OrderStatusPage.tsx:43-51` calls `GET /menu` only to learn the shop's time zone, because `OrderStatusDto` (`api/Features/Ordering.cs:24`; contract `GET /orders/{code}`) carries no shop. Add `shop: {slug, name, timeZone}` to the status payload, as a contract change in the same commit (per `general.md`).

### Note

**N-1. SignalR has no backplane.** `api/Program.cs:35`, `infra/main.bicep:170`.

- **Today:** fine on one replica, and both the Bicep and the README say so.
- **At two or more replicas:** `BoardNotifier` (`api/Features/Board.cs:40`) only reaches connections on its own replica. A tablet on replica B would never hear about an order placed through replica A, so the board would look live but be wrong until the next reconnect.
- **Sticky sessions:** the client negotiates normally (`web/src/staff/Board.tsx:57`), and the API ingress has no `stickySessions` (`main.bicep:139`). Negotiate and connect could therefore land on different replicas.
- **Fix:** add Azure SignalR Service (default mode) or a Redis backplane, plus sticky affinity on the API ingress. Alternatively, have the client use WebSockets only, with `skipNegotiation`.

**N-2. Migrations and seeding run at startup.** `api/Program.cs:117-123`, `main.bicep:158-159`.

- This is fine on one replica.
- EF Core 9+ takes a migration lock, so concurrent `MigrateAsync` calls are serialised.
- The seeder is still check-then-insert (`api/Data/Seeder.cs:48`). Two replicas starting at the same moment can both try to insert `demo`, and one of them crashes on the unique index.
- With more than one replica, run migrations as a pipeline step (the README already says this) and keep `Seed__Demo` off in production.

**N-3. The slots read endpoint writes.** `api/Features/Slots.cs:59` calls `EnsureSlotsAsync` (`:43-53`, `INSERT ... ON CONFLICT DO NOTHING`) on every `GET /slots`.

- It's correct under concurrency and cheap at this size.
- But a GET that writes can't be served from a read replica or a cache.
- Slots created before a change to a shop's `SlotCapacity` keep the old capacity.
- **When to change it:** once there are many shops or a read replica. Then generate the next day's slots in a scheduled job (one statement per shop) and make the GET read-only.

**N-4. Idempotency keys are kept for ever.** This is known (decision 0002, README). At ten cafes it's a few thousand rows a day, each holding a stored response body. That's fine for months, and the daily cleanup in L-4 should cover this table too.

**N-5. The shop is read from the database on every request.** `Tenancy.cs:29` and `:46` run one `Shops` query per public or staff request, and the customer status page polls every 5 seconds (`OrderStatusPage.tsx:8`). That's trivial now. Shops are seeded and never edited, so a small in-memory cache is worth adding once status polling from ten cafes is the main source of database round trips.

**N-6. The idempotency hash includes `TotalCents`.** `api/Features/Ordering.cs:54`. The server ignores this field (AC-07), yet a retry that differs only in it gets `422`. That's defensible as "a different body", and the web never sends it. If the field should be fully ignored, leave it out of the hash.

**N-7. Order codes are checked, then inserted.** `api/Features/Ordering.cs:168-177`. Two concurrent orders could draw the same code, and the one that loses would get a `500` from the unique index. With 31^6 codes per shop the probability is negligible, so this is an acceptable trade-off.

## First three changes for ten cafes on three API replicas

1. **SignalR backplane and sticky sessions** (N-1). Add Azure SignalR Service or Redis, and set `stickySessions.affinity: 'sticky'` on the API ingress. Without them, staff boards silently miss orders, which is the core use of the product.
2. **A shared Data Protection key ring** (M-1). Persist the keys to PostgreSQL or Blob storage. Without it, staff are signed out at random as requests move between replicas, and after every deploy. Do this in the same change as item 1, because SignalR negotiate depends on the cookie too.
3. **A connection budget and a shared rate limiter** (M-2, M-3).
   - Cap `Maximum Pool Size` per replica and enable the built-in PgBouncer (or move off B1ms). Then three replicas queueing on a hot slot can't use up the server's ~50 connections.
   - In the same change, replace the per-replica IP limiter with a shared counter keyed by `(shop, client address)`. Otherwise three replicas multiply the limit, and one cafe's guest Wi-Fi is throttled as a single customer.
   - Move migrations to a pipeline step at the same time (N-2).
