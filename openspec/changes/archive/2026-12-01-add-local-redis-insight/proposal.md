# Proposal

## Why

Developers need a browser interface to inspect the snapshots, version signals, and expiry values of synthetic tracking records.

## What Changes

- Start Redis Insight with the default Compose stack and preconfigure the bundled Redis connection.
- Publish the administration interface on a configurable loopback port, defaulting to 5540.
- Document the steps for locating a track and inspecting its keys.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tracking-infrastructure` adds the local Redis inspection service and describes which host ports are published.

## Impact

Compose gains one service and host port setting. Redis and the backend continue to use the private Compose network.
