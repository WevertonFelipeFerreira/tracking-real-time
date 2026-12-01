import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import test from 'node:test';
import { chromium } from 'playwright-core';

const origin = new URL(process.env.TRACKING_SMOKE_URL ?? 'http://127.0.0.1:8080').origin;
assert.ok(/^http:\/\/(?:127\.0\.0\.1|localhost)(?::\d+)?$/.test(origin), 'Use a local HTTP origin.');
const tile = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVQIHWP4DwABAQEAG7buVgAAAABJRU5ErkJggg==', 'base64');
const baseTime = Date.now() - 10_000;

function coordinates(version) {
  return {
    time: new Date(baseTime + version * 1000).toISOString(),
    latitude: -23.58828 + (version - 1) * 0.001,
    longitude: -46.64164 + (version - 1) * 0.001,
  };
}

async function request(method, path, body) {
  return fetch(origin + '/api/track' + path, {
    method,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(8000),
  });
}

async function state(page, value) {
  try {
    await page.waitForFunction((state) => document.querySelector('.tracking-card')?.dataset.state === state, value, { timeout: 16000 });
  } catch {
    assert.fail('The tracking page did not reach the ' + value + ' state.');
  }
}

async function markerPosition(page) {
  return page.locator('.courier-marker').evaluate((marker) => marker.style.transform);
}

async function waitForMove(page, previous, version) {
  await page.waitForFunction(({ previous, at }) => {
    const marker = document.querySelector('.courier-marker');
    return marker && marker.style.transform !== previous &&
      document.querySelector('#last-update-time')?.dateTime === at;
  }, { previous, at: coordinates(version).time }, { timeout: 16000 });
}

