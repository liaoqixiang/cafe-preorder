---
paths:
  - "web/**"
---

# Front-end rules

- **TypeScript strict.** No `any`, no `@ts-ignore`, no non-null `!` to silence the compiler.
- **One typed API client** in `web/src/api/`. Components do not call `fetch` directly. Types match `specs/api-contract.md`.
- **Idempotency.** Every request that creates something sends an `Idempotency-Key` generated once per user intent and reused on retry.
- **Errors by code.** Branch on the Problem Details `code`, never on message text. `slot_full` and `stale_version` give the user a way forward, not just an error.
- **Server state lives in one place.** After `stale_version`, show the order the server returned.
- **Mobile first.** The customer flow works at 360 px wide and with the keyboard alone.
- **Accessibility is part of done:** real buttons and labels, visible focus, status changes announced, no serious or critical axe violations.
- **Money** arrives as integer cents. Format for display only.
- **Times** arrive in UTC. Show them in the shop's time zone from the API, not the browser's.
- Never render server text with `dangerouslySetInnerHTML`. Never store credentials or session data in `localStorage`.
