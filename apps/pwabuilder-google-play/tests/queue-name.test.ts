import assert from 'node:assert/strict';
import { test } from 'node:test';
import { resolveQueueName } from '../utils/queue-name.js';

test('resolveQueueName keeps the default queues when no override is set', () => {
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'production' }), 'googleplay-package-jobs-prod');
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'staging' }), 'googleplay-package-jobs-nonprod');
    assert.strictEqual(resolveQueueName({}), 'googleplay-package-jobs-nonprod');
});

test('resolveQueueName uses a valid override, trimming surrounding whitespace', () => {
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'staging', PACKAGE_JOB_QUEUE_NAME: 'googleplay-package-jobs-pr-123' }), 'googleplay-package-jobs-pr-123');
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'production', PACKAGE_JOB_QUEUE_NAME: ' my-queue ' }), 'my-queue');
});

test('resolveQueueName ignores a blank override', () => {
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'production', PACKAGE_JOB_QUEUE_NAME: '' }), 'googleplay-package-jobs-prod');
    assert.strictEqual(resolveQueueName({ NODE_ENV: 'staging', PACKAGE_JOB_QUEUE_NAME: '   ' }), 'googleplay-package-jobs-nonprod');
});

test('resolveQueueName throws for an override that is not a valid queue name', () => {
    const invalidNames = ['ab', 'a'.repeat(64), 'Upper-case', 'has_underscore', 'has space', '-leading', 'trailing-', 'double--hyphen'];
    for (const name of invalidNames) {
        assert.throws(() => resolveQueueName({ NODE_ENV: 'staging', PACKAGE_JOB_QUEUE_NAME: name }), /PACKAGE_JOB_QUEUE_NAME/, name);
    }
});

test('resolveQueueName accepts names at the length limits', () => {
    assert.strictEqual(resolveQueueName({ PACKAGE_JOB_QUEUE_NAME: 'abc' }), 'abc');
    assert.strictEqual(resolveQueueName({ PACKAGE_JOB_QUEUE_NAME: 'a'.repeat(63) }), 'a'.repeat(63));
});
