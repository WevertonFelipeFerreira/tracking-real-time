import { createSseParser } from "./sse.js";

const routePattern = /^\/acompanhar-pedido\/([\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12})$/i;
const tokenPattern = /^[A-Za-z0-9_-]{43}$/;
const emptyTrackId = "00000000-0000-0000-0000-000000000000";
const timestampPattern = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$/;
const handshakeTimeout = 10_000;
const inactivityTimeout = 45_000;
const retryDelays = [3_000, 6_000, 12_000, 24_000, 30_000];

export function readTrackingLink(location) {
  const match = routePattern.exec(location.pathname);
  const tokens = new URLSearchParams(location.search).getAll("trackToken");
  if (!match || !location.pathname.startsWith("/acompanhar-pedido/") ||
      match[1] === emptyTrackId || tokens.length !== 1 ||
      tokens[0].length !== 43 || !tokenPattern.test(tokens[0])) {
    return null;
  }
  return { trackId: match[1].toLowerCase(), token: tokens[0] };
}

function isPosition(position) {
  return position &&
    Number.isFinite(position.latitude) && Math.abs(position.latitude) <= 90 &&
    Number.isFinite(position.longitude) && Math.abs(position.longitude) <= 180;
}

function readSnapshot(message, trackId) {
  const snapshot = JSON.parse(message.data);
  if (!snapshot || typeof snapshot.trackId !== "string" ||
      snapshot.trackId.toLowerCase() !== trackId ||
      !Number.isSafeInteger(snapshot.version) || snapshot.version < 1 ||
      message.id !== String(snapshot.version)) {
    throw new Error("Invalid tracking snapshot.");
  }
  const { coordinates, targetAddress } = snapshot;
  const active =
    snapshot.status === "onTheWay" && isPosition(coordinates) && isPosition(targetAddress) &&
    typeof coordinates.time === "string" && timestampPattern.test(coordinates.time) &&
    Number.isFinite(Date.parse(coordinates.time));
  const closed =
    snapshot.status === "closed" &&
    coordinates?.time === null && coordinates.latitude === null && coordinates.longitude === null &&
    targetAddress?.latitude === null && targetAddress.longitude === null;
  if (!active && !closed) {
    throw new Error("Invalid tracking snapshot.");
  }
  return snapshot;
}

export function getRetryDelay(attempt, retryAfter, now = Date.now(), random = Math.random) {
  const baseDelay = retryDelays[Math.min(attempt, retryDelays.length - 1)];
  const delayWithJitter = Math.min(30_000, baseDelay + Math.floor(random() * 500));
  if (!retryAfter) return delayWithJitter;

  const requestedDelay = /^\d+$/.test(retryAfter)
    ? Number(retryAfter) * 1_000
    : Date.parse(retryAfter) - now;
  return Number.isFinite(requestedDelay) ? Math.max(delayWithJitter, requestedDelay) : delayWithJitter;
}

