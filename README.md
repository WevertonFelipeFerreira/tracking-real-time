# Real-Time Tracking System

A local portfolio demo with .NET 10, Redis 8, Nginx and Leaflet 1.9.4. A producer creates a tracking session and sends positions by HTTP. Customers open the tracking link to watch the courier move on the map and see when the order arrives.

## Run locally

Prerequisites are Docker with Compose v2. Node.js 22+ is needed for JavaScript tests, the .NET 10 SDK for backend tests, and Edge or Chrome for browser smoke tests.

```sh
docker compose config --quiet
docker compose up --build -d --wait
docker compose ps
```

Nginx publishes the tracking app at http://127.0.0.1:8080 by default. It serves the frontend and strips the `/api` prefix when proxying to the backend. Redis Insight publishes its local admin UI at http://127.0.0.1:5540. The backend and Redis protocol ports stay private on the Compose network. Redis uses a named volume and AOF with second-level fsync. The API runs in Production with OpenAPI disabled.

Use `docker compose stop` to stop the services or `docker compose down` to remove their containers and network while preserving Redis data.

## Try a delivery

The following Bash example uses curl, jq, and synthetic data. Keep the tracking token in shell variables and the browser's address bar. Keep shell tracing disabled.

```sh
tracking_origin=http://127.0.0.1:8080
created=$(curl -fsS -X POST "$tracking_origin/api/track" \
  -H 'Content-Type: application/json' \
  --data '{"orderId":"123e4567-e89b-42d3-a456-426614174000","coordinates":{"time":"2026-11-25T13:50:22-03:00","latitude":-23.58828,"longitude":-46.64164},"targetAddress":{"latitude":-23.59,"longitude":-46.65}}')
track_id=$(jq -er .trackId <<< "$created")
track_token=$(jq -er .trackToken <<< "$created")
tracking_link="$tracking_origin/acompanhar-pedido/$track_id?trackToken=$track_token"

# Linux. On macOS use open, and in PowerShell use Start-Process with the link.
xdg-open "$tracking_link"
```

The creation response returns `trackId`, `trackToken`, and `status: "onTheWay"`. Open the same link in a second browser window. Send a position update, observe both markers move, then close the order. The token is needed for viewing, and the PUT requests use only the ID.

```sh
curl -fsS -X PUT "$tracking_origin/api/track/$track_id" \
  -H 'Content-Type: application/json' \
  --data '{"coordinates":{"time":"2026-11-25T13:51:22-03:00","latitude":-23.589,"longitude":-46.642}}'

curl -fsS -X PUT "$tracking_origin/api/track/$track_id" \
  -H 'Content-Type: application/json' \
  --data '{"status":"closed"}'
```

For a direct SSE check, run the following before closing. It prints only the public SSE projection for the synthetic order. Press Ctrl+C to disconnect or let the stream end on closure.

```sh
curl -fsSN "$tracking_origin/api/track/$track_id/events?trackToken=$track_token"
```

