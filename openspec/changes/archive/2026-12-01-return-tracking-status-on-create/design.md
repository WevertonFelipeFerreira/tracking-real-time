# Design

## Context

The backend already assigns `onTheWay` to each newly persisted snapshot. The POST JSON omits that field.

## Goals / Non-Goals

Expose the assigned value on successful creation. The request body, identifiers, Location header, PUT, and SSE contracts stay as defined in the main spec.

## Decisions

Use the server's existing initial-status constant in the creation response DTO. The endpoint's existing OpenAPI response metadata uses that DTO, so the generated schema includes the additional string.

## Risks / Trade-offs

The JSON response gains an additive field. Clients that validate an exact property set need to allow `status`.
