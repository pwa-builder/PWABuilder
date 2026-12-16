import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import test from "node:test";

test("Cosmos usage retains only the latest hashed activity and tolerates duplicates and outages", async t => {
    const records = new Map();
    const writes = [];
    let unavailable = false;
    const conflict = code => Object.assign(new Error("SDK failure"), { code });
    const store = {
        items: {
            async create(document, options) {
                assert.ok(options.abortSignal instanceof AbortSignal);
                if (unavailable) throw conflict(503);
                if (records.has(document.id)) throw conflict(409);
                records.set(document.id, { ...document });
            },
        },
        item(id, partition) {
            assert.equal(partition, id);
            return {
                async patch(body, options) {
                    assert.ok(options.abortSignal instanceof AbortSignal);
                    writes.push(body);
                    const document = records.get(id);
                    const day = body.operations[0].value;
                    assert.equal(body.condition, `FROM c WHERE c.lastDay < '${day}'`);
                    if (document.lastDay >= day) throw conflict(412);
                    document.lastDay = day;
                },
            };
        },
    };
    globalThis[Symbol.for("usage-cosmos-test")] = store;
    const hooks = registerHooks({
        resolve(specifier, context, next) {
            if (specifier === "@azure/cosmos") {
                return {
                    shortCircuit: true,
                    url: "data:text/javascript," + encodeURIComponent(`
                        export class CosmosClient {
                            database() { return { container() { return globalThis[Symbol.for("usage-cosmos-test")]; } }; }
                        }
                    `),
                };
            }
            return next(specifier, context);
        },
    });
    const previousEndpoint = process.env.USAGE_COSMOS_ENDPOINT;
    const previousDatabase = process.env.USAGE_COSMOS_DATABASE;
    process.env.USAGE_COSMOS_ENDPOINT = "https://usage.invalid";
    process.env.USAGE_COSMOS_DATABASE = "usage-test";
    t.after(() => {
        hooks.deregister();
        delete globalThis[Symbol.for("usage-cosmos-test")];
        if (previousEndpoint === undefined) delete process.env.USAGE_COSMOS_ENDPOINT;
        else process.env.USAGE_COSMOS_ENDPOINT = previousEndpoint;
        if (previousDatabase === undefined) delete process.env.USAGE_COSMOS_DATABASE;
        else process.env.USAGE_COSMOS_DATABASE = previousDatabase;
    });
    t.mock.timers.enable({ apis: ["Date"], now: new Date("2026-12-13T23:59:59Z") });
    const { recordGooglePlayUsage } = await import("../services/usage-analytics.js");
    const visitor = "550e8400-e29b-41d4-a716-446655440000";
    await recordGooglePlayUsage(visitor);
    await recordGooglePlayUsage(visitor.toUpperCase());
    t.mock.timers.setTime(new Date("2026-12-14T00:00:00Z").getTime());
    await recordGooglePlayUsage(visitor);
    t.mock.timers.setTime(new Date("2026-12-13T23:59:59Z").getTime());
    await recordGooglePlayUsage(visitor);
    assert.deepEqual([...records.values()], [
        { id: "coverage:googlePlay", type: "coverage", metric: "googlePlay", lastDay: "2026-12-13", ttl: -1 },
        {
            id: "googlePlay:a3a9e1ed9732cab28868127be00f1ce921acaefdd5c3b23a6e9e0072bd9c1a34",
            type: "usage", metric: "googlePlay", lastDay: "2026-12-14", ttl: 800 * 86400,
        },
    ]);
    assert.equal(writes.length, 3);
    assert.ok(!JSON.stringify([...records]).includes(visitor));
    unavailable = true;
    const errors = t.mock.method(console, "error", () => {});
    await assert.doesNotReject(recordGooglePlayUsage(visitor));
    assert.equal(errors.mock.callCount(), 1);
    assert.ok(!JSON.stringify(errors.mock.calls).includes(visitor));
});
