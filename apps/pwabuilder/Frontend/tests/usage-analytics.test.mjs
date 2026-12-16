import assert from 'node:assert/strict';
import { test } from 'node:test';
import { getUsageHeaders, recordVisit } from '../src/script/utils/usage-analytics.ts';

function browser() {
  const data = new Map();
  return {
    localStorage: { getItem: key => data.get(key) ?? null, setItem: (key, value) => data.set(key, value) },
    crypto: globalThis.crypto,
  };
}

test('visits and packaging share one persistent anonymous identity', async () => {
  const first = browser();
  const headers = getUsageHeaders(first);
  assert.match(headers['x-pwabuilder-visitor-id'], /^[0-9a-f-]{36}$/);
  assert.deepEqual(getUsageHeaders(first), headers);
  assert.notDeepEqual(getUsageHeaders(browser()), headers);
  const requests = [];
  await recordVisit(first, async (...args) => { requests.push(args); return new Response(null, { status: 204 }); });
  assert.deepEqual(requests[0][1].headers, headers);
  assert.equal(requests[0][0], '/api/usage/visit');
  assert.equal(requests[0][1].body, undefined);
  assert.equal(requests[0][1].credentials, 'omit');
});

test('blocked browser storage skips analytics without breaking packaging', async () => {
  const blocked = { get localStorage() { throw new Error('Storage disabled'); } };
  assert.deepEqual(getUsageHeaders(blocked), {});
  let called = false;
  await recordVisit(blocked, async () => { called = true; });
  assert.equal(called, false);
});

test('network failures do not break a visit and do not mark it collected', async () => {
  const first = browser();
  await recordVisit(first, async () => { throw new TypeError('Offline'); });
  let retried = false;
  await recordVisit(first, async () => { retried = true; return new Response(null, { status: 204 }); });
  assert.equal(retried, true);
});
