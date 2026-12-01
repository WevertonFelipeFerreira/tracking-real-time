# Design

## Context

Backend and frontend exist as separate images (backend has its own Dockerfile, port 8080; frontend is a static directory for Nginx). Integration work preserves the approved application contracts.

## Goals / Non-Goals

**Goals:**
- One loopback port, three private services, pinned versions, non-root containers.
- SSE-safe proxying coordinated with the backend heartbeat (15s) and write timeout (10s).
- Persistence documentation: AOF ~1s loss window on abrupt failure; physical retention of earlier locations in AOF.

**Non-Goals:**
- TLS, public deployment, Kubernetes, distributed rate limiting.
- Changes to the approved backend or frontend behavior.

## Decisions

- **Pinned images.** Redis 8.10.3 Alpine and unprivileged Nginx 1.30.8 Alpine use image digests. The backend Dockerfile pins the .NET 10 SDK and ASP.NET runtime versions.
- **Proxy timeouts:** `proxy_read_timeout 75s` (heartbeat 15s gives ample margin); `proxy_buffering off; proxy_cache off; gzip off; proxy_http_version 1.1`.
- **X-Forwarded-For.** Nginx replaces the incoming header with the peer address. The backend trusts the exact configured Nginx address on the Compose bridge.
- **Healthchecks use in-image tools only** (`redis-cli`, the backend HTTP endpoint, `nginx -t` or a loopback fetch) — no assumed curl.

## Risks / Trade-offs

- [AOF loses ~1s of writes on abrupt failure] → documented; acceptable for demo scope
- [Volume permissions on non-root startup] → verified in smoke; document any required fix
- [Private ports tempting for debugging] → keep unpublished; debug via `docker compose exec`
