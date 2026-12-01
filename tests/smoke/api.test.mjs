import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import test from 'node:test';
import { setTimeout as delay } from 'node:timers/promises';

const frontend = new URL(process.env.TRACKING_SMOKE_URL ?? 'http://127.0.0.1:8080');
assert.ok(frontend.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(frontend.hostname),
  'Use an HTTP loopback address for smoke tests.');
const direct = process.env.TRACKING_SMOKE_DIRECT === '1';
const api = direct ? '' : '/api';
const composeProject = process.env.TRACKING_SMOKE_PROJECT;
const redisContainer = process.env.TRACKING_SMOKE_REDIS_CONTAINER;
const headers = { 'Content-Type': 'application/json' };
const timeout = 8_000;
const destination = { latitude: -23.59, longitude: -46.65 };
const trackingPath = '/acompanhar-pedido/';

function docker(args) {
  try {
    return execFileSync('docker', args, {
      encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 30_000,
    }).trim();
  } catch {
    assert.fail('Docker operation failed against the dedicated smoke environment.');
  }
}

function compose(...args) {
  return docker(['compose', '--project-name', composeProject, ...args]);
}

function redis(...args) {
  const abbreviated = redisContainer ? ['exec', redisContainer]
    : ['compose', '--project-name', composeProject, 'exec', '-T', 'redis'];
  return docker([...abbreviated, 'redis-cli', '--raw', ...args]);
}

function coordinate(time, latitude = -23.58828, longitude = -46.64164) {
  return { time: new Date(time).toISOString(), latitude, longitude };
}

async function fetchLocal(path, init = {}) {
  try {
    return await fetch(new URL(path, frontend), {
      signal: AbortSignal.timeout(timeout), ...init, redirect: 'manual',
    });
  } catch {
    assert.fail('The local HTTP request failed or timed out.');
  }
}

function jsonRequest(method, path, body) {
  return fetchLocal(api + path, { method, headers, body: JSON.stringify(body) });
}

async function problem(response, status, code) {
  assert.equal(response.status, status, 'Unexpected problem status.');
  assert.match(response.headers.get('content-type') ?? '', /^application\/problem\+json\b/);
  assert.equal(response.headers.get('cache-control'), 'no-store');
  const body = await response.json();
  assert.equal(body.code, code, 'Unexpected problem code.');
  return body;
}

async function create(time) {
  const response = await jsonRequest('POST', '/track', {
    orderId: randomUUID(), coordinates: coordinate(time), targetAddress: destination,
  });
  assert.equal(response.status, 201);
  const result = await response.json();
  assert.equal(result.status, 'onTheWay', 'Creation omitted the server-assigned initial status.');
  assert.ok(/^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/.test(result.trackId), 'Invalid tracking identifier.');
  assert.ok(/^[\w-]{43}$/.test(result.trackToken), 'Invalid tracking token.');
  assert.ok(!response.headers.get('location')?.includes(result.trackToken), 'Location exposed a token.');
  return result;
}

function endpoint(trackId, token) {
  return api + '/track/' + trackId + '/events' +
    (token === undefined ? '' : '?trackToken=' + encodeURIComponent(token));
}

async function eventStream(track, { lastEventId } = {}) {
  const controller = new AbortController();
  let response;
  let reader;
  let buffered = '';
  async function open() {
    const timer = setTimeout(() => controller.abort(), timeout);
    try {
      response = await fetchLocal(endpoint(track.trackId, track.trackToken), {
        signal: controller.signal,
        headers: { Accept: 'text/event-stream', ...(lastEventId ? { 'Last-Event-ID': lastEventId } : {}) },
      });
      assert.equal(response.status, 200);
      assert.match(response.headers.get('content-type') ?? '', /^text\/event-stream\b/);
      assert.match(response.headers.get('cache-control') ?? '', /\bno-store\b/);
      assert.equal(response.headers.get('x-accel-buffering'), 'no');
      reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    } finally {
      clearTimeout(timer);
    }
  }
  async function frame() {
    const timer = setTimeout(() => controller.abort(), timeout);
    try {
      while (true) {
        const end = buffered.indexOf('\n\n');
        if (end >= 0) {
          const block = buffered.slice(0, end);
          buffered = buffered.slice(end + 2);
          return block;
        }
        const { done, value } = await reader.read();
        if (done) return null;
        buffered += value;
        assert.ok(buffered.length < 65536, 'Received an oversized stream frame.');
      }
    } catch (error) {
      if (error.code === 'ERR_ASSERTION') throw error;
      assert.fail('The event stream closed unexpectedly or timed out.');
    } finally {
      clearTimeout(timer);
    }
  }
  async function snapshot(version, status, trackId = track.trackId) {
    let block = await frame();
    while (block?.startsWith(':')) block = await frame();
    assert.ok(block !== null, 'Expected a tracking event.');
    const lines = block.split('\n');
    assert.ok(lines.includes('id: ' + version) && lines.includes('event: tracking'), 'Unexpected version or event name.');
    const value = JSON.parse(lines.find((line) => line.startsWith('data: ')).slice(6));
    assert.ok(value.trackId === trackId, 'The snapshot identifier differs.');
    assert.equal(value.version, version);
    assert.equal(value.status, status);
    assert.ok(Object.keys(value).sort().join(',') === 'coordinates,status,targetAddress,trackId,version',
      'The snapshot exposed fields outside the public projection.');
    return value;
  }
  try {
    await open();
    assert.ok((await frame()) === 'retry: 3000', 'The initial retry field is missing.');
    return { frame, snapshot, close: () => controller.abort() };
  } catch (error) {
    controller.abort();
    throw error;
  }
}

