import { createHash } from "node:crypto";
import { CosmosClient, Container } from "@azure/cosmos";
import { ManagedIdentityCredential } from "@azure/identity";

let container: Container | undefined;
let coverageReady = false;

export function visitorId(value: unknown): string | undefined {
    return typeof value === "string" && /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(value) &&
        value !== "00000000-0000-0000-0000-000000000000" ? value.toLowerCase() : undefined;
}

export function usageDocumentId(id: string): string {
    return "googlePlay:" + createHash("sha256").update(id.toLowerCase()).digest("hex");
}

function getContainer(): Container {
    if (!container) {
        const endpoint = process.env.USAGE_COSMOS_ENDPOINT;
        const database = process.env.USAGE_COSMOS_DATABASE;
        const name = process.env.USAGE_COSMOS_CONTAINER || "usage";
        if (!endpoint || !database) {
            throw new Error("Usage Cosmos endpoint and database are not configured.");
        }
        // The Cosmos SDK handles Entra token refresh and transient retries; no account keys in Azure.
        const clientId = process.env.AZURE_MANAGED_IDENTITY_APPLICATION_ID || process.env.AZURE_CLIENT_ID;
        const client = new CosmosClient({
            endpoint,
            aadCredentials: new ManagedIdentityCredential(clientId ? { clientId } : {}),
            connectionPolicy: { requestTimeout: 10_000 },
        });
        container = client.database(database).container(name);
    }
    return container;
}

async function createIfAbsent(store: Container, document: { id: string; type: string; metric: string; lastDay: string; ttl: number }, signal: AbortSignal): Promise<boolean> {
    try {
        await store.items.create(document, { abortSignal: signal });
        return true;
    } catch (error) {
        if (error instanceof Error && "code" in error && error.code === 409) {
            return false;
        }
        throw error;
    }
}

/** Called only after successful generation, never on enqueue, polling or download. */
export async function recordGooglePlayUsage(value: unknown): Promise<void> {
    const id = visitorId(value);
    if (!id) {
        return;
    }
    try {
        const store = getContainer();
        const signal = AbortSignal.timeout(5_000);
        const day = new Date().toISOString().slice(0, 10);
        if (!coverageReady) {
            await createIfAbsent(store, {
                id: "coverage:googlePlay", type: "coverage", metric: "googlePlay", lastDay: day, ttl: -1,
            }, signal);
            coverageReady = true;
        }
        const document = {
            id: usageDocumentId(id), type: "usage", metric: "googlePlay", lastDay: day, ttl: 800 * 86400,
        };
        if (!await createIfAbsent(store, document, signal)) {
            try {
                await store.item(document.id, document.id).patch({
                    operations: [{ op: "set", path: "/lastDay", value: day }],
                    condition: `FROM c WHERE c.lastDay < '${day}'`,
                }, { abortSignal: signal });
            } catch (error) {
                if (!(error instanceof Error && "code" in error && error.code === 412)) {
                    throw error;
                }
            }
        }
    } catch (error) {
        // Do not leak SDK request diagnostics or turn telemetry failure into a packaging retry.
        console.error("Unable to persist Google Play usage analytics.", error instanceof Error ? error.name : "UnknownError");
    }
}
