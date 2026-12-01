# Spec Delta

## Purpose

Defines the durable requirements of the local Docker Compose stack: service topology, network isolation, proxy behavior for page and SSE, Redis persistence and the smoke validation of the whole flow.

## ADDED Requirements

### Requirement: Single loopback entry point
The stack SHALL consist of three services (redis, backend, frontend) on a private Compose network, with only the frontend published on configurable `127.0.0.1:${FRONTEND_PORT}` (default 8080). The API and Redis ports MUST NOT be published, and image versions MUST be pinned (never `latest`).

#### Scenario: Stack up
- **WHEN** `docker compose up --build` runs
- **THEN** the page is reachable on the loopback port and nothing else is exposed on the host

### Requirement: Nginx proxies without breaking SSE
Nginx SHALL serve `/acompanhar-pedido/` with the page, forward `/api/` to the backend stripping the prefix while preserving the query string, and proxy SSE with HTTP/1.1, buffering and caching disabled, gzip off and a read timeout greater than the heartbeat interval.

#### Scenario: Live updates through the proxy
- **WHEN** a client follows the tracking page while a PUT moves the courier
- **THEN** the marker updates promptly without buffering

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
