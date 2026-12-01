# Proposal

## Why

The backend and frontend need a single local entry point: a private Redis, an unpublished API and one Nginx-published loopback port serving the page and proxying the API, including SSE without buffering. This change packages the implemented components with Docker Compose.

## What Changes

- Add `docker-compose.yml` with three pinned services: Redis 8 (standalone, AOF everysec, noeviction, named volume), backend (existing Dockerfile) and frontend Nginx.
- Publish only the frontend on `127.0.0.1:${FRONTEND_PORT}` (default 8080); no API or Redis ports published.
- Add Nginx configuration: `/acompanhar-pedido/` static serving, `/api/` proxy stripping the prefix, SSE-safe proxying (HTTP/1.1, buffering off, read timeout above the heartbeat).
- Add `.env.example` (no real credentials), `.gitignore`, smoke tests under `tests/smoke/` and the operational README section.

## Capabilities

### New Capabilities

- `tracking-infrastructure`: Durable requirements for the local stack: topology, proxy behavior, persistence, health checks and smoke validation.

### Modified Capabilities

<!-- None. -->

## Impact

- Requires backend (`backend/Tracking.Api`) and frontend (`frontend/`) implementations to exist first; this change must be applied after them.
- No application code changes expected; integration issues are resolved without changing frozen contracts.
