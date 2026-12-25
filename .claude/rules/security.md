---
paths:
  - "api/**"
  - "web/src/**"
  - "web/nginx/**"
  - "infra/**"
  - ".github/**"
  - "docker-compose.yml"
---

# Security rules

- **Staff identity comes from the cookie only.** The shop for a staff request is never read from the URL, query or body.
- **Cookies** are `HttpOnly`, `Secure` outside development and `SameSite=Strict`. Unauthenticated API calls answer `401` Problem Details, never a redirect.
- **Passwords** are hashed with PBKDF2 and a per-user salt and compared in constant time. Login failures all answer `invalid_credentials`, whichever part was wrong.
- **Personal data.** Customer phone numbers appear only in staff responses. Never in public responses, logs, events for other shops or error bodies.
- **Rate limiting** on public writes is keyed on the client address that the edge proxy sets, not on a header the client controls.
- **The API is not public.** In Azure only the web container has ingress; the API is internal.
- **CI signs in to Azure with OIDC.** No cloud credentials stored as GitHub secrets.
- **No secret in the repository**, in logs or in CI output. Generated passwords stay in git-ignored local files.
