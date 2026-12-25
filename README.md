# cafe-preorder

[![CI/CD](https://github.com/liaoqixiang/cafe-preorder/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/liaoqixiang/cafe-preorder/actions/workflows/ci-cd.yml)

Order-ahead and pickup for independent cafes. Customers choose items and a
pickup time on their phone; staff work from a live board. Several cafes share
one deployment without seeing each other's data.

**Live demo:** https://ca-cafepreorder-web.kindriver-5a47618d.australiaeast.azurecontainerapps.io
(scales to zero when idle, so the first request can take 20 to 30 seconds)

- Customer flow: `/s/demo`
- Staff board: `/staff` (shop `demo`, user `staff@demo.test`; password on request)

Built to show the parts of a small product that are hard to get right:

| Problem | How it is handled | Proved by |
|---|---|---|
| A pickup slot is never oversold, even with many orders at once | One conditional `UPDATE ... WHERE Booked < Capacity` in the order transaction, plus a check constraint | 20 parallel requests for the last place: exactly one `201` |
| A retried or double-tapped request never creates a second order | `Idempotency-Key` claimed first in the transaction; a concurrent duplicate blocks on the key and replays the stored response | Same key five times at once: one order |
| Two staff tablets cannot overwrite each other's update | `Version` as a concurrency token; a stale write gets `409 stale_version` with the current order | Ten tablets race the same change: one wins |
| One cafe can never read another's orders | Global query filter on every shop-scoped entity; a test fails if a new entity has none | Cross-shop request returns `404`, same as a missing id |
| "Your order is ready" is sent at least once and never twice | Transactional outbox, `FOR UPDATE SKIP LOCKED` leases, idempotent receiver keyed on message id | Two dispatchers at once, then a simulated crash and redelivery: one notification |

The design reasoning for each is in [`docs/decisions/`](docs/decisions).

## Status

| Milestone | State |
|---|---|
| Specification and acceptance criteria | Done: [`specs/`](specs), one file per feature |
| 1. Skeleton, health checks, CI | Done: AC-24 to AC-28 |
| 2. Tenancy, menu, slots | Done: AC-01 to AC-05 |
| 3. Ordering | Done: AC-06 to AC-12 |
| 4. Staff workflow, live board, outbox | Done: AC-13 to AC-18 |
| 5. Web app | Done: AC-19 to AC-23 |
| 6. Deployed to Azure | Done: Container Apps + PostgreSQL, deployed by CI on every push to main |
| First review run | Done: AC-29 to AC-31 added; reports and triage in [`docs/reviews/`](docs/reviews) |

Tests: 23 API integration tests against real PostgreSQL (Testcontainers), 33 web
unit tests (Vitest), 8 end-to-end tests (Playwright, against the real stack in
Docker Compose, including an axe accessibility check and a 360 px phone viewport).

## Architecture

```
Browser ──► web (nginx, React build) ──► api (ASP.NET Core, internal only) ──► PostgreSQL
             /api, /hubs proxied            Minimal APIs, EF Core,               Flexible Server
             same origin, so the            SignalR hub, outbox worker
             staff cookie is SameSite=Strict, Secure,
             and cross-origin requests are refused
```

| Layer | Choice |
|---|---|
| API | ASP.NET Core 10 Minimal APIs, EF Core 10, Npgsql, SignalR, cookie auth, built-in rate limiter |
| Data | PostgreSQL 16, EF Core migrations checked in |
| Web | React 19, TypeScript (strict), Vite, `@microsoft/signalr`; no router or UI library |
| Tests | xUnit + `WebApplicationFactory` + Testcontainers; Vitest; Playwright + axe |
| Delivery | Docker Compose locally; GitHub Actions; Azure Container Apps, Azure Container Registry, Azure Database for PostgreSQL; Bicep |

Points worth knowing:

- **Time** is stored in UTC and converted with the shop's time zone. Slots are generated from local opening
  hours, so they stay correct on daylight saving days (tested on both 2027 changes in `Pacific/Auckland`).
  Every test runs on a hand-moved clock (`TimeProvider`), never the real time.
- **Money** is integer cents end to end. The server prices the order from current prices and ignores any total
  the client sends.
- **Errors** are RFC 9457 Problem Details with a stable `code`. Every response carries `X-Correlation-Id`, which
  is also on every log line for that request.
- **Health:** `/healthz` is liveness only; `/readyz` also checks the database, so a database outage takes the
  app out of rotation without restarting it.

## Running it

Needs Docker, the .NET 10 SDK and Node 22 or later.

```
cp .env.example .env                    # then set the two passwords
docker compose up --build               # database, API and web on http://localhost:8080, with seeded shops
dotnet test                             # API tests (starts its own PostgreSQL container)
npm --prefix web ci
npm --prefix web test                   # unit tests
npm --prefix web run e2e                # end-to-end, against the compose stack
npm --prefix web run dev                # Vite on :5173, proxying to the API on :5080
dotnet ef migrations add <Name> --project api
```

## CI/CD

[`.github/workflows/ci-cd.yml`](.github/workflows/ci-cd.yml) runs on every pull request and push:

1. API tests against PostgreSQL in Testcontainers.
2. Web type check, unit tests and production build.
3. `docker compose up --wait`, a smoke test, then the Playwright suite against the running stack.
4. A gitleaks scan of the whole history.

On `main`, when all four pass, it builds both images, pushes them to Azure Container Registry, updates the two
container apps and smoke-tests the live site. GitHub signs in to Azure with OIDC federated credentials, so there
is no cloud password in the repository or in GitHub secrets. The service principal has Contributor on this one
resource group only.

Infrastructure is [`infra/main.bicep`](infra/main.bicep); [`infra/deploy.ps1`](infra/deploy.ps1) is the one-time
setup (resource group, Bicep deployment, OIDC app registration, GitHub variables).

## Known limits and next steps

- **One API replica.** SignalR groups and the outbox worker live in the API process. Scaling out needs Azure
  SignalR Service (or a Redis backplane); the outbox is already safe with several dispatchers.
- **Idempotency keys** are kept indefinitely; a daily job should delete those older than 24 hours.
- **Database network:** PostgreSQL accepts connections from Azure services over TLS. Production would use VNet
  integration and a private endpoint.
- **Migrations run at API start-up**, which is fine with one replica. With more, run them as a pipeline step.
- **Rate limits** are counted in memory per replica and keyed by client address. With more replicas they need a
  shared counter, and a cafe's guest Wi-Fi shares one address, so the key should become shop plus address.
- **Services return HTTP results** (`IResult`) rather than domain results. Mapping to Problem Details belongs in
  the endpoints; this is the next refactor (architecture review M-4).
- **End-to-end tests need a slot in the next 16 minutes** of real Auckland time, so they cannot run between about
  23:39 and midnight.
- **Notifications** go to a logged stub, by design (no real SMS in scope).

## How the work was organised

This was built with AI-assisted development, set up so that the AI works inside
rules and every claim is checked.

- **Specs** in [`specs/`](specs): one file per feature, 31 numbered acceptance criteria, each naming the test that
  proves it, and a shared [API contract](specs/api-contract.md).
- **Rules** in [`.claude/rules/`](.claude/rules): back end, front end, testing and security, each loaded only for
  the paths it applies to. [`CLAUDE.md`](CLAUDE.md) holds the overview and the working loop.
- **Agents** in [`.claude/agents/`](.claude/agents): a back-end and a front-end engineer that each own one side of
  the codebase and meet at the contract, and three read-only reviewers (security, tests, architecture).
- **Verification**: key tests were checked by deliberately breaking the code they guard (for example removing the
  `Booked < Capacity` condition) and confirming the test fails.
- **Reviews**: the three reviewers' first run, on 25 Dec 2026, is saved in [`docs/reviews/`](docs/reviews) with a
  triage that records a decision for every finding. It found one High security issue (cross-origin access to the
  live board on a shared hosting domain), weak tests for two criteria, and staff being signed out on every cold
  start. Fixing those turned up a bug none of the reviews had caught: nginx was not forwarding the client address
  or protocol to the API.
