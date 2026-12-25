# Specifications

Order-ahead and pickup for independent cafes. A customer picks items and a
pickup time on their phone; staff see the order on a live board and move it
through to collected. Several cafes share one deployment and never see each
other's data.

The app is small on purpose. What it is meant to show is the part that is
hard to get right: no overselling a pickup slot under concurrent orders, no
duplicate orders on a retried request, no lost updates between two staff
tablets, no data crossing between tenants, and a notification that is sent
at least once without being sent twice.

## How specs work here

- One file per feature. Each lists its acceptance criteria, and each criterion names the test that proves it.
- A criterion is done when that test exists, fails before the change, and passes after it.
- The API contract both sides build against is in [`api-contract.md`](api-contract.md). Changing it means changing that file in the same commit.
- A new feature starts as a copy of [`_template.md`](_template.md), with new AC ids continuing from the highest one below.
- Design decisions made while building go in `docs/decisions/`, linked from the feature spec.

## Index

| Spec | Criteria | Proven by |
|---|---|---|
| [Tenancy](tenancy.md) | AC-01, AC-02 | `tests/Api.Tests/ReadSideTests.cs` |
| [Menu and slots](menu-and-slots.md) | AC-03 to AC-05 | `tests/Api.Tests/ReadSideTests.cs` |
| [Ordering](ordering.md) | AC-06 to AC-12 | `tests/Api.Tests/OrderingTests.cs` |
| [Staff workflow](staff-workflow.md) | AC-13 to AC-16 | `tests/Api.Tests/StaffTests.cs` |
| [Notifications](notifications.md) | AC-17, AC-18 | `tests/Api.Tests/StaffTests.cs` |
| [Web](web.md) | AC-19 to AC-23 | `web/e2e/` |
| [Operations](operations.md) | AC-24 to AC-28, AC-31 | `tests/Api.Tests/OperationsTests.cs`, CI |
| [Request protection](request-protection.md) | AC-29, AC-30 | `tests/Api.Tests/ProtectionTests.cs` |
| [API contract](api-contract.md) | | shared by every spec |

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

## Not in scope

Payments, customer accounts, real SMS or email, loyalty, multiple languages,
menu editing screens (menu and shops are seeded), native apps.

## Milestones

1. **Skeleton**: solution layout, database, migrations, health checks, error format, CI. AC-24 to 28.
2. **Read side**: tenancy, menu, slots. AC-01 to 05.
3. **Ordering**: AC-06 to 12. The concurrency test (AC-08) is written first.
4. **Staff**: transitions, optimistic concurrency, board, outbox. AC-13 to 18.
5. **Web**: customer flow, staff board, accessibility. AC-19 to 23.
6. **Deploy**: Azure, with the README showing the live address and the test and CI status.
