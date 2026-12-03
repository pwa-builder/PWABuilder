// Turns a packaging failure into what the publish pane shows the user: a title, a short searchable
// description, a stack trace for the copy button, and an optional link. It is kept here, as a pure
// function, so it can be tested and so a malformed error can never crash the error handler itself.
//
// Before this, the handler read err.stack and err.response directly. Errors that carried neither
// (a plain Error, a rejected fetch) made the handler throw while reporting an error, so the user saw
// nothing or a broken pane. The most common case, a failed fetch to the packaging service, was shown
// to the user as the raw text "Failed to fetch". See issues 6697 and 6698.

export interface StoreErrorDisplay {
    title: string;
    quickDesc: string;
    stackTrace: string;
    hyperlinkText: string | null;
    hyperlinkUrl: string | null;
}

const NEW_ISSUE_URL = "https://github.com/pwa-builder/PWABuilder/issues/new/choose";

// The browser's wording for "the request never reached the server", across engines.
const NETWORK_FAILURE_MESSAGES = [
    "Failed to fetch",
    "Load failed",
    "NetworkError when attempting to fetch resource.",
];

export function describeStoreError(err: any, selectedStore: string | undefined, url: string): StoreErrorDisplay {
    const base = `Running analysis on ${url}\n`;
    const message = err && typeof err.message === "string" ? err.message : "";

    // A failed fetch means the browser could not reach the packaging service at all: it is down,
    // unreachable, or blocked by the network. Nothing is wrong with the user's PWA, so say so and
    // suggest a retry instead of showing the raw "Failed to fetch".
    if (NETWORK_FAILURE_MESSAGES.includes(message)) {
        return {
            title: "Couldn't reach the packaging service",
            quickDesc: "We couldn't reach PWABuilder's packaging service to build your Store package. This is usually temporary. Please wait a moment and try again. If it keeps happening, open an issue so we can look into it.",
            stackTrace: `${base}The network request to the packaging service failed (${message}).`,
            hyperlinkText: "Open an issue on GitHub",
            hyperlinkUrl: NEW_ISSUE_URL,
        };
    }

    if (selectedStore === "Windows") {
        const stack = err && typeof err.stack === "string" ? err.stack : "";
        if (stack) {
            const atIndex = stack.indexOf(" at ");
            const detailsIndex = stack.indexOf("Details:");
            const title = stack.split(",")[0] || message || "Error generating package";
            const quickDesc = detailsIndex >= 0
                ? stack.slice(detailsIndex + 8, atIndex > detailsIndex ? atIndex : undefined).trim()
                : "";
            return {
                title,
                quickDesc: quickDesc || message || title,
                stackTrace: base + (atIndex >= 0 ? stack.slice(atIndex + 1) : stack),
                hyperlinkText: null,
                hyperlinkUrl: null,
            };
        }
        return {
            title: message || "Error generating package",
            quickDesc: message || "The Store packaging service returned an error.",
            stackTrace: `${base}No stack trace available`,
            hyperlinkText: null,
            hyperlinkUrl: null,
        };
    }

    if (selectedStore === "Android") {
        const job = err && err.packageJob ? err.packageJob : null;
        const errors = job && Array.isArray(job.errors) ? job.errors : [];
        const logs = job && Array.isArray(job.logs) ? job.logs : [];
        const title = (err && err.message) || "Error generating package";
        const joinedErrors = errors.join(", ");
        return {
            title,
            quickDesc: errors[0] || joinedErrors || title,
            stackTrace: base + logs.join("\n"),
            hyperlinkText: null,
            hyperlinkUrl: null,
        };
    }

    // Any other error. It may or may not carry an HTTP response; read it defensively so reporting the
    // error never throws. The iOS and Windows publish services attach the backend's explanation to the
    // response as stack_trace, so surface it: it is the actual reason, not just a status code.
    const response = err && err.response;
    if (response) {
        const detail = typeof response.stack_trace === "string" ? response.stack_trace.trim() : "";
        const shortDetail = detail.length > 400 ? `${detail.slice(0, 400)}...` : detail;
        return {
            title: response.statusText || "Error generating package",
            quickDesc: `Status code: ${response.status}.${shortDetail ? ` ${shortDetail}` : ""}`,
            stackTrace: base + (detail || (err && err.stack ? err.stack : "")),
            hyperlinkText: null,
            hyperlinkUrl: null,
        };
    }
    return {
        title: message || "Error generating package",
        quickDesc: message || "An unexpected error occurred while generating your package.",
        stackTrace: base + (err && err.stack ? err.stack : "No stack trace available"),
        hyperlinkText: null,
        hyperlinkUrl: null,
    };
}
