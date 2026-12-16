import assert from "node:assert/strict";
import { test } from "node:test";
import { classifyGooglePlayFailure, failureExcerpt, googlePlayIssueTitle } from "../src/script/utils/google-play-failure.ts";
import { packageSupportIssueBody } from "../src/script/utils/package-job-access.ts";

// The real messages the Google Play packaging service emits, mapped to the category each should get.
const cases = [
    ["Your web app is blocking PWABuilder from accessing your app's images, serving 403 Forbidden errors", "web-host-blocking"],
    ["Cloudflare is blocking PWABuilder from accessing your app's images.", "web-host-blocking"],
    ["It appears your web app manifest is broken. Your web app returned HTML instead of JSON.", "broken-manifest"],
    ["One or more images in your web manifest appear to be missing or invalid.", "image-problem"],
    ["PWABuilder's Bubblewrap couldn't figure out the MIME type for one of the images in your web manifest.", "image-problem"],
    ["Error signing the app bundle due to what appears to be an invalid signing key file.", "signing-key"],
    ["Signing mode is 'mine', but no signing key file was supplied.", "signing-key"],
    ["Cannot enqueue Google Play package because the queue is too long. Current queue length: 500", "queue-full"],
    ["REDIS_HOST environment variable is not set.", "service-error"],
    ["Error uploading package zip file to Azure Blob Storage.", "service-error"],
    ["Error during package creation", "service-error"],
    ["Something nobody has seen before happened", "unknown"]
];

test("every known failure message is named, unknowns fall back", () => {
    for (const [message, expected] of cases) {
        assert.equal(classifyGooglePlayFailure(message).category, expected, message);
    }
    assert.equal(classifyGooglePlayFailure("").category, "unknown");
    assert.equal(classifyGooglePlayFailure(null).category, "unknown");
});

test("the most specific cause wins over the generic service error", () => {
    const mixed = "Error during package creation\nError signing the app bundle due to what appears to be an invalid signing key file.";
    assert.equal(classifyGooglePlayFailure(mixed).category, "signing-key");
});

test("the generic Bubblewrap 403 diagnostic line does not brand a failure as host blocking", () => {
    // packageCreator logs this question for every failure, including a confirmed key or manifest problem.
    const diagnostic = "Unable to generate app package due to error. Checking if error is 403 Forbidden, timeout, wrong content-type, or invalid image MIME error.";
    assert.equal(classifyGooglePlayFailure(diagnostic).category, "unknown");
    assert.equal(classifyGooglePlayFailure(`${diagnostic}\nError signing the app bundle due to what appears to be an invalid signing key file.`).category, "signing-key");
    // A truly confirmed blocking message is still caught.
    assert.equal(classifyGooglePlayFailure("Your web app is blocking PWABuilder from accessing your app's images, serving 403 Forbidden errors").category, "web-host-blocking");
});

test("a recovered image warning does not beat the terminal failure", () => {
    const logs = [
        "[warn]: One or more images in your web manifest appear to be missing or invalid. PWABuilder will retry using its image proxy service, which may provide a clearer error message.",
        "[error]: Error uploading package zip file to Azure Blob Storage."
    ].join("\n");
    assert.equal(classifyGooglePlayFailure(logs).category, "service-error");
    // But a confirmed image failure after the retry still classifies as an image problem.
    const confirmed = [
        "[warn]: One or more images in your web manifest appear to be missing or invalid. PWABuilder will retry using its image proxy service.",
        "[error]: PWABuilder's Bubblewrap couldn't figure out the MIME type for one of the images in your web manifest."
    ].join("\n");
    assert.equal(classifyGooglePlayFailure(confirmed).category, "image-problem");
});

test("the signing key hint does not tell an existing app to generate a new key", () => {
    const hint = classifyGooglePlayFailure("Error signing the app bundle due to what appears to be an invalid signing key file.").hint;
    assert.ok(/existing google play app/i.test(hint));
    assert.ok(/key reset/i.test(hint));
});

test("the bug report title is differentiated per category", () => {
    const manifest = googlePlayIssueTitle(classifyGooglePlayFailure("web app manifest is broken"));
    const image = googlePlayIssueTitle(classifyGooglePlayFailure("MIME type for one of the images"));
    assert.notEqual(manifest, image);
    assert.ok(manifest.startsWith("Google Play packaging failed:"));
});

test("user-fixable causes carry a hint, service failures do not", () => {
    assert.ok(classifyGooglePlayFailure("web app manifest is broken").userFixable);
    assert.ok(classifyGooglePlayFailure("web app manifest is broken").hint);
    assert.equal(classifyGooglePlayFailure("REDIS_HOST environment variable is not set.").userFixable, false);
});

test("the excerpt keeps error lines, drops secret-looking lines, and is capped", () => {
    const lines = [
        "2026-12-02 [info]: starting",
        "2026-12-02 [error]: It appears your web app manifest is broken",
        "2026-12-02 [error]: signing key passphrase was Hunter2",
        "2026-12-02 [error]: It appears your web app manifest is broken"
    ];
    const excerpt = failureExcerpt(lines);
    assert.ok(excerpt.includes("manifest is broken"));
    assert.ok(!/passphrase|Hunter2/i.test(excerpt));
    assert.ok(!excerpt.includes("starting"));
    // The duplicate error line is only kept once.
    assert.equal(excerpt.split("manifest is broken").length - 1, 1);
});

test("the excerpt cannot break out of the report code fence or inject a link", () => {
    const nasty = failureExcerpt(["[error]: failed ```\n](https://attacker.test) and `code`"]);
    assert.ok(!nasty.includes("```"));
    assert.ok(!nasty.includes("]("));
    assert.ok(!nasty.includes("`"));
});

test("an enriched report names the problem and the app without leaking anything", () => {
    const reference = "d3b138af-7e9b-44b3-95c0-fd78838c09df";
    const body = packageSupportIssueBody(reference, {
        summary: "broken web manifest",
        pwaUrl: "https://example.com",
        excerpt: "It appears your web app manifest is broken"
    });
    assert.ok(body.includes("What went wrong: broken web manifest"));
    assert.ok(body.includes("App URL: https://example.com"));
    assert.ok(body.includes("manifest is broken"));
    assert.ok(body.includes(`/admin/package-jobs/${reference}`));
    assert.ok(body.includes("Do not include signing keys"));
});

test("a non-http app url and markdown in the summary are refused", () => {
    const body = packageSupportIssueBody(null, {
        summary: "broken ](https://attacker.test) manifest",
        pwaUrl: "javascript:alert(1)"
    });
    assert.ok(!body.includes("App URL:"));
    assert.ok(!body.includes("](https://attacker.test)"));
});

test("with no details the report is byte identical to before", () => {
    const reference = "d3b138af-7e9b-44b3-95c0-fd78838c09df";
    assert.equal(packageSupportIssueBody(reference), packageSupportIssueBody(reference, undefined));
});
