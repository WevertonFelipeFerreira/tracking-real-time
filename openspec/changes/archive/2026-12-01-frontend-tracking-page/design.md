# Design

## Context

The backend contract defines the SSE wire format, the 400/404 split for the handshake, and the closure projection. No framework, no Node runtime; the page is served by Nginx from `frontend/`.

## Goals / Non-Goals

**Goals:**
- Single-page vanilla implementation (`index.html`, `styles.css`, `app.js`) with local Leaflet 1.9.4 assets.
- Robust hand-rolled SSE parser and fetch-based streaming, unit-testable in isolation.
- Accessibility: aria-live status, keyboard-accessible controls, textual status independent of the map.

**Non-Goals:**
- No build tooling, package manager or framework runtime.
- No browser geolocation, routes or history.

## Decisions

- **fetch over native EventSource.** fetch exposes the HTTP status code, required to distinguish 400/404 (no reconnect) from 429/503 (reconnect). Parsing uses ReadableStream + TextDecoder with a buffer capped at 64 KiB.
- **Backoff table** 3, 6, 12, 24 capped at 30s plus jitter; Retry-After respected; reset on valid snapshot; session generation invalidates stale callbacks; single connection enforced.
- **Leaflet assets vendored locally** (including marker icon PNGs, a classic Leaflet pitfall) to avoid third-party requests that could leak URLs.
- **UI copy in pt-BR** ("A caminho", "Seu pedido chegou!"), all identifiers and comments in English, preserving the public route verbatim.
- **CSP.** Scripts and styles come from the same origin, and fetch connects to the same origin. Images can use local assets, the OSM tile host, and Leaflet's embedded blank image for tile cancellation. Only tile images send an origin-only referrer.

## Risks / Trade-offs

- [Hand-rolled parser edge cases (UTF-8 splits, CRLF/CR, multiline data)] → dedicated unit tests for fragmentation cases
- [Tile host availability] → tile failure is a warning, never treated as tracking-not-found
- [Manual browser verification only] → Playwright optional later; report actual executions only
