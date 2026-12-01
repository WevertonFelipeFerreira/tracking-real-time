# Proposal

## Why

The backend specification currently mandates Lua scripts, full transactional atomicity and an extensive Testcontainers integration suite for what is, in reality, a single-producer demo workload (~10 seconds between PUTs per track). This change simplifies the Redis access model to native StackExchange.Redis commands, documents concurrency as an accepted non-issue, splits SSE token errors (400 malformed vs 404 unknown) for better debuggability, and reduces the required test suite to unit tests only.

## What Changes

- **BREAKING** Replace the Lua-script atomic write model with native commands:
  - POST: `SET NX` for snapshot and index with absolute `PXAT` expiry, `XADD` (MAXLEN 1) for the stream; collision on `NX` regenerates ID/token.
  - PUT: simple sequential flow — validate body → GET index → GET snapshot → apply business rules → `SET` snapshot (PXAT renewed) → `PUBLISH` wake-up. No transactions, no conditions, no Lua.
- **BREAKING** SSE token errors: missing/malformed token returns 400; nonexistent track or token-hash miss returns 404 `track_not_found`. The "identical 404 for all token failures" rule is replaced.
- Absolute `PXAT`/`EXPIREAT` expiry (default 604800s / 7 days) applied to all three per-track keys, renewed only on effective mutation.
- Concurrency between PUTs documented as an accepted risk (single producer, ~10s spacing, last-write-wins). PUT vs SSE races remain safe because each Redis command is individually atomic.
- **BREAKING** Test strategy: Testcontainers.Redis integration matrix removed; unit tests only. Redis behavior is verified by manual smoke tests documented in the README.

## Capabilities

### New Capabilities

- `tracking-backend`: Durable requirements for the tracking HTTP surface and Redis persistence: public POST/PUT contracts, SSE-only read with token authorization, Redis key model, TTL semantics, error codes, validation rules and unit-test scope. This is the first OpenSpec capability for the project.

### Modified Capabilities

<!-- None: no OpenSpec capabilities exist yet. -->

## Impact

- The owner approved updates to backend SSE errors, Redis writes and required tests.
- Backend implementation: `ITrackingRepository`/`RedisTrackingRepository` uses `SET NX/SET/EXPIREAT/PUBLISH` instead of Lua; `TrackingNotificationService` SSE handshake returns 400 for malformed tokens.
- Tests: `backend/Tracking.Tests` unit-only; no Testcontainers dependency.
- Infrastructure/frontend: no contract changes beyond the SSE 400 status (frontend must treat 400 as "invalid link", not reconnect).
