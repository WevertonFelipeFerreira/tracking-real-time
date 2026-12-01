# Tracking Backend Specification

## Purpose

Defines the durable behavior of the tracking backend: public POST/PUT write contracts, SSE-only read with token authorization, Redis persistence semantics, TTL and error behavior, and the unit-test scope. This capability is the first OpenSpec specification for the project and incorporates the owner's revised decisions replacing the Lua-based atomic model.

## Requirements

### Requirement: Tracking creation is public and collision-safe

The POST /track endpoint SHALL be public, create a new tracking on every call (multiple tracks per order are allowed), generate server-side trackId (UUID v4) and trackToken (32 CSPRNG bytes, unpadded Base64Url, 43 characters), seed the initial snapshot with status `onTheWay` and version 1, and respond 201 with `{trackId, trackToken, status}` where the token never appears in the Location header.

#### Scenario: Valid creation
- **WHEN** a client POSTs a valid orderId, coordinates and targetAddress
- **THEN** the system responds 201 with a fresh trackId and 43-character Base64Url trackToken and `status` equal to `onTheWay`, and the initial record is persisted with TTL

#### Scenario: Generated identifiers are unique
- **WHEN** a generated trackId or token hash collides with an existing record
- **THEN** the system regenerates the identifiers and never overwrites an existing track

#### Scenario: HTTP creation request and response

- **WHEN** a producer creates a track
- **THEN** the request and response follow this contract.

Public. Each call creates new tracking (not idempotent by orderId; multiple tracks per order allowed). Server generates IDs. POST cannot overwrite another track. SET writes snapshot but creation must prevent collisions.
```json
{
  "orderId": "123e4567-e89b-42d3-a456-426614174000",
  "coordinates": {"time":"2026-11-25T13:50:22-03:00","latitude":-23.58828,"longitude":-46.64164},
  "targetAddress": {"latitude":-23.59000,"longitude":-46.65000}
}
```
201 Created:
```json
{"trackId":"6ea7f759-1fba-4d9b-b3b8-a1935191b902","trackToken":"<43-character-base64url-token>","status":"onTheWay"}
```
The response reports the server-assigned initial status `onTheWay`. The initial snapshot uses the same status and version 1. Create the snapshot and signal using the native Redis write sequence specified below. Do not include token in Location header. Producer may construct `/acompanhar-pedido/{trackId}?trackToken={trackToken}`. 400 validation, 413 size, 429 rate limit, 503 Redis unavailable. No orderId deduplication.

### Requirement: PUT is a simple sequential upsert

The PUT /track/{trackId} endpoint SHALL be public and tokenless, resolve the token hash through `track:index:{trackId}`, read the current snapshot, apply business rules, upsert the snapshot with renewed TTL, and publish a trackId-only wake-up. It SHALL NOT use Lua scripts, transactions with conditions or concurrency guards; PUT-versus-PUT concurrency is an accepted last-write-wins risk given single-producer spacing.

#### Scenario: Tokenless position update
- **WHEN** a client PUTs valid coordinates for an active track without any token
- **THEN** the system updates the snapshot, increments the version, renews the TTL and responds 204

#### Scenario: Unknown track
- **WHEN** a client PUTs to a trackId with no index entry
- **THEN** the system responds 404 with `track_not_found` and never creates the track

#### Scenario: HTTP updates and closure

- **WHEN** a producer updates or closes a track
- **THEN** the API applies these request and state rules.

