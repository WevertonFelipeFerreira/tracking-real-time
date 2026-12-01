# Real-Time Tracking — Agent Instructions

## Objective
Build a functional local portfolio project using .NET 10, Redis 8, a static Leaflet frontend and Docker Compose. The capability specs in `openspec/specs/` are the source of truth. [Tracking Backend](openspec/specs/tracking-backend/spec.md) governs HTTP contracts. Changes to those contracts require owner approval.

## Execution order and deliverables
1. Backend: implement `backend/Tracking.Api`, `backend/Tracking.Tests`, the solution, Redis-free unit tests, OpenAPI, Dockerfile and configuration documentation. Verify Redis-dependent behavior with the live smoke tests.
2. Frontend: implement `frontend/index.html`, `styles.css`, `app.js`, local Leaflet assets, tests and Dockerfile. May start once contracts are frozen; validate against the actual backend.
3. Infrastructure: only after backend and frontend are complete, inspect actual files, settings, ports and dependencies. Generate Compose, Nginx configuration, `.env.example`, operational README and smoke tests. Run integration if Docker is available.
4. Final review: verify acceptance criteria, report commands, results and limitations. Never claim unexecuted tests passed.

## Repository layout
```text
AGENTS.md
openspec/specs/{tracking-backend,tracking-frontend,tracking-infrastructure}/spec.md
backend/Tracking.Api/
backend/Tracking.Tests/
frontend/
tests/smoke/
docker-compose.yml
.env.example
README.md
```
Use OpenSpec change deltas for proposed requirements and sync approved requirements into the main specs.

## Mandatory English language and naming policy
- All Markdown documents, README files, architecture decisions, API documentation, code comments, XML documentation, commit messages, technical logs, API errors and test descriptions must be written in English.
- All project, namespace, class, interface, service, method, property, variable, parameter, constant, configuration, Redis key, event, file and directory names must be English. Never introduce Portuguese identifiers.
- C#: PascalCase for types, public members and methods; camelCase for locals and parameters; `_camelCase` for private fields; prefix interfaces with `I`; suffix asynchronous methods returning Task/ValueTask with `Async`. JavaScript: camelCase for functions and variables, PascalCase for classes; CSS: descriptive English kebab-case selectors. JSON: camelCase. Environment variables follow platform conventions. Test methods use descriptive English names such as `UpdateTrackingAsync_WhenTrackIsClosed_ReturnsConflict`.
- Suggested backend names: `ITrackingService`, `TrackingService`, `ITrackingRepository`, `RedisTrackingRepository`, `TrackingNotificationService`, `TrackingEventStream`, `TrackingTokenGenerator`, `CreateTrackingAsync`, `UpdateTrackingAsync`, `GetSnapshotAsync` (internal only), `StreamTrackingEventsAsync`. Names are illustrative; maintain coherent conventions without unnecessary abstractions.
- Existing public contract exception: preserve `/acompanhar-pedido/{trackId}` exactly as requested. End-user UI copy remains Brazilian Portuguese (pt-BR); technical artifacts and identifiers remain English. Do not translate established API fields, statuses or routes.

## Cross-cutting guardrails
- No producer authentication, email, accounts, calculated routes, ETA, geocoding, browser GPS, payments, history, extra databases, Kubernetes or external services except tiles. No altitude: latitude and longitude only. Never infer location from IP.
- Use synthetic fixtures; never log real customer data, tokens, coordinates or full URLs in logs, traces, metrics or third-party tools.
- POST and PUT are public. Only SSE requires trackId and trackToken. No REST snapshot GET. PUT accepts trackId alone; anyone who knows it can modify or close tracking. In production require courier authentication and per-order authorization before writes. Local demo only; public deployment requires HTTPS, privacy review, distributed limits and retention policy.
- Never perform destructive changes in external environments; use dedicated test Redis. Never FLUSHALL shared services.
- Prefer simple, typed, cancellable, testable code. No premature generic abstractions. Pin compatible dependency and image versions; no `latest`. Consult official documentation rather than invent APIs.
- Report environmental blockers and reproducible commands; do not change architecture to bypass them. Contract, retention, security or scope changes require owner approval; document minor implementation decisions.

## Definition of done
`docker compose up --build` starts local stack; POST creates tracking; link opens page; PUT moves markers in two browsers without reload; reconnect converges to latest state; invalid SSE token does not disclose existence; PUT works without token; closure clears map and ends SSE; backend restart preserves Redis state; tests and reproducible instructions exist; no committed secrets; English naming and documentation verified.
