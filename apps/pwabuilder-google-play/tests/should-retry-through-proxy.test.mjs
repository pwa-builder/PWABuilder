import assert from 'node:assert/strict';
import { test } from 'node:test';
import { shouldRetryThroughProxy } from '../utils/should-retry-through-proxy.ts';

// Real Bubblewrap failure messages that PWABuilder can recover from by retrying through its proxy.
const recoverable = [
    ['403 in the message', 'Request failed with status code 403 Forbidden'],
    ['connection refused', 'connect ECONNREFUSED 10.0.0.1:443'],
    ['host not found', 'getaddrinfo ENOTFOUND example.com'],
    ['timeout', 'network timeout at: https://example.com/icon.png ETIMEDOUT'],
    ['socket timeout', 'ESOCKETTIMEDOUT'],
    ['wrong content type', 'Received image with invalid Content-Type of text/html'],
    ['html served where json expected', 'Unexpected token < in JSON at position 0'],
    ['missing or corrupt image', 'Could not find MIME for Buffer <null>']
];

test('recoverable failures retry through the proxy', () => {
    for (const [name, message] of recoverable) {
        assert.equal(shouldRetryThroughProxy(message), true, name);
    }
});

test('a 403 carried only on the error status, not the message, still retries', () => {
    assert.equal(shouldRetryThroughProxy('Request failed', true), true);
    assert.equal(shouldRetryThroughProxy('Request failed', false), false);
});

test('an unrelated failure is not retried', () => {
    assert.equal(shouldRetryThroughProxy('Signing mode is "mine", but no signing key file was supplied.'), false);
    assert.equal(shouldRetryThroughProxy('An error occurred while creating the zip file.'), false);
    assert.equal(shouldRetryThroughProxy(''), false);
});

// The html-for-json retry used to be written as options.pwaUrl.indexOf("run.app/") && message.includes("Unexpected token").
// String.indexOf returns -1 (truthy) when the text is absent, so the guard never excluded anything: the retry already ran
// for every host, run.app or not. These lock in that behavior so the clearer rewrite cannot change it.
test('the html-for-json retry fires for every host, not only run.app', () => {
    assert.equal(shouldRetryThroughProxy('SyntaxError: Unexpected token < in JSON at position 0'), true);
});