Public; no identity authentication in this version. Neither accepts nor requires trackToken. Resolve hash using internal `track:index:{trackId}` and read the composite snapshot in the native Redis write sequence specified below. Missing/expired ID returns 404 track_not_found. Inconsistent index/snapshot returns 503 without mutation. No Authorization implementation now; production must validate courier identity and order entitlement. Never create missing tracking. `coordinates` optional only when `status` is `closed`; status optional and only accepted value is `closed`. Reject an empty update and any explicit null for `coordinates` or `status`.
```json
{"coordinates":{"time":"2026-11-25T13:51:22-03:00","latitude":-23.589,"longitude":-46.642}}
```
Closure: `{"status":"closed"}` or with valid coordinates. Response 204 No Content. Never change orderId or targetAddress. While active: older timestamp => 409 stale_coordinates; equal timestamp and same position => no-op 204 without TTL renewal; equal timestamp and different position => 409 coordinate_conflict. Closure with stale/conflicting coordinates => 409 without changes; closure without coordinates always allowed while active. Already closed: repeated closure without coordinates => idempotent 204 without TTL renewal; any other update => 409 track_closed. Missing/expired => 404. Other errors follow the HTTP representation and validation requirements. Document deliberate partial-update PUT semantics.

### Requirement: SSE is the sole read interface with split token errors

The GET /track/{trackId}/events endpoint SHALL be the only tracking read interface. A missing or malformed trackToken SHALL return 400 before any Redis access; a nonexistent track or token-hash miss SHALL return 404 with `track_not_found`. The endpoint MUST NOT reveal which check failed beyond this 400/404 split.

#### Scenario: Malformed token
- **WHEN** a client opens the SSE endpoint with a token that is not 43-character Base64Url
- **THEN** the system responds 400 before accessing Redis

#### Scenario: Unknown track or wrong token
- **WHEN** a client opens the SSE endpoint with a valid-format token for a nonexistent track or a token whose hash has no snapshot
- **THEN** the system responds with the same 404 `track_not_found` problem details for either case

#### Scenario: SSE handshake response

- **WHEN** a client connects to the event endpoint
- **THEN** the API validates the request and returns the matching handshake response below.

Sole tracking read interface. The request has no body. Validate request syntax before any Redis access: missing or malformed trackToken (not 43-character Base64Url) and malformed trackId return 400 validation. A well-formed token for a nonexistent ID or a token-hash miss, and expired tracking, return identical 404 track_not_found without revealing which check failed. Before headers: 400, 404, 429, 503 as applicable. On success: 200, Content-Type: text/event-stream, Cache-Control: no-store, no-transform, X-Accel-Buffering: no. No compression/buffering. Cancel on disconnect. Do not manually set Connection: keep-alive for HTTP/2.

### Requirement: Absolute shared expiry with renewal on effective mutation
All per-track Redis keys (snapshot, index, events) SHALL share the same absolute expiry computed from the server clock at write time, default 604800 seconds, and SHALL be renewed only on effective mutations; reads, no-op updates and SSE connections MUST NOT renew the TTL.

#### Scenario: TTL renewal on update
- **WHEN** a PUT performs an effective mutation
- **THEN** all three per-track keys receive a new identical absolute expiry

#### Scenario: No renewal on reads
- **WHEN** an SSE connection reads the snapshot or a PUT results in a no-op
- **THEN** the keys' expiry is unchanged

### Requirement: Unit-test-only verification scope

The backend SHALL be verified by unit tests only (validation, token generation format, state rules, projection, error mapping); Redis integration tests SHALL NOT be required, and Redis-dependent behavior SHALL be validated by manual smoke tests documented in the README.

#### Scenario: Unit suite covers business rules
- **WHEN** the backend test suite runs
- **THEN** it consists solely of unit tests covering validation, token format, state transitions, closed projection and error mapping without requiring a Redis instance

#### Scenario: Coverage and Redis smoke scope

- **WHEN** a backend change is verified
- **THEN** the unit suite and live smoke checks cover the behaviors below.

Unit tests only; no integration tests and no Testcontainers dependency. Coverage: validation (zero, extremes, NaN/string/null, timestamp offset/future), CSPRNG token format and generation, state rules (onTheWay -> closed, stale/equal/conflict, closed rejection), closed projection with explicit nulls, error mapping (400/404/409/413/429/503), version increments only on effective mutations and no TTL renewal on no-ops or reads. Redis-dependent behavior (SET NX creation, index resolution, shared absolute expiry, Pub/Sub wake-up, SSE loop) is verified by manual smoke tests against the running stack, documented in the README with their limits; do not claim unexecuted checks passed. Unit tests must run without Docker or a Redis instance; repository behavior is tested against a thin abstraction. Document commands/results in English.

