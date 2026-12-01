# Tasks

## 1. Page skeleton and assets

- [x] 1.1 Create `frontend/index.html` with the public route semantics, pt-BR copy, accessible status region (aria-live) and no inline scripts; verify the file references only local assets
- [x] 1.2 Create `frontend/styles.css` (mobile-first, responsive map height, connection indicator and legend styles); verify visual states exist for loading, active, stale, closed and not-found
- [x] 1.3 Vendor Leaflet 1.9.4 JS/CSS and marker icon assets under `frontend/vendor/leaflet/` with license notices preserved; verify no CDN URLs remain in the page

## 2. Streaming client and parser

- [x] 2.1 Implement `app.js` route validation (UUID D + 43-char Base64Url) and the fetch-based SSE client with AbortController, 10s handshake timeout and Content-Type validation; verify unit tests cover invalid-link behavior with no requests
- [x] 2.2 Implement the streaming SSE parser (UTF-8 fragmentation, CRLF/LF/CR, comments, event/id/retry fields, multiline data, 64 KiB buffer limit); verify parser unit tests pass for all fragmentation cases
- [x] 2.3 Implement event application (version discipline, marker movement, zero coordinates, closed projection) and session lifecycle (terminal states, pagehide/pageshow, single connection, cleanup); verify unit tests cover regression protection and terminal states

## 3. Reconnection and resilience

- [x] 3.1 Implement the backoff scheduler (3/6/12/24 max 30s plus jitter, Retry-After respect, reset on valid snapshot, 45s inactivity timeout counting heartbeats); verify unit tests cover backoff progression and reset
- [x] 3.2 Implement map initialization (two distinct markers, fitBounds maxZoom 16, "Centralizar pedido" control, no zoom/pan resets after manual interaction) and disposal; verify manual browser check notes each behavior

## 4. Verification

- [x] 4.1 Run the frontend unit suite (`dotnet`-independent, e.g. Node test runner or browser-based) and record actual results; verify no CDN or third-party requests occur with the token
- [x] 4.2 Validate against the running backend (invalid link, 404, active updates, two updates, closure live and initial, expiry, 429/503) through the proxy; record actual commands/results or report the environment blocker

## Verification

- `node --test frontend/tests/*.test.mjs` passed 17 tests, including split CRLF byte limits and reconnect behavior.
- With `TRACKING_SMOKE_PROJECT=tracking-system`, `node --test tests/smoke/browser.test.mjs` passed both scenarios in Edge through Nginx. It covered desktop and mobile updates, reconnect, invalid and missing tracks, live and initial closure, a live 429, a live 503 with recovery, and expiry. Tile requests were intercepted to confirm origin-only referrers and tile failure behavior.
