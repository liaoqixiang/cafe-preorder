# cafe-preorder

Order-ahead and pickup for independent cafes. Customers choose items and a
pickup time on their phone; staff work from a live board. Several cafes share
one deployment without seeing each other's data.

Built to show the parts of a small product that are hard to get right:

- A pickup slot is never oversold, even with many orders at once.
- A retried or double-tapped request never creates a second order.
- Two staff tablets cannot overwrite each other's update.
- One cafe can never read another's orders.
- "Your order is ready" is sent at least once and never twice.

## Status

| Milestone | State |
|---|---|
| Specification and acceptance criteria | Written: `docs/SPEC.md` |
| 1. Skeleton, health checks, CI | Not started |
| 2. Tenancy, menu, slots | Not started |
| 3. Ordering | Not started |
| 4. Staff workflow, live board, outbox | Not started |
| 5. Web app | Not started |
| 6. Deployed to Azure | Not started |

No code has been written yet.

## Stack

ASP.NET Core Web API, EF Core, PostgreSQL, SignalR, React, TypeScript, Vite,
xUnit with Testcontainers, Vitest, Playwright, Docker Compose, GitHub Actions.

## Working on this repository

`CLAUDE.md` describes the layout, the rules and the working loop.
`.claude/agents/` defines a back-end and a front-end engineer that each own
one side of the codebase and share the API contract in the specification.
