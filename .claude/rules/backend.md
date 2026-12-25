---
paths:
  - "api/**"
---

# Back-end rules

- **Tenancy.** Every shop-scoped entity implements `IShopScoped`, carries `ShopId` and gets the global query filter. `IgnoreQueryFilters()` is allowed only in tenant resolution by slug and in the outbox dispatcher. Another shop's data answers `404`, never `403`.
- **Invariants live in the database where they can.** Slot capacity is enforced by a conditional `UPDATE` and a `CHECK` constraint, not by reading a count and then writing. Do not replace either with application-side checks.
- **Concurrency.** Status changes check `Version`. A stale version is `409 stale_version` with the current order.
- **Money** is integer cents. No floating point for prices or totals.
- **Time** comes from the injected `TimeProvider`. Never `DateTime.Now` or `DateTime.UtcNow`. Store UTC; convert with the shop's time zone.
- **Errors** are Problem Details with a code from `specs/api-contract.md`. No stack traces or database messages in responses.
- **Endpoints stay thin.** Validate at the edge, keep rules in the feature's service or the domain type.
- **I/O is async** and takes the request's `CancellationToken`. No `.Result` or `.Wait()`.
- **Database changes** are EF Core migrations, checked in. Never edit a migration that has been applied.
- **Logging** is structured and carries the correlation id. Never log phone numbers, passwords or cookies.