test('Two browser sessions follow and close a live order through Nginx', { timeout: 90_000 }, async () => {
  const response = await request('POST', '', {
    orderId: randomUUID(),
    coordinates: coordinates(1),
    targetAddress: { latitude: -23.59, longitude: -46.65 },
  });
  assert.equal(response.status, 201);
  const { trackId, trackToken } = await response.json();
  const link = origin + '/acompanhar-pedido/' + trackId + '?trackToken=' + trackToken;
  const browser = await chromium.launch({ channel: process.env.TRACKING_SMOKE_BROWSER ?? 'msedge' });
  let privacyViolation = false;
  let scopedTileReferrers = 0;
  const violations = [];
  const counts = new Map();
  let simulateUnavailable = false;
  let failTiles = false;

  async function openContext(viewport) {
    const context = await browser.newContext({ viewport, serviceWorkers: 'block' });
    await context.addInitScript(() => {
      window.policyViolations = [];
      document.addEventListener('securitypolicyviolation', (event) => {
        window.policyViolations.push(event.effectiveDirective);
      });
      const fetchOriginal = window.fetch.bind(window);
      window.fetch = (input, init) => {
        if (typeof input !== 'string' || !input.startsWith('/api/track/') || !input.includes('/events?')) {
          return fetchOriginal(input, init);
        }
        const disconnect = new AbortController();
        window.interruptTrackingStream = () => disconnect.abort();
        const signal = init?.signal ? AbortSignal.any([init.signal, disconnect.signal]) : disconnect.signal;
        return fetchOriginal(input, { ...init, signal });
      };
    });
    await context.route('**/*', async (route) => {
      const request = route.request();
      const url = new URL(request.url());
      if (url.origin === origin) {
        if (url.pathname.startsWith('/api/')) {
          const page = request.frame().page();
          counts.set(page, (counts.get(page) ?? 0) + 1);
          if (!url.pathname.endsWith('/events') || request.method() !== 'GET') privacyViolation = true;
          if (simulateUnavailable && counts.get(page) < 3) {
            await route.fulfill({
              status: counts.get(page) === 1 ? 429 : 503,
              headers: { 'Retry-After': '1' },
            });
            return;
          }
        }
        await route.continue();
        return;
      }
      const headers = await request.allHeaders();
      if (request.url().includes(trackToken) || Object.values(headers).some((value) => value.includes(trackToken))) {
        privacyViolation = true;
      }
      if (url.origin !== 'https://tile.openstreetmap.org') {
        privacyViolation = true;
        await route.abort();
        return;
      }
      if (headers.referer === origin + '/') scopedTileReferrers++;
      if (failTiles) await route.abort();
      else await route.fulfill({ contentType: 'image/png', body: tile });
    });
    return context;
  }

  try {
    const desktop = await openContext({ width: 1180, height: 800 });
    const mobile = await openContext({ width: 390, height: 780 });
    const first = await desktop.newPage();
    const second = await mobile.newPage();
    await Promise.all([first.goto(link), second.goto(link)]);
    await Promise.all([state(first, 'active'), state(second, 'active')]);
    const firstPosition = await markerPosition(first);
    const secondPosition = await markerPosition(second);
    assert.equal(await first.locator('.destination-marker').count(), 1);
    assert.equal(await second.locator('.destination-marker').count(), 1);
    assert.ok(await second.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
      'Mobile layout has horizontal overflow.');
    const centerButton = second.locator('#center-tracking');
    await centerButton.focus();
    await centerButton.press('Enter');
    assert.equal(await centerButton.textContent().then((text) => text.trim()), 'Centralizar pedido');

    assert.equal((await request('PUT', '/' + trackId, { coordinates: coordinates(2) })).status, 204);
    await Promise.all([waitForMove(first, firstPosition, 2), waitForMove(second, secondPosition, 2)]);

    await mobile.setOffline(true);
    await second.evaluate(() => window.interruptTrackingStream());
    await state(second, 'stale');
    const beforeReconnect = await markerPosition(second);
    assert.equal((await request('PUT', '/' + trackId, { coordinates: coordinates(3) })).status, 204);
    assert.equal((await request('PUT', '/' + trackId, { coordinates: coordinates(4) })).status, 204);
    await mobile.setOffline(false);
    await state(second, 'active');
    await waitForMove(second, beforeReconnect, 4);

    const invalid = await mobile.newPage();
    await invalid.goto(origin + '/acompanhar-pedido/' + trackId + '?trackToken=short');
    await state(invalid, 'not-found');
    assert.equal(counts.get(invalid) ?? 0, 0, 'The invalid link issued an API request.');
    const missing = await mobile.newPage();
    await missing.goto(origin + '/acompanhar-pedido/' + randomUUID() + '?trackToken=' + trackToken);
    await state(missing, 'not-found');
    assert.equal(counts.get(missing), 1);
    await invalid.close();
    await missing.close();

    simulateUnavailable = true;
    failTiles = true;
    const recovered = await desktop.newPage();
    await recovered.goto(link);
    await state(recovered, 'unavailable');
    await state(recovered, 'active');
    assert.equal(counts.get(recovered), 3, 'The client did not recover from both transient statuses.');
    await recovered.locator('#tile-warning').waitFor({ state: 'visible' });
    assert.equal(await recovered.locator('#tracking-status').textContent(), 'A caminho');
    simulateUnavailable = false;
    failTiles = false;

    assert.equal((await request('PUT', '/' + trackId, { status: 'closed' })).status, 204);
    for (const page of [first, second, recovered]) {
      await state(page, 'closed');
      assert.equal(await page.locator('.courier-marker').count(), 0);
      assert.equal(await page.locator('#map-region').isVisible(), false);
      assert.equal(await page.locator('#tracking-status').textContent(), 'Seu pedido chegou!');
      violations.push(...await page.evaluate(() => window.policyViolations));
    }
    const attemptsAfterClosure = counts.get(first);
    await first.waitForTimeout(3500);
    assert.equal(counts.get(first), attemptsAfterClosure, 'A closed order caused a new connection.');

    const closed = await desktop.newPage();
    await closed.goto(link);
    await state(closed, 'closed');
    assert.equal(await closed.locator('#map-region').isVisible(), false);
    assert.ok(await closed.evaluate(() => localStorage.length === 0 && sessionStorage.length === 0 && !document.cookie),
      'The tracking page wrote browser storage.');
    assert.ok(scopedTileReferrers > 0, 'No origin-only tile referrer was observed.');
    assert.equal(privacyViolation, false, 'Unexpected API or external request, or a tracking token in third-party traffic.');
    assert.deepEqual([...new Set(violations)], [], 'The page reported a security policy violation.');
  } catch (error) {
    const message = error.message.replaceAll(trackToken, '[redacted]').replaceAll(trackId, '[redacted]');
    throw new Error(message);
  } finally {
    await browser.close();
  }
});