### Requirement: Backend stack and boundaries

The API SHALL use the backend stack and deployment boundary described here.

#### Scenario: API container starts

- **WHEN** the API container starts
- **THEN** the non-root process serves the API on port 8080

#### Scenario: Runtime and service boundaries

- **WHEN** the backend is built or deployed
- **THEN** the runtime, dependencies, and hosting follow these constraints.

.NET 10 LTS, ASP.NET Core Minimal APIs, System.Text.Json camelCase, StackExchange.Redis, OpenAPI and xUnit. Use singleton IConnectionMultiplexer, DI, CancellationToken, DateTimeOffset and TimeProvider. Separate endpoints, DTOs/validation, domain service, Redis repository, SSE notifications and configuration. No MediatR, EF, CQRS or extra microservices. API does not serve frontend. Enable nullable reference types. Multi-stage non-root Dockerfile, port 8080. Follow [AGENTS.md](../../../AGENTS.md) English naming rules throughout.

### Requirement: HTTP representations, validation and errors

The API SHALL enforce the request formats and state rules described here.

#### Scenario: Invalid tracking input

- **WHEN** a write contains an unknown property or an invalid coordinate
- **THEN** the API returns a generic validation problem without reflecting the payload

#### Scenario: Input and response representation

- **WHEN** the API reads a request or returns a response
- **THEN** it uses the following representations, validation rules, and error model.

UTF-8 JSON, camelCase, GUID D format, JSON numbers (not strings). Reject unknown request properties, including status on POST. Errors use application/problem+json (RFC 9457): type, title, status, generic detail, stable code and errors when applicable; never echo token, URL or location. No stack traces. Cache-Control: no-store. Body limit 16 KiB.

- Nonempty UUID orderId/trackId; POST generates UUID v4 via Guid.NewGuid(). Token: RandomNumberGenerator.GetBytes(32), unpadded Base64Url, 43 ASCII characters A-Z a-z 0-9 _ -. Never use Random, timestamp or GUID as token.
- Finite latitude [-90,90], longitude [-180,180]; zero valid. ISO 8601 timestamp with explicit offset/Z; compare UTC instants. Maximum future skew 5 minutes using TimeProvider. No initial timestamp age limit; TTL uses server clock.
- DTOs distinguish missing/null/zero. Reject missing required values, duplicate critical properties and numeric strings. Status is case-sensitive.
- onTheWay -> closed only. Increasing integer version per effective mutation; no increment on no-op. Internal updatedAt/closedAt UTC.
- Default active TTL 604800 seconds, renewed on effective mutation; closed TTL 604800 seconds from closure. SSE never renews TTL. No history jobs.

### Requirement: Private storage model and native Redis writes

The backend SHALL store tracking records as private Redis snapshots and use the native commands below.

#### Scenario: Inconsistent data during PUT

- **WHEN** the index exists but points to a missing snapshot and is still present when checked
- **THEN** the API returns 503 without mutating the track

#### Scenario: Redis keys, write sequence, and failure handling

- **WHEN** the backend reads or mutates Redis data
- **THEN** it follows the key model and native command sequence below.

Standalone Redis, not Cluster. Use lowercase hexadecimal SHA-256 of token instead of raw token in key; never persist raw token.
```text
track:{trackId}:{tokenHash}   STRING JSON (complete private snapshot)
track:index:{trackId}         STRING (tokenHash only)
track:events:{trackId}        STREAM (latest signal only)
track:notify                  shared Pub/Sub channel
```
Braces denote placeholders, not literal braces; centralize key construction. Private snapshot: trackId, orderId, status, coordinates, targetAddress, version, createdAt, updatedAt, closedAt. Retain latest location and destination even after closure, never logical history. AOF/backups may retain earlier physical versions until rewrite/removal; do not promise forensic deletion. Consider deleting locations on closure in production.

