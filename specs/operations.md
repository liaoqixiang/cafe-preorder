# Operations

What it takes to run the app and to support it: knowing when it is healthy,
tracing one customer's failed request through the logs, starting it with one
command, and never shipping a secret.

## Behaviour

- `/healthz` answers while the process is up. `/readyz` also checks the database.
- Every error is Problem Details with a code from `api-contract.md` and a correlation id. The same id is on the response header and in every log line for that request.
- `docker compose up` starts the database, API and web app with a seeded demo shop.
- Every pull request runs the API tests, web unit tests, end-to-end tests and a secret scan, and all must pass to merge into `main`.
- Configuration comes from the environment. `.env.example` lists every variable with a placeholder.
- Staff stay signed in across restarts, scale-to-zero, new revisions and replicas: the key ring that encrypts the cookie is kept in PostgreSQL (added after the architecture review, finding M-1).
- Each API replica uses at most 20 database connections (`Database:MaxPoolSize`), so replicas × pool stays under the server's limit.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-24 | `/readyz` fails when the database is unreachable; `/healthz` still succeeds. | `Health_ReadyFailsWhenDatabaseDown` |
| AC-25 | Every error response is Problem Details with one of the listed codes, and every response carries a correlation id that also appears in the logs for that request. | `Errors_UseProblemDetailsWithCode` |
| AC-26 | `docker compose up` starts the database, API and web app with a seeded demo shop. | checked by the CI smoke job |
| AC-27 | CI runs build, API tests, web unit tests and end-to-end tests on every pull request, and all must pass to merge. | the workflow itself |
| AC-28 | No secret is committed. Configuration comes from the environment, and `.env.example` lists every variable. | secret scan in CI |
| AC-31 | A staff cookie issued by one API instance is accepted by another on the same database, and the key that encrypts it is stored in the database. | `StaffSession_SurvivesRestartAndReplicas` |
