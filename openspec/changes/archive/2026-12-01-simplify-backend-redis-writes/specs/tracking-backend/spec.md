# Spec Delta

## Purpose

Defines the durable behavior of the tracking backend: public POST/PUT write contracts, SSE-only read with token authorization, Redis persistence semantics, TTL and error behavior, and the unit-test scope. This capability is the first OpenSpec specification for the project and incorporates the owner's revised decisions replacing the Lua-based atomic model.

## ADDED Requirements

### Requirement: Tracking creation is public and collision-safe
The POST /track endpoint SHALL be public, create a new tracking on every call (multiple tracks per order are allowed), generate server-side trackId (UUID v4) and trackToken (32 CSPRNG bytes, unpadded Base64Url, 43 characters), seed the initial snapshot with status `onTheWay` and version 1, and respond 201 with `{trackId, trackToken}` where the token never appears in the Location header.

#### Scenario: Valid creation
- **WHEN** a client POSTs a valid orderId, coordinates and targetAddress
- **THEN** the system responds 201 with a fresh trackId and 43-character Base64Url trackToken and the initial record is persisted with TTL

#### Scenario: Generated identifiers are unique
- **WHEN** a generated trackId or token hash collides with an existing record
- **THEN** the system regenerates the identifiers and never overwrites an existing track

### Requirement: PUT is a simple sequential upsert
The PUT /track/{trackId} endpoint SHALL be public and tokenless, resolve the token hash through `track:index:{trackId}`, read the current snapshot, apply business rules, upsert the snapshot with renewed TTL, and publish a trackId-only wake-up. It SHALL NOT use Lua scripts, transactions with conditions or concurrency guards; PUT-versus-PUT concurrency is an accepted last-write-wins risk given single-producer spacing.

#### Scenario: Tokenless position update
- **WHEN** a client PUTs valid coordinates for an active track without any token
- **THEN** the system updates the snapshot, increments the version, renews the TTL and responds 204

#### Scenario: Unknown track
- **WHEN** a client PUTs to a trackId with no index entry
- **THEN** the system responds 404 with `track_not_found` and never creates the track

### Requirement: SSE is the sole read interface with split token errors
The GET /track/{trackId}/events endpoint SHALL be the only tracking read interface. A missing or malformed trackToken SHALL return 400 before any Redis access; a nonexistent track or token-hash miss SHALL return 404 with `track_not_found`. The endpoint MUST NOT reveal which check failed beyond this 400/404 split.

#### Scenario: Malformed token
- **WHEN** a client opens the SSE endpoint with a token that is not 43-character Base64Url
- **THEN** the system responds 400 before accessing Redis

#### Scenario: Unknown track or wrong token
- **WHEN** a client opens the SSE endpoint with a valid-format token for a nonexistent track or a token whose hash has no snapshot
- **THEN** the system responds with the same 404 `track_not_found` problem details for either case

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
