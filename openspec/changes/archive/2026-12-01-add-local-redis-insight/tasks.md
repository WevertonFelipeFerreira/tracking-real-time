# Tasks

## 1. Implementation and verification

- [x] 1.1 Add Redis Insight to default Compose with a pinned image, loopback host port, preconfigured private connection, and health check.
- [x] 1.2 Document how to open the UI and inspect the tracking keys, version, and TTL.
- [x] 1.3 Verify Compose configuration, health, port bindings, and access to a synthetic record through Redis Insight.

## Verification

- Compose validated with default values and with `.env.example`. The four services reached healthy status. Redis Insight was published at `127.0.0.1:5540` and the backend and Redis ports remained private.
- Edge loaded Redis Insight to its first-use screen. The bundled runtime resolved its preconfigured connection and read a synthetic snapshot, index, stream, and shared expiry. Browsing keys in the UI awaits the user's first-use consent.
