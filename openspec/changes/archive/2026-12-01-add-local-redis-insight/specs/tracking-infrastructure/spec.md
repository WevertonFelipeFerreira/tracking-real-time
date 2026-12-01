# Spec Delta

## MODIFIED Requirements

### Requirement: Single loopback entry point

The tracking application SHALL have one loopback entry point at `127.0.0.1:${FRONTEND_PORT}` (default 8080). The stack SHALL run Redis, the backend, Nginx, and Redis Insight on a private Compose network. Redis Insight uses a separate loopback port for local administration. The API and Redis ports MUST NOT be published. Images MUST use pinned versions.

#### Scenario: Stack up
- **WHEN** `docker compose up --build` runs
- **THEN** the page is reachable through Nginx, Redis Insight is reachable on its separate loopback port, and the API and Redis ports are unpublished

#### Scenario: Service topology and persistence

- **WHEN** the Compose stack starts
- **THEN** the services and Redis persistence follow the topology below.

Use a private Compose network. Publish Nginx at configurable `127.0.0.1:8080` and Redis Insight at configurable `127.0.0.1:5540` by default. No published API/Redis ports. Pin image versions, never latest. Redis 8 standalone, named /data volume, AOF enabled, appendfsync everysec, configurable maxmemory default 128 MiB, noeviction, container memory limit above maxmemory. Document potential ~1s loss in abrupt failure and physical retention of earlier locations in AOF. Healthcheck redis-cli ping; backend readiness `/health/ready`; local frontend health. depends_on service_healthy when applicable; apps handle dependency failures after startup. Restart unless-stopped. No privileged containers, host network or Docker socket mounts. Non-root where supported, reasonable resource limits, rotated logs and graceful shutdown. No TLS only on local loopback; never expose to internet.

## ADDED Requirements

### Requirement: Local Redis inspection

The default Compose stack SHALL run pinned Redis Insight with a preconfigured connection to the bundled Redis service at `redis:6379`. The UI SHALL be published only on loopback at the configurable `REDIS_INSIGHT_PORT` (default 5540) and SHALL expose a health check.

#### Scenario: Inspecting a synthetic tracking session

- **WHEN** the local stack is healthy, a producer creates a synthetic tracking, and a developer completes the Redis Insight first-use prompt
- **THEN** a developer can use the preconfigured Redis Insight connection to inspect the snapshot, index, latest version signal, and expiry without exposing the Redis protocol port

#### Scenario: Finding a created record

- **WHEN** a developer has the `trackId` from POST
- **THEN** the README explains how to find the record using `track:*<trackId>*` and distinguish the snapshot, index, and stream without using the raw tracking token
