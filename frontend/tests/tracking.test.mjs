import { deepEqual, equal, ok } from "node:assert/strict";
import { setImmediate } from "node:timers/promises";
import test from "node:test";
import { createTrackingSession, getRetryDelay } from "../tracking.js";

const trackId = "6ea7f759-1fba-4d9b-b3b8-a1935191b902";
const syntheticToken = "A".repeat(43);
const validLink = new URL(`http://localhost/acompanhar-pedido/${trackId}?trackToken=${syntheticToken}`);
const encoder = new TextEncoder();

function createTestClock() {
  const timers = new Map();
  let time = 0;
  let sequence = 0;

  return {
    now: () => time,
    setTimer(action, delay) {
      const id = sequence++;
      timers.set(id, { action, at: time + delay });
      return id;
    },
    clearTimer: id => timers.delete(id),
    async advance(milliseconds) {
      await setImmediate();
      const end = time + milliseconds;
      while (true) {
        const next = [...timers].filter(([, timer]) => timer.at <= end)
          .sort(([, left], [, right]) => left.at - right.at)[0];
        if (!next) break;
        const [id, { action, at }] = next;
        time = at;
        timers.delete(id);
        action();
        await setImmediate();
      }
      time = end;
      await setImmediate();
    }
  };
}

function openStream() {
  let writer;
  const stream = new ReadableStream({ start: value => { writer = value; } });
  return {
    response: new Response(stream, { headers: { "Content-Type": "text/event-stream; charset=utf-8" } }),
    send: value => writer.enqueue(encoder.encode(value)),
    close: () => writer.close()
  };
}

function activeSnapshot(version, latitude = 0) {
  return {
    trackId,
    version,
    status: "onTheWay",
    coordinates: { time: "2026-11-25T16:50:22.1234567Z", latitude, longitude: 0 },
    targetAddress: { latitude: 1, longitude: 2 }
  };
}

function closedSnapshot(version) {
  return {
    trackId,
    version,
    status: "closed",
    coordinates: { time: null, latitude: null, longitude: null },
    targetAddress: { latitude: null, longitude: null }
  };
}

function sendSnapshot(stream, snapshot) {
  stream.send(`event: tracking\nid: ${snapshot.version}\ndata: ${JSON.stringify(snapshot)}\n\n`);
}

function createFixture(replies, location = validLink) {
  const clock = createTestClock();
  const states = [];
  const snapshots = [];
  let requests = 0;
  let concurrent = 0;
  let peakConcurrent = 0;
  let clears = 0;
  const view = {
    show: state => states.push(state),
    render: snapshot => snapshots.push(snapshot),
    clear: () => { clears++; }
  };
  const fetchStream = (path, options) => {
    ok(path === `/api/track/${trackId}/events?trackToken=${syntheticToken}`);
    equal(options.method, "GET");
    equal(options.cache, "no-store");
    equal(options.redirect, "error");
    equal(options.referrerPolicy, "no-referrer");
    deepEqual(options.headers, { Accept: "text/event-stream" });
    concurrent++;
    peakConcurrent = Math.max(peakConcurrent, concurrent);
    options.signal.addEventListener("abort", () => { concurrent--; }, { once: true });
    const next = replies[requests++];
    if (!next) throw new Error("Unexpected tracking request.");
    return next(options.signal);
  };
  const session = createTrackingSession(location, view, { ...clock, fetchStream, random: () => 0 });
  return {
    session, clock, states, snapshots,
    get requests() { return requests; },
    get peakConcurrent() { return peakConcurrent; },
    get clears() { return clears; }
  };
}

test("invalid and ambiguous links issue no tracking request", () => {
  const invalidLinks = [
    "http://localhost/acompanhar-pedido/bad",
    `http://localhost/acompanhar-pedido/${trackId}`,
    `http://localhost/acompanhar-pedido/${trackId}?trackToken=short`,
    `${validLink}&trackToken=${syntheticToken}`,
    validLink.href.replace(trackId, "00000000-0000-0000-0000-000000000000")
  ];
  for (const link of invalidLinks) {
    const fixture = createFixture([], new URL(link));
    fixture.session.resume();
    deepEqual(fixture.states, ["not-found"]);
    equal(fixture.requests, 0);
  }
});

test("treats 400 and 404 as terminal and an unexpected status as a generic error", async () => {
  for (const [status, state] of [[400, "not-found"], [404, "not-found"], [403, "error"]]) {
    const fixture = createFixture([async () => new Response(null, { status })]);
    fixture.session.resume();
    await fixture.clock.advance(50_000);
    deepEqual(fixture.states, ["loading", state]);
    equal(fixture.requests, 1);
    equal(fixture.clears, 1);
  }
});

test("renders zero coordinates and higher versions and ignores regression and duplicates", async () => {
  const stream = openStream();
  const fixture = createFixture([async () => stream.response]);
  fixture.session.resume();
  sendSnapshot(stream, activeSnapshot(1));
  sendSnapshot(stream, activeSnapshot(2, -22));
  sendSnapshot(stream, activeSnapshot(3, -23));
  sendSnapshot(stream, activeSnapshot(2, -22));
  sendSnapshot(stream, activeSnapshot(3, -23));
  await setImmediate();
  deepEqual(fixture.snapshots.map(item => item.coordinates.latitude), [0, -22, -23]);
  equal(fixture.states.at(-1), "active");
  fixture.session.suspend();
  await setImmediate();
});

