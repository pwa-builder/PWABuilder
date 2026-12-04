// One place where every Google Play packaging failure is read and named.
// The status page used to send every failure to the same bug report titled
// "Error creating Google Play package", so distinct problems (a broken manifest,
// an unreachable icon, a bad signing key, a blocking web host, a busy queue, a
// service outage) all arrived looking identical and had to be triaged by hand.
// classifyGooglePlayFailure reads the job logs and errors and decides which of
// those it is, so the page can show a specific heading, an inline hint when the
// user can fix it themselves, and a bug report that already says what happened.

export type GooglePlayFailureCategory =
    | "web-host-blocking"
    | "broken-manifest"
    | "image-problem"
    | "signing-key"
    | "queue-full"
    | "service-error"
    | "unknown";

export interface GooglePlayFailureInfo {
    category: GooglePlayFailureCategory;
    // Short phrase for the bug report title, e.g. "broken web manifest".
    label: string;
    // Heading shown on the failure page.
    headerTitle: string;
    // True when the person who built the package can fix it on their side.
    userFixable: boolean;
    // One line of guidance, shown inline and in the bug report, when userFixable.
    hint?: string;
}

interface FailureRule extends GooglePlayFailureInfo {
    signals: RegExp[];
}

// Ordered most specific first. The first rule whose signals appear in the text wins,
// so the user-fixable causes are matched before the generic service error.
const RULES: FailureRule[] = [
    {
        category: "web-host-blocking",
        label: "web host blocking PWABuilder",
        headerTitle: "Your web host is blocking PWABuilder",
        userFixable: true,
        hint: "Your firewall, CDN or Cloudflare is returning 403 to PWABuilder. Temporarily relax it while packaging. See https://docs.pwabuilder.com/#/builder/faq?id=error-403-forbidden-during-analysis-or-packaging",
        // Only the service's confirmed blocking messages. A bare "403 Forbidden" is avoided on purpose: the Bubblewrap
        // catch logs "Checking if error is 403 Forbidden, timeout, wrong content-type, or invalid image MIME error" for
        // every failure, so matching it would brand an invalid key or broken manifest as host blocking.
        signals: [/cloudflare is blocking/i, /blocking pwabuilder from accessing/i, /error-403-forbidden/i]
    },
    {
        category: "broken-manifest",
        label: "broken web manifest",
        headerTitle: "Your web app manifest could not be read",
        userFixable: true,
        hint: "PWABuilder received HTML instead of JSON for your manifest. Open your app, press F12, go to Application then Manifest, and make sure the manifest loads directly.",
        signals: [/manifest is broken/i, /returned html instead of json/i, /manifest can be loaded directly/i]
    },
    {
        category: "image-problem",
        label: "manifest image problem",
        headerTitle: "A manifest image could not be used",
        userFixable: true,
        hint: "One of your manifest icons is missing, unreachable, or not a supported type. Make sure every icon is a reachable PNG or JPG.",
        signals: [/images in your web manifest appear to be missing or invalid/i, /mime type for one of the images/i, /image proxy service/i, /should be png or jpg/i]
    },
    {
        category: "signing-key",
        label: "signing key problem",
        headerTitle: "Your signing key could not be used",
        userFixable: true,
        hint: "Re-upload a valid signing key and its passwords. Only let PWABuilder create a new key for a new app; for an existing Google Play app, use its registered key or follow Google Play's key reset process.",
        signals: [/invalid signing key/i, /no signing key file was supplied/i, /error signing the app bundle/i]
    },
    {
        category: "queue-full",
        label: "packaging service busy",
        headerTitle: "The packaging service is busy",
        userFixable: false,
        hint: "The packaging queue is full right now. Wait a few minutes and create the package again.",
        signals: [/queue is too long/i, /cannot enqueue/i]
    },
    {
        category: "service-error",
        label: "packaging service error",
        headerTitle: "The packaging service hit an error",
        userFixable: false,
        signals: [/environment variable is not set/i, /failed to initialize/i, /redis/i, /azure (blob|queue|storage)/i, /error during package creation/i, /error processing google play packaging job/i, /an error occurred while creating the zip file/i]
    }
];

const UNKNOWN: GooglePlayFailureInfo = {
    category: "unknown",
    label: "unknown error",
    headerTitle: "Unable to create Google Play package",
    userFixable: false
};

/**
 * Reads the combined job logs and errors and names the failure. Never throws;
 * anything it does not recognize comes back as the "unknown" category.
 */
// Lines the service logs for a problem it then recovers from on its own. They must not decide the
// category: the image proxy retry can succeed and the job still fail later at a different stage, and
// that terminal stage is the real cause. Dropping these keeps a recovered image warning from branding
// a later upload failure as an icon problem.
const RECOVERED_WARNING = /will retry using its image proxy/i;

export function classifyGooglePlayFailure(text: string | null | undefined): GooglePlayFailureInfo {
    const haystack = (text ?? "")
        .toString()
        .split("\n")
        .filter(line => !RECOVERED_WARNING.test(line))
        .join("\n");
    for (const rule of RULES) {
        if (rule.signals.some(signal => signal.test(haystack))) {
            return {
                category: rule.category,
                label: rule.label,
                headerTitle: rule.headerTitle,
                userFixable: rule.userFixable,
                hint: rule.hint
            };
        }
    }
    return { ...UNKNOWN };
}

/**
 * The bug report title for a failure. Differentiated per category so distinct
 * problems no longer arrive as one identical title.
 */
export function googlePlayIssueTitle(info: GooglePlayFailureInfo): string {
    return `Google Play packaging failed: ${info.label}`;
}

/**
 * A short, safe excerpt of the failure lines for a public bug report. Keeps only
 * the error and warning lines, drops anything that looks like it could carry a
 * secret, neutralizes Markdown so it cannot break out of the report, and caps the
 * length so a long log never floods the issue.
 */
export function failureExcerpt(lines: string[] | null | undefined): string {
    const secretish = /sign|key|password|passphrase|token|secret|bearer|authorization|cookie/i;
    const seen = new Set<string>();
    const kept: string[] = [];
    for (const raw of lines ?? []) {
        const line = (raw ?? "").toString().replace(/\s+/g, " ").trim();
        if (!line) {
            continue;
        }
        if (!/\[(error|warn)\]/i.test(line) && !/error|failed|unable|invalid|missing|forbidden/i.test(line)) {
            continue;
        }
        if (secretish.test(line)) {
            continue;
        }
        // Neutralize Markdown link and code syntax so the excerpt cannot break the code fence or inject a link.
        const safe = line.replace(/[`\]()]/g, " ").replace(/\s+/g, " ").trim().slice(0, 300);
        if (safe && !seen.has(safe)) {
            seen.add(safe);
            kept.push(safe);
        }
        if (kept.length >= 5) {
            break;
        }
    }
    return kept.join("\n").slice(0, 1000);
}
