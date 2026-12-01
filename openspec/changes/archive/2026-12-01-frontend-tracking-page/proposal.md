# Proposal

## Why

The tracking link `/acompanhar-pedido/{trackId}?trackToken=...` must render a live map where the courier marker moves in real time across browsers without reload. This change plans its implementation as a static page served by Nginx.

## What Changes

- Add a single responsive page (`index.html`, `styles.css`, `app.js`) using vanilla HTML5/CSS/JavaScript ES modules.
- Add local Leaflet 1.9.4 assets (JS, CSS, marker icons) to avoid CDN calls.
- Implement a fetch-based SSE client with a hand-rolled parser (no native EventSource) reading `GET /api/track/{trackId}/events?trackToken=...`.
- Add reconnection with backoff 3, 6, 12, 24 capped at 30s plus jitter, inactivity timeout of 45s counting heartbeats.
- Add container image (Dockerfile) and Nginx configuration coordinated with the infrastructure change.
- **BREAKING** Treat HTTP 400 from the SSE handshake as "invalid link" (no reconnect) alongside 404, reflecting the revised backend error split.

## Capabilities

### New Capabilities

- `tracking-frontend`: Durable requirements for the tracking page: route validation, SSE-only reads, map behavior, session lifecycle and token privacy.

### Modified Capabilities

<!-- None. -->

## Impact

- New `frontend/` directory served by Nginx with an `/api` reverse proxy to the backend.
- The 400 handling follows the approved backend contract.
