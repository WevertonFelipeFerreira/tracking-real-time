# Tracking Infrastructure Specification

## Purpose

Defines the durable requirements of the local Docker Compose stack: service topology, network isolation, proxy behavior for page and SSE, Redis persistence and the smoke validation of the whole flow.

## Requirements

### Requirement: Single loopback entry point

The tracking application SHALL have one loopback entry point at `127.0.0.1:${FRONTEND_PORT}` (default 8080). The stack SHALL run Redis, the backend, Nginx, and Redis Insight on a private Compose network. Redis Insight uses a separate loopback port for local administration. The API and Redis ports MUST NOT be published. Images MUST use pinned versions.

#### Scenario: Stack up
- **WHEN** `docker compose up --build` runs
- **THEN** the page is reachable through Nginx, Redis Insight is reachable on its separate loopback port, and the API and Redis ports are unpublished

#### Scenario: Service topology and persistence

- **WHEN** the Compose stack starts
- **THEN** the services and Redis persistence follow the topology below.

Use a private Compose network. Publish Nginx at configurable `127.0.0.1:8080` and Redis Insight at configurable `127.0.0.1:5540` by default. No published API/Redis ports. Pin image versions, never latest. Redis 8 standalone, named /data volume, AOF enabled, appendfsync everysec, configurable maxmemory default 128 MiB, noeviction, container memory limit above maxmemory. Document potential ~1s loss in abrupt failure and physical retention of earlier locations in AOF. Healthcheck redis-cli ping; backend readiness `/health/ready`; local frontend health. depends_on service_healthy when applicable; apps handle dependency failures after startup. Restart unless-stopped. No privileged containers, host network or Docker socket mounts. Non-root where supported, reasonable resource limits, rotated logs and graceful shutdown. No TLS only on local loopback; never expose to internet.

### Requirement: Nginx proxies without breaking SSE

Nginx SHALL serve `/acompanhar-pedido/` with the page, forward `/api/` to the backend stripping the prefix while preserving the query string, and proxy SSE with HTTP/1.1, buffering and caching disabled, gzip off and a read timeout greater than the heartbeat interval.

#### Scenario: Live updates through the proxy
- **WHEN** a client follows the tracking page while a PUT moves the courier
- **THEN** the marker updates promptly without buffering

#### Scenario: Routing and proxy settings

- **WHEN** a client requests the page or proxied API
- **THEN** Nginx applies the following routing, SSE, and security settings.

Serve `/acompanhar-pedido/...` with index.html fallback. `/api/` forwards to backend:8080, stripping `/api` while preserving query. SSE: proxy_http_version 1.1, proxy_buffering off, proxy_cache off, gzip off, proxy_read_timeout greater than heartbeat (e.g. 75s); no buffering or automatic mutation retries. Do not break POST/PUT. Forward X-Forwarded-For in controlled fashion; do not trust client-supplied values. Backend trusts only explicitly configured proxy/network. Logs exclude query, token, payload, full URL and tracking identifiers; prefer disabling tracking access logs and review error logs including upstream errors. Tracking headers no-store, no-referrer, nosniff and frontend-compatible CSP. No wildcard CORS. No snapshot/SSE caching. Tiles comply with official policy and never receive token.

### Requirement: Security headers and log hygiene at the edge
Nginx SHALL send `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Content-Type-Options: nosniff` and a restrictive frontend CSP, without wildcard CORS. Access logs MUST NOT contain query strings, tokens, payloads, full URLs or tracking identifiers.

#### Scenario: Response headers
- **WHEN** any page or API response is inspected
- **THEN** the security headers are present and no tracking data appears in logs

### Requirement: Redis persistence with bounded memory
Redis SHALL run standalone with AOF enabled and `appendfsync everysec`, `maxmemory` configurable (default 128 MiB) with `noeviction`, a named volume for `/data` and a container memory limit above `maxmemory`.

#### Scenario: Graceful restart preserves state
- **WHEN** Redis restarts gracefully
- **THEN** existing tracking snapshots remain available

### Requirement: Health-gated startup and smoke validation