test('The page handles live connection limits, Redis recovery, and expiry', {
  timeout: 75_000, skip: !process.env.TRACKING_SMOKE_PROJECT,
}, async () => {
  const response = await request('POST', '', {
    orderId: randomUUID(),
    coordinates: coordinates(1),
    targetAddress: { latitude: -23.59, longitude: -46.65 },
  });
  assert.equal(response.status, 201);
  const { trackId, trackToken } = await response.json();
  const link = origin + '/acompanhar-pedido/' + trackId + '?trackToken=' + trackToken;
  const stream = origin + '/api/track/' + trackId + '/events?trackToken=' + trackToken;
  const browser = await chromium.launch({ channel: process.env.TRACKING_SMOKE_BROWSER ?? 'msedge' });
  const listeners = [];

  function compose(...args) {
    try {
      return execFileSync('docker', ['compose', '--project-name', process.env.TRACKING_SMOKE_PROJECT, ...args], {
        encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 30_000,
      }).trim();
    } catch {
      assert.fail('A Docker operation failed against the dedicated smoke environment.');
    }
  }

  function statuses(page) {
    const statuses = [];
    page.on('response', (response) => {
      if (new URL(response.url()).pathname.endsWith('/events')) statuses.push(response.status());
    });
    return statuses;
  }

  try {
    const context = await browser.newContext({ serviceWorkers: 'block' });
    await context.route('https://tile.openstreetmap.org/**', (route) => route.fulfill({
      contentType: 'image/png', body: tile,
    }));
    const concurrentLimit = Number(process.env.TRACKING_SMOKE_SSE_SLOTS ?? 10);
    for (let slot = 0; slot < concurrentLimit; slot++) {
      const listener = new AbortController();
      listeners.push(listener);
      const response = await fetch(stream, {
        headers: { Accept: 'text/event-stream' },
        signal: AbortSignal.any([listener.signal, AbortSignal.timeout(30_000)]),
      });
      assert.equal(response.status, 200, 'Opening an SSE slot failed. Verify the configured limits.');
    }
    const limited = await context.newPage();
    const limitStatuses = statuses(limited);
    await limited.goto(link);
    await state(limited, 'unavailable');
    assert.ok(limitStatuses.includes(429), 'The proxy did not return a live 429 to the browser.');
    await limited.close();
    listeners.forEach((listener) => listener.abort());

    const recovered = await context.newPage();
    const recoveryStatuses = statuses(recovered);
    compose('stop', 'redis');
    try {
      await recovered.goto(link);
      await state(recovered, 'unavailable');
      assert.ok(recoveryStatuses.includes(503), 'The proxy did not return a live 503 to the browser.');
    } finally {
      compose('start', 'redis');
    }
    await state(recovered, 'active');
    assert.equal(await recovered.locator('.courier-marker').count(), 1);

    const hash = createHash('sha256').update(trackToken).digest('hex');
    const keys = ['track:' + trackId + ':' + hash, 'track:index:' + trackId, 'track:events:' + trackId];
    const expiresAt = String(Date.now() + 2000);
    for (const key of keys) {
      assert.equal(compose('exec', '-T', 'redis', 'redis-cli', '--raw', 'PEXPIREAT', key, expiresAt), '1');
    }
    await state(recovered, 'not-found');
    assert.equal(await recovered.locator('.courier-marker').count(), 0);
    assert.equal(await recovered.locator('#map-region').isVisible(), false);
  } catch (error) {
    const message = error.message.replaceAll(trackToken, '[redacted]').replaceAll(trackId, '[redacted]');
    throw new Error(message);
  } finally {
    listeners.forEach((listener) => listener.abort());
    await browser.close();
  }
});