SSE hashes supplied token and reads composite key directly; never bypass authorization through index. PUT resolves the index with a GET before reading the snapshot. Validate index as 64 lowercase hex characters before building snapshot key. All three keys share absolute expiry. Never return index. No user token in channels/streams. Authorize before stream access. Missing index => 404; existing index with missing snapshot => 404 if expired or 503 if inconsistent; never recreate.

No Lua scripts: all Redis access uses native StackExchange.Redis commands. Each command is individually atomic on the standalone server. Creation uses SET NX on snapshot and index with one absolute expiry (PXAT) computed from the server clock; collision on any NX regenerates ID/token and retries. PUT is a simple sequential flow: validate body in C# -> GET index -> GET snapshot -> apply business rules -> SET the snapshot and index with renewed PXAT -> XADD to the stream with MAXLEN = 1 (exact trim, version field only) -> PEXPIREAT the stream with the same expiry -> PUBLISH the trackId without location data. Use Redis server clock for expiry. Pass normalized UTC timestamps in comparable form; prefer fixed-width UTC strings or seconds plus fraction; never compare offsets lexicographically. Preserve serialization precision. All three keys receive the identical absolute expiry on every write. Return codes mapped to HTTP. Use noeviction and monitor memory.

Concurrency posture: single producer per order with approximately 10s between PUTs; concurrent PUTs on the same track are not guarded and resolve last-write-wins (one position may be silently lost). This is an accepted risk, documented in the README. A PUT racing key expiry may recreate a just-expired track in a negligible microsecond window; accepted for demo scope. Reconciliation covers a missed PUBLISH. An interruption between initial XADD and PEXPIREAT can leave a version-only stream key without expiry. Snapshot and index retention use PXAT on the SET commands. Treat exceptional partial failure as unavailable/inconsistent, not success; log without sensitive data.

### Requirement: Public snapshot projection

The SSE endpoint SHALL publish only the tracking projection described here.

#### Scenario: Closed snapshot

- **WHEN** a track closes or a client connects to a closed track
- **THEN** the projection contains explicit nulls for the coordinates and destination

#### Scenario: Public event representation

- **WHEN** a client receives a tracking event
- **THEN** the event has the following public shape.

```json
{
  "trackId":"6ea7f759-1fba-4d9b-b3b8-a1935191b902",
  "status":"onTheWay",
  "version":1,
  "coordinates":{"time":"2026-11-25T13:50:22-03:00","latitude":-23.58828,"longitude":-46.64164},
  "targetAddress":{"latitude":-23.59,"longitude":-46.65}
}
```
When closed, coordinates remains an object with time, latitude and longitude all null; targetAddress remains an object with latitude and longitude null. Serialize null fields explicitly. No orderId, token, internal timestamps or previous coordinates. Public projection is SSE-only; never serialize storage model directly.

### Requirement: SSE delivery and lifecycle

The API SHALL deliver current snapshots and manage SSE connections as specified below.

#### Scenario: Reconnect after a missed update

- **WHEN** a client reconnects with any Last-Event-ID
- **THEN** the stream starts with the latest snapshot and skips replay

#### Scenario: Event framing and connection handling

- **WHEN** a valid SSE connection opens
- **THEN** the backend manages it using the following stream lifecycle.

No consumer groups: each observer needs current state. Stream stores signal, not coordinates. Pub/Sub is a wake-up, not source of truth. One shared subscription per process (`track:notify`) in hosted service; local dispatcher by trackId with bounded capacity-one coalescing channels. No unbounded queues or Redis connection per SSE. Do not use XREAD BLOCK on multiplexed StackExchange.Redis connection. Nonblocking XREAD after cursor or XREVRANGE COUNT 1; stream version detects changes and GET snapshot is authoritative. No aggressive continuous polling.

