import assert from "node:assert/strict";
import { test } from "node:test";
import { usageDocumentId, visitorId } from "../services/usage-analytics.js";

test("visitor headers accept only a single nonempty UUID", () => {
    const id = "550e8400-e29b-41d4-a716-446655440000";
    assert.equal(visitorId(id.toUpperCase()), id);
    for (const value of [undefined, [id], "not-a-uuid", "00000000-0000-0000-0000-000000000000", id + ", " + id]) {
        assert.equal(visitorId(value), undefined);
    }
});

test("Google Play deduplication matches the shared Cosmos identity contract", () => {
    assert.equal(usageDocumentId("550e8400-e29b-41d4-a716-446655440000"),
        "googlePlay:a3a9e1ed9732cab28868127be00f1ce921acaefdd5c3b23a6e9e0072bd9c1a34");
});
