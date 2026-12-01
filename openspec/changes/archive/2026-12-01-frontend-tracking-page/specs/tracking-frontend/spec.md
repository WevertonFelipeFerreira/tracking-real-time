# Spec Delta

## Purpose

Defines the durable behavior of the static tracking page: URL and token validation, the SSE-only data flow, map and marker behavior, session lifecycle and token privacy guarantees.

## ADDED Requirements

### Requirement: The page validates its route before any request
The tracking page served at `/acompanhar-pedido/{trackId}?trackToken=...` SHALL validate the trackId as a GUID D format and the token as exactly 43 ASCII Base64Url characters before issuing tracking requests; missing or invalid values SHALL show the tracking-not-found state without opening the event stream or map.

#### Scenario: Valid link
- **WHEN** a user opens the tracking link with a valid UUID and token
- **THEN** the page starts the tracking stream

#### Scenario: Invalid link
- **WHEN** the trackId is not a GUID or the token is missing or malformed
- **THEN** the page shows tracking not found without requesting tracking data or map tiles

### Requirement: SSE is the sole data source
The page SHALL consume `GET /api/track/{trackId}/events?trackToken=...` through fetch with `Accept: text/event-stream`, cache no-store, an AbortController and a 10-second handshake timeout, validating Content-Type before consumption. The page MUST NOT poll REST endpoints for coordinates and MUST NOT use native EventSource.

#### Scenario: First tracking event
- **WHEN** the stream opens successfully
- **THEN** the first `tracking` event carries the current snapshot

#### Scenario: No REST polling
- **WHEN** the page runs
- **THEN** no REST GET for a snapshot or coordinates is issued

### Requirement: Tracking events drive the map
On each `tracking` event the page SHALL validate shape, id, status, version and finite coordinates; ignore lower versions, confirm connection on equal versions, and move the marker with setLatLng on higher versions. Coordinates 0 are valid and must render as 0.

#### Scenario: Out-of-order versions
- **WHEN** a lower version arrives after a higher one
- **THEN** the displayed position does not regress

#### Scenario: Zero coordinates
- **WHEN** a coordinate is 0
- **THEN** it renders as 0, not as null

### Requirement: Closure and expiry end the session permanently
On a valid closed event the page SHALL show "Seu pedido chegou!", cancel readers and timers, remove the map and markers, and never reconnect. On `tracking-not-found` the page ends, clears the map and shows not found.

#### Scenario: Live closure
- **WHEN** the tracking is closed while the page is open
- **THEN** the map is removed, the success message shows, and no reconnection happens

#### Scenario: Expiry during connection
- **WHEN** the stream emits `tracking-not-found`
- **THEN** the session ends with the not-found state

### Requirement: The trackToken never leaves the page
The tracking token SHALL be kept only in page memory for the SSE request; it MUST NOT be stored in cookies, localStorage or sessionStorage, nor sent to any third party, and the page must not reconnect on token failures (400 or 404).

#### Scenario: Token stays local
- **WHEN** the tracking session runs
- **THEN** no storage or third-party request contains the token
