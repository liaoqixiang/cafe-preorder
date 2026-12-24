# cafe-preorder

Order-ahead and pickup for independent cafes. Multi-tenant. The full
specification, with numbered acceptance criteria, is in `docs/SPEC.md`. Read
it before changing anything.

Status: milestones 1 to 6 are done (see the README status table). Infrastructure is in `infra/`, the pipeline in
`.github/workflows/ci-cd.yml`.

## Layout

```
api/                 ASP.NET Core Web API, EF Core, SignalR hub, outbox dispatcher
tests/Api.Tests/     xUnit tests, WebApplicationFactory, Testcontainers (PostgreSQL)
web/                 React + TypeScript (strict) + Vite
web/e2e/             Playwright end-to-end and accessibility tests
docs/SPEC.md         acceptance criteria (the source of truth)
docs/decisions/      one short note per design decision
infra/               Bicep for Azure Container Apps + PostgreSQL, and the one-time deploy script
.claude/agents/      backend-engineer, frontend-engineer
```

## Commands (each one checked; keep this list true)

```
docker compose up                         # database, API, web, seeded demo shop
dotnet test                               # API tests (needs Docker for Testcontainers)
dotnet ef migrations add <Name> --project api
npm --prefix web run dev
npm --prefix web test                     # Vitest
npm --prefix web run e2e                  # Playwright
```

## How work is done here

1. Pick one acceptance criterion from `docs/SPEC.md`. Name it in the commit message, for example `AC-08`.
2. Write the test named in the spec. Run it and show that it fails for the right reason.
3. Change only what that criterion needs.
4. Run the whole test suite, not just the new test.
5. Review the diff in a fresh context before committing.

One criterion per commit where practical. Small commits with the AC id make the history readable.

## Rules

- **Tests are not negotiable.** Never weaken, skip or delete a test to make a change pass. If a test is wrong, say so and stop.
- **Tenancy.** Every shop-scoped entity carries `ShopId` and a global query filter. Never call `IgnoreQueryFilters()` outside the two places the spec allows: tenant resolution by slug, and the outbox dispatcher. A request for another shop's data returns `404`.
- **Money** is integer cents. No floating point for prices or totals.
- **Time** is stored in UTC and converted with the shop's time zone. Never use the server's local time.
- **The API contract** in `docs/SPEC.md` is shared by both engineers. Changing it means changing the spec in the same commit and telling the other side.
- **Errors** are Problem Details with one of the codes listed in the spec.
- **Secrets** never go in the repository. Add new variables to `.env.example` with a placeholder.
- **Dependencies.** Ask before adding a package. Say what it is for and what the alternative was.
- **Database changes** go through EF Core migrations, checked in. Never edit an applied migration.

## Who does what

- `backend-engineer` owns `api/` and `tests/Api.Tests/`.
- `frontend-engineer` owns `web/`.
- Neither edits the other's folder. When the contract does not match what one side needs, that agent stops and reports the mismatch instead of working around it.
- The main session decides, updates the spec, and reviews both.

## Definition of done for a milestone

All its acceptance criteria have their named tests passing in CI, the README
status table is updated, and any design decision made on the way has a note
in `docs/decisions/`.