test("initial and live closure clear the map and do not reconnect", async () => {
  for (const live of [false, true]) {
    const stream = openStream();
    const fixture = createFixture([async () => stream.response]);
    fixture.session.resume();
    if (live) sendSnapshot(stream, activeSnapshot(1));
    sendSnapshot(stream, closedSnapshot(2));
    await setImmediate();
    await fixture.clock.advance(60_000);
    equal(fixture.snapshots.length, live ? 1 : 0);
    equal(fixture.states.at(-1), "closed");
    equal(fixture.requests, 1);
    equal(fixture.clears, 1);
  }
});

test("live expiry clears the map and does not reconnect", async () => {
  const stream = openStream();
  const fixture = createFixture([async () => stream.response]);
  fixture.session.resume();
  sendSnapshot(stream, activeSnapshot(1));
  stream.send('event: tracking-not-found\ndata: {"code":"track_not_found"}\n\n');
  await setImmediate();
  await fixture.clock.advance(60_000);
  equal(fixture.states.at(-1), "not-found");
  equal(fixture.requests, 1);
  equal(fixture.clears, 1);
});

test("EOF marks an existing position stale and reconnect confirms an equal snapshot", async () => {
  const first = openStream();
  const second = openStream();
  const fixture = createFixture([async () => first.response, async () => second.response]);
  fixture.session.resume();
  sendSnapshot(first, activeSnapshot(3));
  first.close();
  await setImmediate();
  equal(fixture.states.at(-1), "stale");
  equal(fixture.clears, 0);
  await fixture.clock.advance(3_000);
  sendSnapshot(second, activeSnapshot(3));
  await setImmediate();
  equal(fixture.states.at(-1), "active");
  equal(fixture.snapshots.length, 1);
  equal(fixture.peakConcurrent, 1);
  fixture.session.suspend();
  await setImmediate();
});

test("honors Retry-After on 429 and 503 and resets backoff on a snapshot", async () => {
  const stream = openStream();
  const fixture = createFixture([
    async () => new Response(null, { status: 429, headers: { "Retry-After": "5" } }),
    async () => new Response(null, { status: 503, headers: { "Retry-After": "8" } }),
    async () => stream.response,
    async () => new Response(null, { status: 404 })
  ]);
  fixture.session.resume();
  await setImmediate();
  await fixture.clock.advance(4_999);
  equal(fixture.requests, 1);
  await fixture.clock.advance(1);
  equal(fixture.requests, 2);
  await fixture.clock.advance(7_999);
  equal(fixture.requests, 2);
  await fixture.clock.advance(1);
  equal(fixture.requests, 3);
  sendSnapshot(stream, activeSnapshot(1));
  stream.close();
  await setImmediate();
  await fixture.clock.advance(3_000);
  equal(fixture.requests, 4);
  equal(fixture.states.at(-1), "not-found");
});

test("enforces the first snapshot deadline and counts heartbeat bytes as activity", async () => {
  const unopened = openStream();
  const stream = openStream();
  const fixture = createFixture([async () => unopened.response, async () => stream.response]);
  fixture.session.resume();
  unopened.send(": heartbeat\n\n");
  await setImmediate();
  await fixture.clock.advance(10_000);
  equal(fixture.states.at(-1), "unavailable");
  await fixture.clock.advance(3_000);
  sendSnapshot(stream, activeSnapshot(1));
  await setImmediate();
  await fixture.clock.advance(40_000);
  stream.send(": heartbeat\r\n\r\n");
  await setImmediate();
  await fixture.clock.advance(44_999);
  equal(fixture.states.at(-1), "active");
  await fixture.clock.advance(1);
  equal(fixture.states.at(-1), "stale");
  fixture.session.suspend();
});

test("aborts old attempts on page suspension and resumes without a second live connection", async () => {
  const stream = openStream();
  const fixture = createFixture([
    signal => new Promise((_, reject) => signal.addEventListener("abort", () => reject(signal.reason))),
    async () => stream.response
  ]);
  fixture.session.resume();
  fixture.session.suspend();
  fixture.session.resume();
  fixture.session.resume();
  await setImmediate();
  sendSnapshot(stream, activeSnapshot(1));
  await setImmediate();
  equal(fixture.requests, 2);
  equal(fixture.peakConcurrent, 1);
  equal(fixture.states.at(-1), "active");
  fixture.session.suspend();
  await setImmediate();
});

test("retries invalid stream types and malformed tracking payloads", async () => {
  const stream = openStream();
  const fixture = createFixture([
    async () => new Response("payload", { headers: { "Content-Type": "text/plain" } }),
    async () => stream.response
  ]);
  fixture.session.resume();
  await setImmediate();
  equal(fixture.states.at(-1), "unavailable");
  await fixture.clock.advance(3_000);
  sendSnapshot(stream, activeSnapshot(1, "0"));
  await setImmediate();
  equal(fixture.states.at(-1), "unavailable");
  equal(fixture.snapshots.length, 0);
  fixture.session.suspend();
});

test("uses bounded jitter and accepts a Retry-After HTTP date", () => {
  deepEqual([0, 1, 2, 3, 4, 5].map(attempt => getRetryDelay(attempt, null, 0, () => 0)),
    [3_000, 6_000, 12_000, 24_000, 30_000, 30_000]);
  equal(getRetryDelay(0, null, 0, () => .5), 3_250);
  equal(getRetryDelay(0, "Thu, 01 Jan 1970 00:00:23 GMT", 0, () => 0), 23_000);
  equal(getRetryDelay(0, "invalid", 0, () => 0), 3_000);
});