1. Authorize, register local listener before definitive initial snapshot and revalidate after registration to avoid race. Expired => 404 before headers. Enforce connection limits.
2. Immediately emit current tracking snapshot. If closed, emit once and end. `id` is decimal version, `event: tracking`, compact JSON data, terminating blank line. Send `retry: 3000` initially. Flush each event.
3. On wake-up and every 5s reconciliation, read latest stream signal and snapshot if version changed or stream absent; verify snapshot existence every tick regardless. May read snapshot every tick for simplicity, but stream must participate in change detection. Coalesce and emit only higher versions. Intermediate versions intentionally skipped. Pub/Sub delivery not guaranteed. Snapshot version authoritative; never regress cursor.
4. Heartbeat `: heartbeat\n\n` every 15s of inactivity. Use HttpResponse.WriteAsync/FlushAsync for comments, retry and cancellation, or native .NET 10 SSE if all contract requirements met. Single writer per connection; heartbeat not a tracking event.
5. Reconnect ignores Last-Event-ID for replay; always sends latest snapshot even same version. Closed => sanitized snapshot and end. Expiry during connection => `event: tracking-not-found`, `data: {"code":"track_not_found"}`, then close. Redis failure after headers => close stream; client reconnects. Never send HTTP 404/503 after headers.
6. Disconnect, shutdown, 10s write timeout or failure => remove listener and release slot in finally. Cancel timers/tasks; bound observer memory. Restore subscription after Redis reconnect; reconciliation covers missed messages.

Wire example:
```text
retry: 3000

id: 2
event: tracking
data: {"trackId":"6ea7f759-1fba-4d9b-b3b8-a1935191b902","status":"onTheWay","version":2,"coordinates":{"time":"2026-11-25T13:51:22-03:00","latitude":-23.589,"longitude":-46.642},"targetAddress":{"latitude":-23.59,"longitude":-46.65}}

```

### Requirement: Backend security, health and configuration

The backend SHALL enforce local access limits, safe logging and the health and configuration rules below.

#### Scenario: Redis is unavailable

- **WHEN** the API receives requests for both health endpoints during a Redis outage
- **THEN** liveness stays independent and readiness returns 503

#### Scenario: Logging, limits and environment settings

- **WHEN** the API starts or handles requests
- **THEN** it applies the configuration, security, and observability rules below.

- Same-origin Nginx; no wildcard CORS. Never log query, body, full URL, route values or Redis keys. Structured English logs with method, route template, code, duration, random correlation ID. Disable query/body HTTP logging and review framework/infra defaults. No token in errors or Redis command tracing.
- Trusted IP rate limits: POST 30/min, PUT 120/min, SSE handshake 30/min; 429 Retry-After. Concurrent SSE 10/IP, 20/trackId, 200/process. Hold slots until close; no queues. Bound IP partitions or clean periodically. Trust only configured proxy. Local limits not distributed.
- `/health/live` independent of Redis; `/health/ready` checks Redis with 2s timeout, returns 503 on failure; no config disclosure. OpenAPI in Development only, no real tokens. Accept specified content types only.
- Configuration keys: `Redis:ConnectionString` (`Redis__ConnectionString`), `Tracking:ActiveTtlSeconds`, `Tracking:ClosedTtlSeconds`, `Tracking:ReconcileSeconds`, `Tracking:HeartbeatSeconds`, `Tracking:WriteTimeoutSeconds`, `Tracking:MaxFutureSkewSeconds`, `Tracking:MaxSseGlobal`, `Tracking:MaxSsePerIp`, `Tracking:MaxSsePerTrack`, `Tracking:PostPerMinute`, `Tracking:PutPerMinute`, `Tracking:SsePerMinute`, `Tracking:TrustedProxy` (the exact Nginx address in Compose). Defaults above; validate positive/coherent values at startup. Heartbeats must fit within the frontend inactivity window of 45s. Redis command timeout 3s. Document actual proxy configuration. Avoid retrying non-idempotent mutations. No hardcoded credentials. Token authorizes SSE only; public PUT is deliberately insecure for local portfolio; production requires courier authentication and order authorization.

## References

- https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/responses?view=aspnetcore-10.0
- https://redis.io/docs/latest/commands/xread/
- https://redis.io/docs/latest/develop/data-types/streams/
- https://redis.io/docs/latest/develop/use-cases/streaming/
