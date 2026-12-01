# Tasks

## 1. Specification document update

- [x] 1.1 Update the Redis write requirements: replace the Lua atomic-writes model with the native-command model (SET NX creation with PXAT, sequential PUT with GET index → GET snapshot → SET snapshot → PUBLISH, absolute shared expiry, last-write-wins documented as accepted risk) and verify the revised text matches design.md decisions
- [x] 1.2 Update the HTTP and SSE requirements: missing/malformed trackToken on SSE returns 400 before Redis access; unknown track or hash miss returns 404 track_not_found; malformed trackId returns 400; verify the SSE flow text no longer claims identical 404 for all token failures
- [x] 1.3 Update the backend test requirements: replace the Testcontainers.Redis integration matrix with the unit-test-only scope and a pointer to manual smoke tests in the README; verify no integration-test requirements remain

## 2. Backend implementation

- [x] 2.1 Implement creation flow with SET NX on snapshot and index (absolute PXAT expiry, collision-regenerate on NX failure) and XADD MAXLEN 1 for the stream; verify POST unit tests cover collision-safe generation
- [x] 2.2 Implement PUT as sequential flow (index lookup, snapshot read, business-rule validation, snapshot SET with renewed PXAT, PUBLISH track:notify) with no Lua, no transactions with conditions and no retry logic; verify PUT unit tests cover 204/404/409 mapping and no-op without TTL renewal
- [x] 2.3 Implement SSE handshake validation: malformed/missing token returns 400 before any Redis access; track or hash miss returns 404; verify unit tests assert the 400/404 split and that no existence information is disclosed
- [x] 2.4 Ensure unit-test suite is Redis-free (repository behavior tested against a thin abstraction; no Testcontainers dependency in backend/Tracking.Tests); verify `dotnet test` passes without Docker

## 3. Documentation and verification

- [x] 3.1 Document in README the accepted concurrency posture (last-write-wins, ~10s producer spacing), the 400/404 token error split, the manual smoke procedure for Redis-dependent behavior and its limits; verify the documented commands are accurate
- [x] 3.2 Run the full unit suite and a manual smoke against the running stack (POST → SSE with correct/missing/malformed token → PUT updates → close) and record actual commands and results in the change report; do not claim unexecuted checks passed

## Verification

- `dotnet test backend/Tracking.slnx -c Release` passed 73 tests with the Redis-free test configuration.
- With `TRACKING_SMOKE_PROJECT=tracking-system`, `node --test tests/smoke/api.test.mjs` passed both scenarios against Docker Redis 8 through Nginx. It verified POST, correct and rejected SSE handshakes, tokenless PUT, conflict and closure, shared expiry, live expiry, recovery, and persistence.
