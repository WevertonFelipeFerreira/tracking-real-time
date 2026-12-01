# Design

## Context

The original backend requirements prescribed versioned Lua scripts for all Redis writes (validate + mutate + TTL + XADD in one script) and a Testcontainers.Redis integration suite. The owner has decided to simplify: native StackExchange.Redis commands only, no Lua, sequential PUT with no concurrency guards (single producer, ~10s between PUTs), 400 for malformed SSE tokens, and unit tests only. See proposal.md.

## Goals / Non-Goals

**Goals:**
- Replace the Lua atomic-write model with native Redis commands via StackExchange.Redis.
- Keep observable behavior: public POST/PUT, SSE-only read, 409 rules, version discipline, shared TTL.
- Document the accepted concurrency posture explicitly instead of guarding it.
- Reduce the test suite to unit tests; move Redis-behavior verification to manual smoke tests.

**Non-Goals:**
- Changing the frontend contract except the SSE 400 status for malformed tokens.
- Adding any new feature, authentication, or read interface.
- Changes to infrastructure or frontend behavior.

## Decisions

- **Native commands over Lua.** POST uses `SET NX` (snapshot and index) with absolute `PXAT`; collision on any `NX` regenerates ID/token and retries. PUT uses GET index → GET snapshot → validate in C# → `SET` snapshot (PXAT renewed) → `PUBLISH track:notify`. Alternative considered: keep Lua for a single atomic step — rejected as unnecessary for single-producer traffic and the hardest-to-test surface.
- **Absolute expiry (`PXAT`/`EXPIREAT`) computed once per write.** All three per-track keys receive the identical absolute timestamp, eliminating relative-TTL drift between keys. Alternative considered: three relative `PX 604800000` calls — rejected, keys would expire milliseconds apart.
- **PUT writes without MULTI/EXEC.** Each Redis command is individually atomic; the accepted last-write-wins posture makes transactional grouping unnecessary. The wake-up `PUBLISH` after the snapshot `SET` means a worst-case crash between SET and PUBLISH is recovered by the SSE 5s reconciliation loop.
- **PUT still reads the current snapshot.** Required for business rules (version increment, 409 stale/conflict, closed-track rejection), not for concurrency. A delayed retry revalidates against fresh state, so idempotency-by-position survives.
- **400 for malformed/missing token, 404 for unknown track or hash miss.** Decided before any Redis access, so it leaks no track existence. Applies to malformed trackId (400) for consistency.
- **Unit tests only.** Testcontainers dependency dropped; README documents the manual smoke procedure against the running Compose stack.

## Risks / Trade-offs

- [Concurrent PUTs on the same track lose one position silently] → Accepted: single producer per order, ~10s spacing; documented in the README.
- [PUT racing key expiry could recreate a just-expired track] → Negligible microsecond window; documented as accepted for demo scope.
- [Crash between snapshot SET and PUBLISH delays clients] → Bounded by the SSE 5s reconciliation loop; no correctness impact.
- [400/404 split is a weaker enumeration posture than uniform 404] → 400 is decided by request syntax only; no existence information is disclosed.
- [No integration tests] → Redis-dependent behaviors verified manually; README records the smoke steps and their limits.
