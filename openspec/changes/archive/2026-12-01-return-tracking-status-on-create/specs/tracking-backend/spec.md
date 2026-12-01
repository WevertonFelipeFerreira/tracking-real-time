# Spec Delta

## MODIFIED Requirements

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
