import assert from "node:assert/strict";
import { createServer } from "node:http";
import { test } from "node:test";
import { app, effects, PackageJobProcessor } from "./fixtures/isolated-app.mjs";
import { validOptions } from "./fixtures/android-package-options.js";
import { PackageJobLogger } from "../models/packageJobLogger.js";

test("enqueue, status and download separate owner credentials from public support references", async () => {
    const server = createServer(app);
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    const origin = `http://127.0.0.1:${server.address().port}`;
    try {
        const enqueue = await fetch(`${origin}/enqueuePackageJob`, {
            method: "POST", headers: { "Content-Type": "application/json", "x-pwabuilder-visitor-id": "550e8400-e29b-41d4-a716-446655440000" },
            body: JSON.stringify({ ...validOptions(), signingMode: "new", signing: {
                alias: "private-alias", keyPassword: "private-key-password", storePassword: "private-store-password",
                fullName: "Example Publisher", organization: "Example", organizationalUnit: "Engineering", countryCode: "US"
            } })
        });

        assert.equal(enqueue.status, 200);
        assert.equal(effects.usage.length, 0);
        assert.equal(effects.enqueued.at(-1).analyticsInfo.visitorId, "550e8400-e29b-41d4-a716-446655440000");
        assert.equal(enqueue.headers.get("cache-control"), "no-store");
        const receipt = await enqueue.json();
        assert.ok(receipt.accessToken);
        const stored = effects.stored.get(receipt.id);
        assert.ok(!("packageOptions" in stored));
        const allPersisted = JSON.stringify([...effects.stored]);
        assert.ok(!allPersisted.includes("550e8400-e29b-41d4-a716-446655440000"));
        for (const secret of ["private-key-password", "private-store-password", "private-alias", receipt.accessToken]) {
            assert.ok(!allPersisted.includes(secret));
        }
        assert.equal(effects.expirations.get(`package-owner:${receipt.id}`), 72 * 60 * 60);
        assert.equal(effects.expirations.get(`package-diagnostics:${receipt.supportReference}`), 14 * 86400);

        const jobUrl = `${origin}/getPackageJob?id=${encodeURIComponent(receipt.id)}`;
        for (const token of [null, "another-user", receipt.supportReference]) {
            const response = await fetch(jobUrl, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
            assert.equal(response.status, 403);
            assert.equal(response.headers.get("cache-control"), "no-store");
        }
        const auth = { Authorization: `Bearer ${receipt.accessToken}` };
        const diagnosticsUrl = `${origin}/packageJobDiagnostics?id=${encodeURIComponent(receipt.id)}`;
        const diagnosticsRequest = (events, headers = auth) => fetch(diagnosticsUrl, {
            method: "POST", headers: { ...headers, "Content-Type": "application/json" },
            body: JSON.stringify(events)
        });
        const event = { event: "poll-failed", phase: "request", errorName: "TypeError", online: false, visibility: "hidden", elapsedMs: 5000 };
        assert.equal((await diagnosticsRequest([event], {})).status, 403);
        assert.equal((await diagnosticsRequest([event])).status, 204);
        assert.equal((await diagnosticsRequest([{ ...event, message: "private-key-password" }])).status, 400);
        assert.equal((await diagnosticsRequest([{ ...event, event: "private-key-password" }])).status, 400);
        assert.equal((await diagnosticsRequest([{ ...event, status: -1 }])).status, 400);
        assert.equal((await diagnosticsRequest([{ ...event, constructor: "private-key-password" }])).status, 400);
        assert.equal((await diagnosticsRequest(Array(21).fill(event))).status, 400);
        assert.ok(effects.diagnosticLogs.get(receipt.supportReference).some(line =>
            line.includes("poll-failed") && line.includes("online=false") && line.includes("TypeError")));
        assert.ok(!JSON.stringify([...effects.diagnosticLogs]).includes("private-key-password"));
        const status = await fetch(jobUrl, { headers: auth });
        assert.equal(status.status, 200);
        const publicJob = await status.json();
        assert.equal(publicJob.supportReference, receipt.supportReference);
        assert.ok(!("packageOptions" in publicJob));
        assert.ok(!("uploadedBlobFileName" in publicJob));
        assert.ok(!("accessToken" in publicJob));

        stored.status = "Completed";
        stored.uploadedBlobFileName = "test.zip";
        stored.downloadAvailable = true;
        const zipUrl = `${origin}/downloadPackageZip?id=${encodeURIComponent(receipt.id)}`;
        assert.equal((await fetch(zipUrl)).status, 403);
        assert.equal((await fetch(zipUrl, { method: "HEAD" })).status, 403);
        assert.equal(effects.downloads, 0);
        const download = await fetch(zipUrl, { headers: auth });
        assert.equal(download.status, 200);
        assert.equal(await download.text(), "test zip");
        assert.equal(download.headers.get("cache-control"), "no-store");
        assert.equal(effects.downloads, 1);
        await new Promise(resolve => setImmediate(resolve));
        const downloadLogs = effects.diagnosticLogs.get(receipt.supportReference);
        assert.ok(downloadLogs.some(line => line.includes("server-download-started")));
        assert.ok(downloadLogs.some(line => line.includes("server-download-finished") && line.includes("bytes=8")));
        for (const failure of ["open", "stream"]) {
            effects.downloadFailure = failure;
            const failedDownload = await fetch(zipUrl, { headers: auth });
            assert.equal(failedDownload.status, 500);
            await failedDownload.text();
        }
        effects.downloadFailure = null;
        effects.downloadFailure = "partial";
        const partial = await fetch(zipUrl, { headers: auth });
        assert.equal(partial.status, 200);
        await assert.rejects(() => partial.text());
        effects.downloadFailure = null;
        const failureLogs = effects.diagnosticLogs.get(receipt.supportReference);
        assert.ok(failureLogs.some(line => line.includes("server-download-failed") && line.includes("BlobNotFound") && line.includes("status=404")));
        assert.ok(failureLogs.some(line => line.includes("server-download-failed") && line.includes("phase=stream")));
        assert.ok(!JSON.stringify(failureLogs).includes("private-artifact"));
        assert.ok(!JSON.stringify(failureLogs).includes("private stream failure"));
        assert.ok(failureLogs.some(line => line.includes("server-download-failed") && line.includes("bytes=4")));
        effects.downloadFailure = "aborted";
        const closed = new Promise(resolve => { effects.onDownloadClosed = resolve; });
        const abandoned = await fetch(zipUrl, { headers: auth });
        const reader = abandoned.body.getReader();
        await reader.read();
        await reader.cancel();
        await closed;
        assert.ok(effects.diagnosticLogs.get(receipt.supportReference)
            .some(line => line.includes("server-download-aborted") && line.includes("bytes=4")));
        effects.onDownloadClosed = null;
        effects.downloadFailure = null;
        const abortCount = () => effects.diagnosticLogs.get(receipt.supportReference)
            .filter(line => line.includes("server-download-aborted")).length;
        const previousAborts = abortCount();
        effects.downloadFailure = "delayed";
        const opening = new Promise(resolve => { effects.onDownloadOpened = resolve; });
        let releaseDownload;
        effects.downloadGate = new Promise(resolve => { releaseDownload = resolve; });
        let lateStreamDestroyed = false;
        effects.onDownloadClosed = () => { lateStreamDestroyed = true; };
        const responseClosed = new Promise(resolve => {
            server.once("request", (_request, response) => response.once("close", resolve));
        });
        const cancellation = new AbortController();
        const pendingDownload = fetch(zipUrl, { headers: auth, signal: cancellation.signal });
        try {
            await opening;
            cancellation.abort();
            await assert.rejects(pendingDownload, error => error.name === "AbortError");
            await responseClosed;
            releaseDownload();
            await new Promise(resolve => setImmediate(resolve));
            assert.equal(abortCount(), previousAborts + 1);
            assert.equal(lateStreamDestroyed, true);
        } finally {
            releaseDownload();
            effects.onDownloadOpened = null;
            effects.onDownloadClosed = null;
            effects.downloadFailure = null;
        }
        effects.diagnosticFailure = true;
        assert.equal((await diagnosticsRequest([event])).status, 503);
        const unloggedDownload = await fetch(zipUrl, { headers: auth });
        assert.equal(await unloggedDownload.text(), "test zip");
        effects.diagnosticFailure = false;
        effects.stored.get(`package-owner:${receipt.id}`).expiresAt = Date.now() - 1;
        assert.equal((await fetch(zipUrl, { headers: auth })).status, 403);
        assert.equal((await diagnosticsRequest([event])).status, 403);

        effects.stored.set("googleplaypackagejob:legacy:123", { packageOptions: { signing: { keyPassword: "legacy-secret" } } });
        const legacy = await fetch(`${origin}/getPackageJob?id=googleplaypackagejob:legacy:123`, { headers: auth });
        assert.equal(legacy.status, 403);
        assert.ok(!(await legacy.text()).includes("legacy-secret"));
    } finally {
        await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
    }
});

test("native POST downloads require the same unexpired owner credential without URL credentials", async () => {
    const server = createServer(app);
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    const origin = `http://127.0.0.1:${server.address().port}`;
    try {
        const enqueue = await fetch(`${origin}/enqueuePackageJob`, {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify(validOptions())
        });
        const receipt = await enqueue.json();
        const stored = effects.stored.get(receipt.id);
        const zipUrl = `${origin}/downloadPackageZip?id=${encodeURIComponent(receipt.id)}`;
        const post = (authorization) => fetch(zipUrl, {
            method: "POST",
            body: new URLSearchParams(authorization === undefined ? {} : { authorization })
        });
        const downloadsBefore = effects.downloads;
        for (const authorization of [undefined, "", `Bearer ${"z".repeat(43)}`, `Bearer ${receipt.supportReference}`]) {
            assert.equal((await post(authorization)).status, 403);
        }
        assert.equal(effects.downloads, downloadsBefore);
        const owner = `Bearer ${receipt.accessToken}`;
        assert.equal((await fetch(zipUrl, {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ authorization: owner })
        })).status, 415);
        assert.equal((await post(owner)).status, 400);
        stored.status = "Failed";
        assert.equal((await post(owner)).status, 400);
        stored.status = "Completed";
        stored.uploadedBlobFileName = "synthetic.zip";
        stored.downloadAvailable = true;
        const response = await post(owner);
        assert.equal(response.status, 200);
        assert.equal(response.headers.get("content-type"), "application/zip");
        assert.match(response.headers.get("content-disposition"), /^attachment;/);
        assert.equal(response.headers.get("cache-control"), "no-store");
        assert.equal(response.headers.get("referrer-policy"), "no-referrer");
        assert.equal(await response.text(), "test zip");
        assert.equal(effects.downloads, downloadsBefore + 1);
        assert.equal((await fetch(`${zipUrl}&authorization=${encodeURIComponent(owner)}`)).status, 403);
        assert.equal((await fetch(`${origin}/getPackageJob?id=${encodeURIComponent(receipt.id)}`, {
            method: "GET"
        })).status, 403);
        const diagnostics = await fetch(`${origin}/packageJobDiagnostics?id=${encodeURIComponent(receipt.id)}`, {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ authorization: owner })
        });
        assert.equal(diagnostics.status, 403);
        effects.stored.get(`package-owner:${receipt.id}`).expiresAt = Date.now() - 1;
        assert.equal((await post(owner)).status, 403);
        assert.ok(!JSON.stringify([...effects.diagnosticLogs]).includes(receipt.accessToken));
    } finally {
        await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
    }
});

