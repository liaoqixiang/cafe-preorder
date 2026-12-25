# cafe-preorder

Order-ahead and pickup for independent cafes. Multi-tenant. What the system
must do is in `specs/`: start at `specs/README.md`, then read the spec for the
feature you are touching and `specs/api-contract.md`.

Status: milestones 1 to 6 are done (see the README status table). Infrastructure is in `infra/`, the pipeline in
`.github/workflows/ci-cd.yml`.

## Layout

```
api/                 ASP.NET Core Web API, EF Core, SignalR hub, outbox dispatcher
tests/Api.Tests/     xUnit tests, WebApplicationFactory, Testcontainers (PostgreSQL)
web/                 React + TypeScript (strict) + Vite
web/e2e/             Playwright end-to-end and accessibility tests
specs/               one spec per feature with numbered acceptance criteria, plus the API contract
docs/decisions/      one short note per design decision
docs/reviews/        saved reviewer reports and what was done about each finding
infra/               Bicep for Azure Container Apps + PostgreSQL, and the one-time deploy script
.claude/rules/       rules by area; each loads for the paths it names
.claude/agents/      two engineers who build, three reviewers who only read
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

1. **Spec first.** A new feature starts as a file in `specs/` copied from `specs/_template.md`. Behaviour that is in no spec is a question, not a change.
2. **One criterion at a time.** Give an engineer agent one AC id. Name it in the commit message, for example `AC-08`.
3. **Test first where practical.** Write the test the spec names and show it fails for the right reason, then change only what the criterion needs.
4. **Run the whole suite**, not just the new test.
5. **Review in a fresh context.** Run the reviewers that match the change (table below). Save the report in `docs/reviews/` and record what happened to each finding: fixed, accepted with a reason, or rejected with a reason.
6. **Pull request to `main`.** The four CI checks must pass; the pipeline then deploys.

## Rules

The rules live in `.claude/rules/` so each area loads only what applies to it:

| File | Applies to | Covers |
|---|---|---|
| `general.md` | everything | tests, the spec, the contract, secrets, dependencies, reporting |
| `backend.md` | `api/` | tenancy, database invariants, money, time, errors, async, migrations, logging |
| `frontend.md` | `web/` | strict TypeScript, the API client, idempotency, errors by code, accessibility |
| `testing.md` | tests | real PostgreSQL, controlled time, genuine concurrency, tests that can fail |
| `security.md` | code, infra, CI | cookies, staff identity, personal data, rate limiting, OIDC, secrets |

## Who does what

| Agent | Does | Touches |
|---|---|---|
| `backend-engineer` | builds back-end criteria | `api/`, `tests/Api.Tests/` |
| `frontend-engineer` | builds web criteria | `web/` |
| `security-reviewer` | reviews auth, tenancy, data, infra, CI | read only |
| `test-reviewer` | maps criteria to tests, finds weak tests | read only |
| `architecture-reviewer` | checks design against the decisions | read only |

- The engineers never edit each other's folders. When the contract does not match what one side needs, that agent stops and reports the mismatch.
- Reviewers never edit. The main session decides what to do with each finding.
- Which reviewers to run: any change to `api/`, `web/src/`, `infra/` or `.github/` gets `security-reviewer`; any change to tests or a new criterion gets `test-reviewer`; a new feature, a new dependency or a change to how data is stored gets `architecture-reviewer`.

## Definition of done

For a criterion: its named test passes in CI and the matching reviewers have
no open High finding.

For a milestone: all its criteria are done, the README status table is
updated, and any design decision made on the way has a note in
`docs/decisions/`.
