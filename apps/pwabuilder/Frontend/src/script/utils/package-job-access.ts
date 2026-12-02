interface PackageReceipt {
    id: string;
    supportReference: string;
    accessToken: string;
}

interface OwnerStorage {
    getItem(key: string): string | null;
    setItem(key: string, value: string): void;
}

export function savePackageReceipt(receipt: unknown, storage: OwnerStorage): string {
    if (!isPackageReceipt(receipt)) {
        throw new Error("The packaging service returned an invalid job receipt.");
    }
    storage.setItem(`package-owner:${receipt.id}`, receipt.accessToken);
    storage.setItem(`package-support:${receipt.id}`, receipt.supportReference);
    return receipt.id;
}

export function getPackageAuthorization(jobId: string, storage: OwnerStorage): string {
    const token = storage.getItem(`package-owner:${jobId}`);
    if (!token || !/^[A-Za-z0-9_-]{43}$/.test(token)) {
        throw new Error("This job is only accessible in the browser profile and site that created it. Please create a new package.");
    }
    return `Bearer ${token}`;
}

export interface PackageSupportDetails {
    // Short phrase naming what went wrong, e.g. "broken web manifest".
    summary?: string;
    // The app the package was built for.
    pwaUrl?: string;
    // A short, already-sanitized excerpt of the failure lines.
    excerpt?: string;
}

export function packageSupportIssueBody(reference: string | null, details?: PackageSupportDetails): string {
    const link = reference && /^[0-9a-f-]{36}$/i.test(reference)
        ? `\n\n[Private support diagnostics](https://www.pwabuilder.com/admin/package-jobs/${encodeURIComponent(reference)})`
        : "";

    let diagnosis = "";
    if (details) {
        const parts: string[] = [];
        const summary = sanitizeLine(details.summary);
        if (summary) {
            parts.push(`What went wrong: ${summary}`);
        }
        const url = safeHttpUrl(details.pwaUrl);
        if (url) {
            parts.push(`App URL: ${url}`);
        }
        if (parts.length > 0) {
            diagnosis += `\n\n${parts.join("\n")}`;
        }
        // The excerpt is fenced so Markdown inside it cannot escape; it is also sanitized by its producer.
        const excerpt = (details.excerpt ?? "").replace(/```/g, "").trim();
        if (excerpt) {
            diagnosis += `\n\nDetails:\n\`\`\`\n${excerpt}\n\`\`\``;
        }
    }

    return `I encountered an error creating a Google Play package.${link}${diagnosis}\n\nPlease describe what happened. Do not include signing keys, passwords, or package download links.`;
}

// Strips newlines and Markdown link syntax from a single short field so it cannot break the report layout.
function sanitizeLine(value: string | undefined): string {
    return (value ?? "").toString().replace(/[`\]()\r\n]/g, " ").replace(/\s+/g, " ").trim().slice(0, 120);
}

// Returns the value only when it is a plain http(s) URL, so a crafted value cannot inject Markdown or another scheme.
function safeHttpUrl(value: string | undefined): string {
    const raw = (value ?? "").toString().trim();
    if (!/^https?:\/\/[^\s`\]()<>]+$/i.test(raw)) {
        return "";
    }
    return raw.slice(0, 300);
}

function isPackageReceipt(value: unknown): value is PackageReceipt {
    return typeof value === "object" && value !== null
        && "id" in value && typeof value.id === "string" && value.id.startsWith("googleplaypackagejob:")
        && "supportReference" in value && typeof value.supportReference === "string" && /^[0-9a-f-]{36}$/i.test(value.supportReference)
        && "accessToken" in value && typeof value.accessToken === "string" && /^[A-Za-z0-9_-]{43}$/.test(value.accessToken);
}
