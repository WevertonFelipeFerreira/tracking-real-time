# Design

## Context

The current Redis service is reachable on the private Compose network by service name. Developers currently need a CLI to inspect records.

## Goals / Non-Goals

Provide a local UI for inspecting the existing database, including snapshot, index, stream signal, and TTL. Preserve Redis data and the existing tracking entry point.

## Decisions

- Run the official Redis Insight container with a pinned version. Declare the bundled Redis connection through `RI_REDIS_HOST=redis` and `RI_REDIS_PORT=6379`.
- Bind the UI to `127.0.0.1` on host port `REDIS_INSIGHT_PORT`, default 5540. Gate startup on the existing Redis health check and probe the UI at `/api/health/`.
- Use the in-image runtime for the HTTP health probe and disable file and stdout application loggers for the inspection UI. Keep any first-use terms choice in the UI.
- Keep Docker's Compose service-name resolution for Redis Insight and point external DNS forwarding at its own loopback. This keeps the bundled Redis address resolvable and prevents the container from resolving vendor feature endpoints.

## Risks / Trade-offs

The UI adds a local administration surface and another image download. It has access to private tracking snapshots, so the README documents loopback scope and synthetic data use.