function checkPosition(value, expected) {
  assert.ok(value.coordinates.latitude === expected.latitude && value.coordinates.longitude === expected.longitude &&
    Date.parse(value.coordinates.time) === Date.parse(expected.time), 'Tracking position or timestamp differs.');
}

function getRedisExpiry(track) {
  const hash = createHash('sha256').update(track.trackToken).digest('hex');
  const keys = redisKeys(track.trackId, hash);
  const expiry = keys.map((key) => Number(redis('PEXPIRETIME', key)));
  assert.ok(expiry[0] > Date.now() && expiry.every((time) => time === expiry[0]), 'Redis expiries must be positive and identical.');
  assert.equal(Number(redis('XLEN', keys[2])), 1, 'Redis must keep a single stream signal.');
  return expiry[0];
}

async function waitReady() {
  const signal = AbortSignal.timeout(45_000);
  while (!signal.aborted) {
    try {
      const response = await fetch(new URL(api + '/health/ready', frontend), { signal: AbortSignal.timeout(2000) });
      await response.body?.cancel();
      if (response.status === 200) return;
    } catch { /* Retry bounded readiness checks. */ }
    await delay(500);
  }
  assert.fail('The API did not regain readiness.');
}

test('Tracking contract through the local HTTP entry point', { timeout: 150_000 }, async (context) => {
  const baseTime = Date.now() - 5000;
  const track = await create(baseTime);
  const trackResource = '/track/' + track.trackId;
  const expiryBefore = redisContainer || composeProject ? getRedisExpiry(track) : null;

  if (!direct) {
    const page = await fetchLocal(trackingPath + track.trackId + '?trackToken=' + track.trackToken);
    assert.equal(page.status, 200, 'The tracking page route is missing.');
    assert.equal(page.headers.get('referrer-policy'), 'no-referrer');
    assert.equal(page.headers.get('x-content-type-options'), 'nosniff');
    assert.equal(page.headers.get('cache-control'), 'no-store');
    assert.match(page.headers.get('content-security-policy') ?? '', /script-src 'self'/);
    assert.ok(!(await page.text()).includes(track.trackToken), 'The edge reflected the link token.');
  }
  await problem(await fetchLocal(endpoint(track.trackId)), 400, 'validation_error');
  await problem(await fetchLocal(endpoint(track.trackId, 'short')), 400, 'validation_error');
  const wrongToken = randomBytes(32).toString('base64url');
  const wrong = await problem(await fetchLocal(endpoint(track.trackId, wrongToken)), 404, 'track_not_found');
  const unknown = await problem(await fetchLocal(endpoint(randomUUID(), wrongToken)), 404, 'track_not_found');
  for (const field of ['type', 'title', 'status', 'detail', 'code']) {
    assert.equal(wrong[field], unknown[field], 'SSE error responses distinguish missing IDs from wrong tokens.');
  }
  const update = coordinate(baseTime + 1000, -23.589, -46.642);
  await problem(await jsonRequest('PUT', '/track/' + randomUUID(), { coordinates: update }), 404, 'track_not_found');
  await problem(await jsonRequest('PUT', trackResource, { status: 'onTheWay' }), 400, 'validation_error');
  await problem(await jsonRequest('POST', '/track', { orderId: 'x'.repeat(16_400) }), 413, 'payload_too_large');
  const snapshotRead = await fetchLocal(api + trackResource);
  assert.ok([404, 405].includes(snapshotRead.status), 'Unexpected REST snapshot route.');
  await snapshotRead.body?.cancel();

  const observers = [];
  function keep(stream) {
    observers.push(stream);
    return stream;
  }
  context.after(() => observers.forEach((stream) => stream.close()));
  const first = keep(await eventStream(track));
  const second = keep(await eventStream(track));
  checkPosition(await first.snapshot(1, 'onTheWay'), coordinate(baseTime));
  checkPosition(await second.snapshot(1, 'onTheWay'), coordinate(baseTime));
  assert.equal((await jsonRequest('PUT', trackResource, { coordinates: coordinate(baseTime) })).status, 204);
  if (expiryBefore !== null) assert.equal(getRedisExpiry(track), expiryBefore, 'An SSE read or no-op PUT extended TTL.');

  assert.equal((await jsonRequest('PUT', trackResource, { coordinates: update })).status, 204);
  const [firstUpdated, secondUpdated] = await Promise.all([first.snapshot(2, 'onTheWay'), second.snapshot(2, 'onTheWay')]);
  checkPosition(firstUpdated, update);
  checkPosition(secondUpdated, update);
  if (expiryBefore !== null) assert.ok(getRedisExpiry(track) > expiryBefore, 'An effective PUT did not extend TTL.');
  await problem(await jsonRequest('PUT', trackResource, { coordinates: coordinate(baseTime) }), 409, 'stale_coordinates');
  await problem(await jsonRequest('PUT', trackResource, { coordinates: coordinate(baseTime + 1000, 0, 0) }), 409, 'coordinate_conflict');

  first.close();
  const reconnected = keep(await eventStream(track, { lastEventId: '1' }));
  checkPosition(await reconnected.snapshot(2, 'onTheWay'), update);

  if (composeProject) {
    reconnected.close();
    second.close();
    compose('restart', 'backend');
    await waitReady();
    const afterBackendRestart = keep(await eventStream(track));
    checkPosition(await afterBackendRestart.snapshot(2, 'onTheWay'), update);
    afterBackendRestart.close();

    compose('stop', 'redis');
    try {
      const live = await fetchLocal(api + '/health/live');
      assert.equal(live.status, 200);
      await live.body?.cancel();
      const unready = await fetchLocal(api + '/health/ready');
      assert.equal(unready.status, 503);
      await unready.body?.cancel();
      await problem(await fetchLocal(endpoint(track.trackId, track.trackToken)), 503, 'redis_unavailable');
    } finally {
      compose('start', 'redis');
    }
    await waitReady();
    const restored = keep(await eventStream(track));
    checkPosition(await restored.snapshot(2, 'onTheWay'), update);
  }

  const openAtClosure = keep(await eventStream(track));
  await openAtClosure.snapshot(2, 'onTheWay');
  assert.equal((await jsonRequest('PUT', trackResource, { status: 'closed' })).status, 204);
  const closed = await openAtClosure.snapshot(3, 'closed');
  assert.ok(closed.coordinates.time === null && closed.coordinates.latitude === null &&
    closed.coordinates.longitude === null && closed.targetAddress.latitude === null &&
    closed.targetAddress.longitude === null, 'Closure did not explicitly clear both location objects.');
  assert.ok(await openAtClosure.frame() === null, 'Closure did not end the SSE response.');
  const alreadyClosed = keep(await eventStream(track));
  await alreadyClosed.snapshot(3, 'closed');
  assert.ok(await alreadyClosed.frame() === null, 'A closed link did not end the SSE response.');
  await problem(await jsonRequest('PUT', trackResource, { coordinates: update }), 409, 'track_closed');
  assert.equal((await jsonRequest('PUT', trackResource, { status: 'closed' })).status, 204);

  if (composeProject) {
    const logs = compose('logs', '--no-color', 'backend', 'frontend');
    assert.ok(!logs.includes(track.trackToken) && !logs.includes(track.trackId) && !logs.includes('trackToken='),
      'The stack logged a tracking identifier, token, or query string.');
  }
});

function redisKeys(trackId, hash) {
  return ['track:' + trackId + ':' + hash, 'track:index:' + trackId, 'track:events:' + trackId];
}

test('An expiring tracking sends a terminal SSE event', {
  timeout: 30_000, skip: !redisContainer && !composeProject,
}, async (context) => {
  const track = await create(Date.now() - 5000);
  const stream = await eventStream(track);
  context.after(stream.close);
  await stream.snapshot(1, 'onTheWay');
  const hash = createHash('sha256').update(track.trackToken).digest('hex');
  const expiresAt = String(Date.now() + 1500);
  for (const key of redisKeys(track.trackId, hash)) {
    assert.equal(redis('PEXPIREAT', key, expiresAt), '1');
  }
  assert.ok((await stream.frame()) === 'event: tracking-not-found\ndata: {"code":"track_not_found"}',
    'Expiry did not produce the expected terminal event.');
  assert.ok(await stream.frame() === null, 'Expiry did not end the SSE response.');
  await problem(await fetchLocal(endpoint(track.trackId, track.trackToken)), 404, 'track_not_found');
});
