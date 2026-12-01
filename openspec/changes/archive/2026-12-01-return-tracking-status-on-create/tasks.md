# Tasks

## 1. Implementation and verification

- [x] 1.1 Add the initial status to the creation response and its OpenAPI schema. Update the README.
- [x] 1.2 Add regression assertions for the POST response and exercise the live stack.

## Verification

- `dotnet test backend/Tracking.slnx -c Release` passed 74 tests. The generated Development OpenAPI describes `status` as a required string on the POST 201 response.
- `node --test tests/smoke/api.test.mjs` verified the live POST response through Nginx. The optional Redis expiry scenario was skipped in this run.
