# Tasks

## 1. Compose topology (only after backend and frontend are complete)

- [x] 1.1 Inspect the actual backend Dockerfile, ports, health endpoints, configuration keys and frontend assets; verify no invented names enter the Compose file
- [x] 1.2 Create `docker-compose.yml` with pinned images, private network, published frontend only, named Redis volume, AOF everysec, noeviction, maxmemory 128 MiB, memory limits, healthchecks and `depends_on: service_healthy`; verify `docker compose config` passes

## 2. Edge configuration

- [x] 2.1 Create the Nginx configuration (static page, `/api/` proxy stripping the prefix, SSE-safe settings, security headers, log hygiene) and the frontend Dockerfile; verify the page and headers respond correctly through the proxy
- [x] 2.2 Create `.env.example` (FRONTEND_PORT, Redis__ConnectionString, Tracking__* with types, defaults and purposes) and `.gitignore`; verify no real credentials and no committed `.env`

## 3. Smoke tests and README

- [x] 3.1 Create smoke tests under `tests/smoke/` covering creation, correct/wrong/missing token SSE, unknown PUT 404, tokenless PUT updates received by two SSE connections, closure with null projection and 409 afterward, and backend-restart persistence; verify each uses synthetic data, timeouts and no tokens in logs
- [x] 3.2 Run `docker compose up --build -d`, execute the smoke suite and record actual commands/results; if Docker is unavailable, deliver the files and report unexecuted tests without claiming success
- [x] 3.3 Complete the English README (prerequisites, commands, curl examples with token variables, variables, architecture, troubleshooting, limits, public-PUT risk, SSE-only read, local-only restriction); verify the documented commands are accurate

## Verification

- `docker compose config --quiet` and `docker compose --env-file .env.example config --quiet` passed. `docker compose up --build -d --wait` brought all three services to healthy status. `docker compose port frontend 8080` returned `127.0.0.1:8080`, and `docker compose exec -T frontend nginx -t` passed.
- With `TRACKING_SMOKE_PROJECT=tracking-system`, `node --test tests/smoke/api.test.mjs` and `node --test tests/smoke/browser.test.mjs` each passed two scenarios. Checks included backend restart persistence, Redis stop and recovery with AOF persistence, proxy headers, two live clients, and tracking log hygiene.
