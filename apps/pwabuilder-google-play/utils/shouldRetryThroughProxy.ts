/**
 * Decides whether a Bubblewrap packaging failure is one PWABuilder can recover from on its own by
 * retrying through its image and manifest proxy, instead of surfacing the failure to the user.
 *
 * This is the auto recovery that keeps many transient and host side problems from ever becoming a
 * failed package, so it is kept in one tested place rather than inline in the package creator.
 *
 * @param errorMessage The message from the Bubblewrap failure.
 * @param statusIs403 True when the underlying error carried an HTTP 403 status (from error.status or
 *   error.response.status), which the message alone does not always show.
 */
export function shouldRetryThroughProxy(errorMessage: string, statusIs403 = false): boolean {
    const message = errorMessage || "";

    // A 403, a refused connection, or a host we could not resolve. The web app is often blocking
    // PWABuilder (a firewall, a CDN, Cloudflare). The proxy fetches the assets from our side instead.
    const isBlocked = statusIs403
        || message.includes("403")
        || message.includes("ECONNREFUSED")
        || message.includes("ENOTFOUND");

    // The host was too slow. A retry through the proxy, which can serve cached assets, may still succeed.
    const isTimeout = message.includes("ETIMEDOUT") || message.includes("ESOCKETTIMEDOUT");

    // An asset was served with the wrong Content-Type, e.g. a sleeping app returning an HTML page where an
    // image was expected. The image proxy validates and can recover it. See issue 5937.
    const isWrongContentType = message.includes("with invalid Content-Type");

    // A JSON parse error ("Unexpected token ...") means a resource that should be JSON, usually the web
    // manifest, was served as HTML such as a loading or spin up page. Hosts like run.app do this on first
    // access. The manifest proxy reads PWABuilder's cached manifest, so a retry through it recovers these.
    // This used to be gated on the url containing "run.app/" through String.indexOf, which returns -1 (a
    // truthy value) when it is absent, so the guard never excluded anything and the check already ran for
    // every host. It now says so plainly and keeps that same behavior. See issue 5380.
    const isHtmlServedForJson = message.includes("Unexpected token");

    // Bubblewrap could not read an image because it was missing or corrupt, e.g. HTML served where a PNG was
    // expected. The image proxy validates images and can recover or give a clearer error. See issue 6127.
    const isInvalidImageMime = message.includes("Could not find MIME for Buffer");

    return isBlocked || isTimeout || isWrongContentType || isHtmlServedForJson || isInvalidImageMime;
}
