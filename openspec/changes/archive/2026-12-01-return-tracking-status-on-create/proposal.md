# Proposal

## Why

Producers need the initial tracking status in the creation response.

## What Changes

- Add the server-assigned `status` field to the `201 Created` JSON for `POST /track`.
- Keep `trackId` and `trackToken` as existing response fields. The initial status is `onTheWay`.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tracking-backend` adds initial status to the creation response.

## Impact

The response DTO, OpenAPI schema, endpoint tests, smoke tests, and README example describe the additional field.
