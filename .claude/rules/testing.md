---
paths:
  - "tests/**"
  - "web/e2e/**"
  - "web/src/**/*.test.ts"
  - "web/src/**/*.test.tsx"
---

# Testing rules

- **Each acceptance criterion has the test its spec names**, with that exact name. A new test fails before the change, for the right reason, and passes after it.
- **Real PostgreSQL** through Testcontainers. Never the EF in-memory provider or SQLite: locking, constraints and concurrency behave differently there, and those are what this project is about.
- **Through the real HTTP pipeline.** API tests call endpoints with `WebApplicationFactory`, not services directly, unless the criterion is about a background component.
- **Time is controlled.** Use `ManualClock` (the test `TimeProvider`). No `Thread.Sleep` or `Task.Delay` to wait for time to pass.
- **Concurrency is genuine.** AC-08 and AC-14 style tests fire requests in parallel on separate connections and check the final database state, not only the responses.
- **Tests are independent.** Each test creates its own shop, slot or key, so order and parallel runs do not matter.
- **Every test can fail.** Assert on outcomes, not on mocks. A test is checked by breaking the code it protects and watching it fail.
- **End-to-end tests use the real API** from Docker Compose with the seeded shop. No mocked network.
