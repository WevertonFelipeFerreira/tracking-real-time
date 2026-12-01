# Tracking Frontend Specification

## Purpose

Defines the durable behavior of the static tracking page: URL and token validation, the SSE-only data flow, map and marker behavior, session lifecycle and token privacy guarantees.

## Requirements

### Requirement: The page validates its route before any request

The tracking page served at `/acompanhar-pedido/{trackId}?trackToken=...` SHALL validate the trackId as a GUID D format and the token as exactly 43 ASCII Base64Url characters before issuing tracking requests; missing or invalid values SHALL show the tracking-not-found state without opening the event stream or map.

#### Scenario: Valid link
- **WHEN** a user opens the tracking link with a valid UUID and token
- **THEN** the page starts the tracking stream

#### Scenario: Invalid link
- **WHEN** the trackId is not a GUID or the token is missing or malformed
- **THEN** the page shows tracking not found without requesting tracking data or map tiles

#### Scenario: Access through the public tracking link

- **WHEN** a browser loads a tracking link
- **THEN** the frontend applies the following route, token, and origin rules.

`/acompanhar-pedido/{trackId}?trackToken=...`. Validate UUID and 43-character Base64Url token; missing/invalid => tracking not found without an SSE or tile request. Never persist token in cookies, localStorage, sessionStorage or analytics. Use page memory and original URL; never transmit token to tiles or third parties. Referrer-Policy: no-referrer. Use encodeURIComponent for parameters. Same-origin API with `/api` proxy prefix (backend receives `/track/...`). No create/update interface in frontend.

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

### Requirement: Frontend stack and deliverables

The tracking page SHALL use the specified local, responsive frontend stack and deliverables.

#### Scenario: Loading from the local stack

- **WHEN** the frontend starts in a browser
- **THEN** it uses local scripts, styles and Leaflet assets

#### Scenario: Local assets and verification

- **WHEN** the frontend is built and tested
- **THEN** the stack, deliverables, and checks meet the following requirements.

Single responsive page using HTML5, CSS and JavaScript ES modules, Leaflet 1.9.4 (local assets including icons), OpenStreetMap tiles and Nginx. No Angular, Node runtime, authentication, browser geolocation, calculated routes or history. Pin dependencies and preserve licenses. UI copy remains pt-BR; all source identifiers, comments, test descriptions and technical documentation must be English per [AGENTS.md](../../../AGENTS.md). the [Tracking Backend specification](../tracking-backend/spec.md) is the normative contract.

`connectTrackingStream`, `parseSseEvents`, `applyTrackingSnapshot`, `updateTrackingMarker`, `scheduleReconnect`, `disposeTrackingMap`, `tracking-status`, `connection-indicator`. These are illustrative, not required abstractions. Do not translate the existing public route or pt-BR UI copy.

`index.html`, `styles.css`, `app.js`, Leaflet assets, Dockerfile, Nginx configuration coordinated with the [Tracking Infrastructure specification](../tracking-infrastructure/spec.md) and English execution/configuration README. Test with mocks and actual browser where available: invalid link, 404, active state, two updates, zero coordinates, out-of-order versions, interrupted SSE/reconnect, UTF-8/CRLF fragmentation, multiline data, heartbeat, EOF, buffer limit, absence of REST GET, 429/503, initial and live closure, expiry, tile failure, mobile, no token transmitted to third parties and no duplicate connections. Use Playwright or equivalent as development dependency only; report actual execution. Never change backend contract unilaterally.

### Requirement: Stream parsing and reconnect behavior

The page SHALL apply the stream consumption and reconnection rules below.

#### Scenario: Transient stream interruption

- **WHEN** a network failure interrupts an active stream
- **THEN** the client marks the last position stale, reconnects with backoff, and converges to the latest valid snapshot

#### Scenario: Parser and session rules

- **WHEN** a browser opens or resumes a tracking session
- **THEN** the client applies the following stream and reconnect rules.

1. Display loading and open only `fetch` GET `/api/track/{trackId}/events?trackToken=...` with Accept: text/event-stream, cache no-store, AbortController and 10s handshake/first-snapshot timeout. Use fetch to read the HTTP status. Stop and show tracking not found for 400 or 404. Show unavailable and reconnect for 429, 503 or network failure. Show a generic error for other HTTP failures. Validate Content-Type before consumption. SSE is the only data source.
2. Consume Response.body through ReadableStream and streaming TextDecoder. SSE parser must support arbitrary UTF-8/line fragmentation, CRLF/LF/CR, comments, event/id/retry fields and multiline data. Dispatch only after blank line. Limit buffer/event to 64 KiB; abort violations. Prefer a small pinned, tested library or tested local parser. No history. First `tracking` event must be current snapshot. onTheWay => create map and two markers, display “A caminho”, local last-update time and connection indicator. closed => “Seu pedido chegou!” without map; clear references and abort reading; never reconnect.
3. Subsequent tracking events: validate shape, ID, status, version and finite coordinates. Ignore lower versions; equal confirms connection; higher moves marker with setLatLng. Valid closed event ends session, cancels reader/timers, removes map/markers and clears snapshot references. Never render null as zero.
4. `tracking-not-found` => end, clear map and show not found. Unexpected EOF, timeout, network error or invalid stream => abort prior attempt and reconnect directly to same SSE endpoint with backoff 3, 6, 12, 24, max 30s plus small jitter; respect Retry-After. Reset backoff on valid snapshot. Heartbeats count as activity; inactivity timeout 45s. Never two concurrent connections. Retain displayed position only during transient failure, marking it stale; reconnect receives current snapshot without replay. Clean up on pagehide and restart on restored pageshow; use session generation to prevent old callbacks. Never reconnect after closed or 404.
5. Tile failure is not tracking not found: display warning and preserve status. No REST coordinate polling; SSE is the sole read interface.

### Requirement: Map layout, accessibility and tile requests

The page SHALL provide the map and accessible controls described below.

#### Scenario: Map updates after manual navigation

- **WHEN** a viewer pans or zooms and a newer tracking event arrives
- **THEN** the courier marker moves without resetting the viewport, and the recenter control remains available

#### Scenario: Map and tile rendering rules

- **WHEN** a valid active snapshot reaches the tracking page
- **THEN** the frontend renders the map and requests tiles as described below.

Leaflet with two visually distinct markers, accessible legend and initial fitBounds with maxZoom 16; coincident points use zoom 16. Updates must not force zoom/pan after manual interaction; provide “Centralizar pedido” button. No trail or line implying a route. Visible `© OpenStreetMap contributors` attribution with official link. Use https://tile.openstreetmap.org/{z}/{x}/{y}.png only for low-volume interactive viewing; no prefetch, offline downloading or cache/policy bypass. Use Leaflet's origin-only referrer for tile images under the default no-referrer page policy. Keep the URL intact for reload. The tile host receives only the page origin. Verify the provider policy before delivery and document limitations. Mobile-first, responsive map height, textual status independent of map, aria-live status and keyboard-accessible controls. No innerHTML with external data; use textContent. Local CSS/JS, restrictive Leaflet-compatible CSP, no eval or inline scripts.