test("worker completion and terminal failure never persist signing inputs", async () => {
    const processor = new PackageJobProcessor();
    for (const terminal of ["Completed", "Failed"]) {
        const job = {
            id: `googleplaypackagejob:example.com:${terminal}`,
            supportReference: terminal === "Completed" ? "dc217d3b-0855-46d5-84a8-582391213fa3" : "c9eccd6b-7a72-46c9-94ab-2cd76a6bde2f",
            pwaUrl: "https://example.com", analysisId: null, status: "InProgress",
            createdAt: new Date().toISOString(), retryCount: 2,
            packageOptions: { ...validOptions(), analyticsInfo: { visitorId: "550e8400-e29b-41d4-a716-446655440000" }, signing: {
                countryCode: "US", file: "data:application/octet-stream;base64,cHJpdmF0ZQ==",
                keyPassword: "private-key-password", storePassword: "private-store-password", alias: "private-alias"
            } },
            uploadedBlobFileName: null, logs: [], errors: []
        };
        const logger = new PackageJobLogger(job);
        const previousUsage = effects.usage.length;
        if (terminal === "Completed") {
            await processor.jobCompleted(job, "dummy.zip", logger);
        } else {
            await processor.retryJobOrMarkAsFailed(job, "private-key-password", logger);
        }
        assert.equal(effects.usage.length, previousUsage + (terminal === "Completed" ? 1 : 0));
        const stored = effects.stored.get(job.id);
        const diagnostic = effects.stored.get(`package-diagnostics:${job.supportReference}`);
        assert.equal(stored.status, terminal);
        assert.equal(diagnostic.status, terminal);
        assert.ok(!("packageOptions" in stored));
        for (const secret of ["private-key-password", "private-store-password", "private-alias", "cHJpdmF0ZQ=="]) {
            assert.ok(!JSON.stringify([stored, diagnostic]).includes(secret));
        }
        assert.ok(!JSON.stringify(diagnostic).includes("private-artifact.zip"));
        assert.ok(effects.expirations.get(job.id) <= 72 * 60 * 60);
        assert.ok(effects.expirations.get(job.id) > 72 * 60 * 60 - 5);

        job.createdAt = new Date(Date.now() - 48 * 60 * 60 * 1000).toISOString();
        await processor.jobProgressed({ level: "info", message: "Saving existing job status" }, job, logger);
        assert.ok(effects.expirations.get(job.id) <= 24 * 60 * 60);
        assert.ok(effects.expirations.get(job.id) > 24 * 60 * 60 - 5);
    }
});