The stack SHALL use healthchecks (`redis-cli ping` for Redis, `/health/ready` for the backend, a local frontend check) with `depends_on: service_healthy` where applicable, and smoke tests SHALL validate the full flow (creation, correct/wrong token SSE, tokenless PUT, closure and 409s) with synthetic data and no tokens in logs.

#### Scenario: Smoke suite passes
- **WHEN** the smoke tests run against the healthy stack
- **THEN** creation, reads, updates, closure and error paths behave per contract

#### Scenario: Integrated verification checks

- **WHEN** the complete stack is verified
- **THEN** the smoke checks exercise the cases below.

Run `docker compose config`, `docker compose up --build -d`, verify health and test synthetic data. Automated smoke tests with timeouts and cleanup via expiry or dedicated environment:
- POST returns 201 and valid IDs; build local link without printing token to persistent logs.
- Correct-token SSE immediately returns the active snapshot. A well-formed wrong token returns 404, and a missing or malformed token returns 400. Unknown PUT ID returns 404. No REST snapshot GET exists.
- Open two SSE connections; PUT `/api/track/{trackId}` with increasing timestamp returns 204; both receive new version promptly without buffering.
- Reconnect receives only latest snapshot; close via tokenless PUT; closed SSE nulls coordinates/destination and ends; later position PUT returns 409; new SSE immediately receives closed and ends.
- Restart backend and verify snapshot; gracefully restart Redis and verify persistence. Test Redis unavailability and recovery without claiming absolute durability.
- Validate the tracking page through Nginx in a browser when available. Verify no token in logs or external references. Never run `docker compose down -v` on user data without authorization; destructive tests only in isolated project.

### Requirement: Infrastructure configuration and handoff

The local stack SHALL meet the configuration, prerequisite and handoff requirements below.

#### Scenario: Starting a configured local stack

- **WHEN** a developer starts Compose with the documented configuration
- **THEN** the service and health check settings match the shipped application and container images

#### Scenario: Operational configuration and documentation

- **WHEN** the local stack is packaged for use
- **THEN** the configuration and documentation meet the following requirements.

Execute only after backend and frontend are implemented. Inspect actual Dockerfiles, .NET configuration, ports, health endpoints, dependencies, paths and environment variables. Do not invent mismatched names. Resolve integration issues without changing the [Tracking Backend specification](../tracking-backend/spec.md) and the [Tracking Frontend specification](../tracking-frontend/spec.md) contracts. Generate `docker-compose.yml`, `.env.example`, `.gitignore`, Nginx configuration, README and smoke tests. No real credentials or committed `.env`. All technical names, comments, logs and documentation in English per [AGENTS.md](../../../AGENTS.md).

Derive `.env.example` from actual implemented names; document type, default and purpose. Expected FRONTEND_PORT=8080, Redis__ConnectionString=redis:6379 and Tracking__* from the [Tracking Backend specification](../tracking-backend/spec.md); explicitly map Compose environment. Production by default (no public OpenAPI), optional development profile. Healthchecks use tools actually present in images, not assumed curl. Ensure volume permissions and non-root startup. No tokens in smoke test logs or credentials in build arguments.

English README: prerequisites, build/start/stop commands, curl examples with token variable (not real literal), frontend URL, full flow, variables, architecture, troubleshooting, limits, public PUT risk by trackId, SSE-only read token, future courier/order authorization, absent POST/PUT authentication and local-only restriction. If Docker unavailable, deliver files and report unexecuted tests without claiming success.

### Requirement: Local Redis inspection

The default Compose stack SHALL run pinned Redis Insight with a preconfigured connection to the bundled Redis service at `redis:6379`. The UI SHALL be published only on loopback at the configurable `REDIS_INSIGHT_PORT` (default 5540) and SHALL expose a health check.

#### Scenario: Inspecting a synthetic tracking session

- **WHEN** the local stack is healthy, a producer creates a synthetic tracking, and a developer completes the Redis Insight first-use prompt
- **THEN** a developer can use the preconfigured Redis Insight connection to inspect the snapshot, index, latest version signal, and expiry without exposing the Redis protocol port

#### Scenario: Finding a created record

- **WHEN** a developer has the `trackId` from POST
- **THEN** the README explains how to find the record using `track:*<trackId>*` and distinguish the snapshot, index, and stream without using the raw tracking token