A missing or malformed SSE token returns 400. A well-formed token that misses and an unknown or expired track return the same 404 `track_not_found`. SSE is the only location read interface. PUT is a partial update. Repeated coordinates or coordinate-free closure can be no-ops. Stale or conflicting positions and updates to closed tracks return 409. [Backend HTTP contract](openspec/specs/tracking-backend/spec.md#requirement-put-is-a-simple-sequential-upsert)

## Inspect Redis with Redis Insight

1. Run `docker compose up --build -d --wait` and open http://127.0.0.1:5540. On first use, review and accept the Redis Insight terms in the UI if you agree.
2. Open the preconfigured **Tracking Redis** connection, then open **Browser**. Redis Insight registers the connection after the first-use prompt. It uses host `redis` and port `6379` inside Compose.
3. Copy the `trackId` from your POST response and enter `track:*<trackId>*` in the key filter. Replace the entire `<trackId>` placeholder with the ID.
4. Open the matching keys to inspect the value and TTL:

   | Key | What it contains |
   |---|---|
   | `track:{trackId}:{tokenHash}` | The private JSON snapshot, including status, version, last coordinates, and destination. |
   | `track:index:{trackId}` | The token hash used by the backend to locate the snapshot. |
   | `track:events:{trackId}` | The Redis Stream containing the latest version signal. |

Refresh the snapshot after a PUT to see its updated value. Use this local administrative UI with synthetic data. It does not require your tracking link token.

## Configuration

Copy [.env.example](.env.example) to `.env` to override Compose defaults.

| Setting | Type and default | Purpose |
|---|---|---|
| `FRONTEND_PORT` | TCP port, 8080 | Nginx listener on the host's loopback. |
| `REDIS_INSIGHT_PORT` | TCP port, 5540 | Redis Insight listener on the host's loopback. |
| `Redis__ConnectionString` | Connection string, `redis:6379` | Private Redis endpoint. Direct API runs default to `localhost:6379`. |
| `REDIS_MAXMEMORY` / `REDIS_CONTAINER_MEMORY` | Redis/Docker sizes, `128mb` / `256m` | Redis uses `noeviction`. Leave headroom above its cap for process overhead and persistence. |
| `Tracking__ActiveTtlSeconds` / `Tracking__ClosedTtlSeconds` | Positive seconds, 604800 / 604800 | Refresh active TTL only on effective writes. Start closed retention at closure. |
| `Tracking__ReconcileSeconds` / `Tracking__HeartbeatSeconds` / `Tracking__WriteTimeoutSeconds` | Positive seconds, 5 / 15 / 10 | Reconciliation, idle heartbeat and per-write deadline. Keep the heartbeat below the browser's 45-second idle limit and Nginx's 75-second read timeout. |
| `Tracking__MaxFutureSkewSeconds` | Positive seconds, 300 | Maximum future skew for position timestamps. |
| `Tracking__MaxSseGlobal` / `Tracking__MaxSsePerIp` / `Tracking__MaxSsePerTrack` | Positive counts, 200 / 10 / 20 | Concurrent SSE slots per process, client IP and track. |
| `Tracking__PostPerMinute` / `Tracking__PutPerMinute` / `Tracking__SsePerMinute` | Positive counts, 30 / 120 / 30 | Write and SSE handshake limits per client IP. |
| `Tracking__TrustedProxy` | Single IP address, `172.29.41.10` in Compose | Compose sets the fixed Nginx address. Direct API runs leave it unset by default. |

For backend-only development with a dedicated Redis instance, set `Redis__ConnectionString` and run `dotnet run --project backend/Tracking.Api -- --urls http://127.0.0.1:8080`. Set `ASPNETCORE_ENVIRONMENT=Development` in that shell to enable `/openapi/v1.json`. `/health/live` works independently of Redis. `/health/ready` checks Redis with a 2-second deadline. Through Nginx, the API readiness endpoint is `/api/health/ready`.

## Verification

```sh
dotnet test backend/Tracking.slnx
node --test frontend/tests/*.test.mjs
node --test tests/smoke/api.test.mjs
npm install --prefix tests/smoke --no-audit --no-fund --no-save --no-package-lock playwright-core@1.65.1
node --test tests/smoke/browser.test.mjs
```

The backend suite uses a fake repository for in-process HTTP tests. The API smoke checks the live POST/PUT/SSE contract, two HTTP observers, reconnect, closure and error responses. The optional Compose checks use only a dedicated local stack with synthetic fixtures. They inspect Redis TTLs, force expiry of a smoke fixture, restart the backend, and stop and restart Redis to verify recovery and persistence. To enable them, set `TRACKING_SMOKE_PROJECT=tracking-system` for the smoke invocation. If a different port is configured, set `TRACKING_SMOKE_URL` for both smoke scripts.

```powershell
$env:TRACKING_SMOKE_PROJECT = "tracking-system"
node --test tests/smoke/api.test.mjs
node --test tests/smoke/browser.test.mjs
Remove-Item Env:TRACKING_SMOKE_PROJECT
```

The browser smoke uses Edge by default. Set `TRACKING_SMOKE_BROWSER=chrome` to use Chrome. It opens two separate contexts, checks the mobile layout, verifies live marker movement and reconnect, and checks for token or policy violations. Tile requests are intercepted so the test can inspect referrers and exercise tile failure without automated traffic to OpenStreetMap. It also simulates 429 and 503 retries. With `TRACKING_SMOKE_PROJECT` set, an additional browser check exercises a live 429, a Redis outage and recovery, and expiry through Nginx. That check uses the default 10 SSE slots per IP. If you configured a lower ceiling, set `TRACKING_SMOKE_SSE_SLOTS` to the effective limit for one IP and track.

Verified on December 1, 2026. All four Compose containers reached healthy status. The backend passed 74 tests, the frontend passed 17, and the API smoke verified the POST response through Nginx. Redis Insight loaded in Edge, and its runtime verified the bundled connection by reading a synthetic snapshot, index, stream, and shared expiry.

## Operational notes

- Run `docker compose ps` and check `/api/health/ready` if startup stalls. If port 8080 is occupied, set `FRONTEND_PORT`. If Docker reports an address pool conflict, choose an unused subnet and update the Compose subnet, frontend IP and trusted proxy address together.
- Live positions arrive through SSE and the tracking page serves map tiles from OpenStreetMap for low-volume interactive use with visible attribution. The page has a default `no-referrer` policy. Leaflet sets an origin-only referrer on tile images, so tiles receive the loopback origin. The address bar retains the original link for reload. Browser privacy controls or tile availability can affect the basemap while tracking status stays available. [OpenStreetMap tile usage policy](https://operations.osmfoundation.org/policies/tiles/)
- POST and PUT are intentionally public. Anyone with a track ID can change or close it. Serve only on local loopback with synthetic data. Public deployment requires HTTPS, courier authentication, per-order authorization, distributed limits, privacy review and a retention policy.
- The demo assumes one producer per track with roughly 10 seconds between updates. Concurrent writes resolve last-write-wins and can drop a position. Native Redis writes are sequential. An interrupted initial stream write can leave a version-only signal without expiry, while snapshot and index writes assign expiry with SET. Reconciliation reads the latest snapshot after a missed notification.
- AOF may lose about one second of writes on abrupt failure. Rewrites and backups can retain earlier physical location values. Expiry removes active keys from the logical store.

The main OpenSpec specs are the source of truth. [Backend](openspec/specs/tracking-backend/spec.md), [Frontend](openspec/specs/tracking-frontend/spec.md), [Infrastructure](openspec/specs/tracking-infrastructure/spec.md)
