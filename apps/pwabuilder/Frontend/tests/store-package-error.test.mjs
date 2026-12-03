import assert from "node:assert/strict";
import { test } from "node:test";
import { describeStoreError } from "../src/script/utils/store-package-error.ts";

const URL = "https://example.com";

test("a failed fetch is shown as the service being unreachable, not raw 'Failed to fetch'", () => {
    const d = describeStoreError(new TypeError("Failed to fetch"), "Windows", URL);
    assert.notEqual(d.title, "Failed to fetch");
    assert.match(d.title, /packaging service/i);
    assert.match(d.quickDesc, /try again/i);
    assert.equal(d.hyperlinkUrl, "https://github.com/pwa-builder/PWABuilder/issues/new/choose");
});

test("a Windows error with a stack is parsed into a title and a readable reason", () => {
    const err = new Error("");
    err.stack = "ManifestError, something failed Details: your start_url is unreachable at Foo (bar.js:1:1)";
    const d = describeStoreError(err, "Windows", URL);
    assert.equal(d.title, "ManifestError");
    assert.equal(d.quickDesc, "your start_url is unreachable");
    assert.match(d.stackTrace, /at Foo/);
});

test("a Windows error with no stack does not crash and still shows a message", () => {
    const err = { message: "The Windows packaging service returned 500" };
    const d = describeStoreError(err, "Windows", URL);
    assert.equal(d.title, "The Windows packaging service returned 500");
    assert.ok(d.quickDesc.length > 0);
});

test("an error with neither response nor stack does not crash the handler", () => {
    // This shape used to throw on response.statusText and err.stack, so the user saw nothing.
    assert.doesNotThrow(() => describeStoreError({ message: "boom" }, "", URL));
    const d = describeStoreError({ message: "boom" }, "", URL);
    assert.equal(d.title, "boom");
    assert.match(d.stackTrace, /No stack trace available/);
});

test("an Android job error surfaces the first job error, and a missing job does not crash", () => {
    const withJob = describeStoreError({ message: "Error generating package", packageJob: { errors: ["manifest is broken", "and more"], logs: ["[error] x"] } }, "Android", URL);
    assert.equal(withJob.quickDesc, "manifest is broken");
    assert.doesNotThrow(() => describeStoreError({ message: "Error generating package" }, "Android", URL));
});

test("a response-bearing error reports its status without reading missing fields", () => {
    const d = describeStoreError({ response: { status: 502, statusText: "Bad Gateway" } }, "iOS", URL);
    assert.equal(d.title, "Bad Gateway");
    assert.match(d.quickDesc, /502/);
});

test("an iOS backend explanation on the response is surfaced, not just the status code", () => {
    // generateIOSPackage attaches the backend body to response.stack_trace; it is the real reason.
    const d = describeStoreError({ response: { status: 400, statusText: "Bad Request", stack_trace: "Your bundle id is already taken" } }, "iOS", URL);
    assert.match(d.quickDesc, /400/);
    assert.match(d.quickDesc, /bundle id is already taken/);
    assert.match(d.stackTrace, /bundle id is already taken/);
});

test("a very long backend explanation is capped in the toast but kept in full in the copy trace", () => {
    const long = "x".repeat(900);
    const d = describeStoreError({ response: { status: 400, statusText: "Bad Request", stack_trace: long } }, "iOS", URL);
    assert.ok(d.quickDesc.length < 500);
    assert.match(d.quickDesc, /\.\.\.$/);
    assert.ok(d.stackTrace.includes(long));
});
