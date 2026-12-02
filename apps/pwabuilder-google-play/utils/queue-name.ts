const queueNamePattern = /^[a-z0-9]+(-[a-z0-9]+)*$/;

/**
 * Resolves the name of the Azure Storage queue used for Google Play package jobs.
 * If PACKAGE_JOB_QUEUE_NAME is set to a non-blank value, it overrides the default, which lets a deployment
 * (for example, a deployment slot) use its own queue. Otherwise production and non-production use their default queues.
 * Leading and trailing whitespace is trimmed, and a blank value is treated as unset.
 * An invalid override throws rather than falling back, so a misconfigured slot never silently shares another environment's queue.
 * @param env The environment variables to read. Defaults to process.env.
 * @returns The queue name.
 */
export function resolveQueueName(env: NodeJS.ProcessEnv = process.env): string {
    const override = env.PACKAGE_JOB_QUEUE_NAME?.trim();
    if (!override) {
        // Use a different queue in production vs non-production
        return env.NODE_ENV === "production" ? "googleplay-package-jobs-prod" : "googleplay-package-jobs-nonprod";
    }

    // Azure Storage queue naming rules: 3-63 characters, lowercase letters, digits and single hyphens, starting and ending with a letter or digit.
    if (override.length < 3 || override.length > 63 || !queueNamePattern.test(override)) {
        throw new Error(
            `PACKAGE_JOB_QUEUE_NAME "${override}" is not a valid Azure Storage queue name. ` +
            "It must be 3-63 characters of lowercase letters, digits and hyphens, start and end with a letter or digit, and not contain consecutive hyphens."
        );
    }

    return override;
}