export function createTrackingSession(location, view, {
  fetchStream = globalThis.fetch,
  setTimer = globalThis.setTimeout,
  clearTimer = globalThis.clearTimeout,
  now = Date.now,
  random = Math.random
} = {}) {
  let access = readTrackingLink(location);
  let version = 0;
  let generation = 0;
  let suspended = true;
  let terminal = false;
  let inFlight = null;
  let reconnectTimer;
  let failures = 0;

  function cancelReconnect() {
    if (reconnectTimer !== undefined) clearTimer(reconnectTimer);
    reconnectTimer = undefined;
  }

  function finish(state) {
    terminal = true;
    access = null;
    version = 0;
    cancelReconnect();
    inFlight?.controller.abort();
    view.clear();
    view.show(state);
  }

  function isCurrent(attempt) {
    return !terminal && !suspended && attempt.generation === generation;
  }

  function receive(message, attempt) {
    if (!isCurrent(attempt) || attempt.controller.signal.aborted) return;
    if (message.event === "tracking-not-found") {
      if (JSON.parse(message.data)?.code !== "track_not_found") {
        throw new Error("Invalid tracking expiry event.");
      }
      finish("not-found");
      return;
    }
    if (message.event !== "tracking") return;

    const snapshot = readSnapshot(message, access.trackId);
    if (snapshot.version < version) return;
    attempt.firstSnapshot = true;
    failures = 0;
    if (snapshot.status === "closed") {
      finish("closed");
      return;
    }
    if (snapshot.version > version) {
      view.render(snapshot);
      version = snapshot.version;
    }
    view.show("active");
  }

  async function connect(attempt) {
    const { controller } = attempt;
    const { signal } = controller;
    let handshakeTimer;
    let inactivityTimer;
    let reader;
    let retryAfter;
    let retry = false;

    try {
      const { trackId, token } = access;
      const path = `/api/track/${encodeURIComponent(trackId)}/events?trackToken=${encodeURIComponent(token)}`;
      handshakeTimer = setTimer(() => controller.abort(), handshakeTimeout);
      const response = await fetchStream(path, {
        method: "GET",
        headers: { Accept: "text/event-stream" },
        cache: "no-store",
        redirect: "error",
        referrerPolicy: "no-referrer",
        signal
      });
      if (!isCurrent(attempt)) return;
      if (signal.aborted) throw new Error("The handshake timed out.");
      if (response.status === 400 || response.status === 404) {
        finish("not-found");
        return;
      }
      if (response.status === 429 || response.status === 503) {
        retryAfter = response.headers.get("Retry-After");
        retry = true;
        return;
      }
      if (response.status !== 200) {
        finish("error");
        return;
      }
      const mediaType = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase();
      if (mediaType !== "text/event-stream" || !response.body) {
        throw new Error("Invalid tracking stream content type.");
      }

      reader = response.body.getReader();
      const cancelReader = () => reader.cancel().catch(() => {});
      signal.addEventListener("abort", cancelReader, { once: true });
      const parser = createSseParser(message => receive(message, attempt));

      try {
        while (isCurrent(attempt) && !signal.aborted) {
          const { done, value } = await reader.read();
          if (done || signal.aborted || !isCurrent(attempt)) break;
          parser.push(value);
          if (attempt.firstSnapshot && isCurrent(attempt) && !signal.aborted) {
            clearTimer(handshakeTimer);
            clearTimer(inactivityTimer);
            inactivityTimer = setTimer(() => controller.abort(), inactivityTimeout);
          }
        }
        retry = true;
      } finally {
        signal.removeEventListener("abort", cancelReader);
      }
    } catch {
      retry = true;
    } finally {
      clearTimer(handshakeTimer);
      clearTimer(inactivityTimer);
      controller.abort();
      if (reader) {
        await reader.cancel().catch(() => {});
        reader.releaseLock();
      }
      inFlight = null;
      if (isCurrent(attempt) && retry) {
        view.show(version > 0 ? "stale" : "unavailable");
        const delay = getRetryDelay(failures++, retryAfter, now(), random);
        reconnectTimer = setTimer(() => {
          reconnectTimer = undefined;
          start();
        }, delay);
      } else if (!suspended && !terminal && generation !== attempt.generation) {
        start();
      }
    }
  }

  function start() {
    if (suspended || terminal || inFlight || reconnectTimer !== undefined) return;
    inFlight = { controller: new AbortController(), generation, firstSnapshot: false };
    void connect(inFlight);
  }

  return {
    resume() {
      if (!suspended || terminal) return;
      suspended = false;
      if (!access) {
        finish("not-found");
        return;
      }
      view.show(version > 0 ? "stale" : "loading");
      start();
    },
    suspend() {
      if (suspended || terminal) return;
      suspended = true;
      generation++;
      failures = 0;
      cancelReconnect();
      inFlight?.controller.abort();
    }
  };
}
