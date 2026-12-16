# PWABuilder

This project contains the source code for PWABuilder frontend [pwabuilder.com](https://www.pwabuilder.com) and backend API. 

The backend API is built using ASP.NET Core and the frontend is built using Lit web components, [WebAwesome](https://webawesome.com/docs) web component library, Vite build system, and TypeScript.

The backend uses Redis atomic lists for storing PWA analysis tasks to be processed. It uses Redis cache in Azure for storing the results of PWA analyses.

Running locally, however, uses in-memory queues and cache, so no need to set up Redis to run locally. Instead, just hit F5 and it will run locally.

## Report card error states

If starting, checking, or processing an analysis fails, the report card stops
loading and replaces its results with a persistent error and **Try again**
action. Incomplete checks are not displayed as finished scores. Retrying restores
the normal loading state; worker failures also retain their error-details dialog.

From `apps/pwabuilder/Frontend`, run `npm run test:report:browser` for the
local-only browser regression suite. It mocks the analysis API and does not
create analyses or usage records in Azure.

## PR analysis queue

The Azure DevOps PR deployment script sets web PR slots to use the existing
`analysis-jobs-staging` Azure Storage queue. They reuse the source preview slot's
runtime identity and its queue permissions, so new web PR slots do not require
separate analysis queues or role assignments. Redeploying an existing web PR slot
also replaces its old per-PR queue setting.

Staging and all web PR workers compete for these analysis jobs. A PR's analysis
may therefore run on staging code or another PR's code; analysis processing is
not isolated by code version. Cosmos analysis storage is unchanged, as are
production and Android packaging queues. Existing per-PR queues are not deleted.

Run `pwsh -NoProfile -File .azure-pipelines/scripts/tests/test-pr-slot.ps1`
from the repository root to verify deployment settings and guards without Azure
access.

## ImageSharp license

ImageSharp validates its license at build time. The included `sixlabors.lic` is an
assembly-scoped community license for `PWABuilder` and expires on March 2, 2028.
It is automatically discovered beside `PWABuilder.csproj`; contributors and CI
do not need a separate key. Six Labors permits these assembly-scoped community
keys in public repositories; unrestricted community and commercial keys must
remain private. See the [ImageSharp licensing documentation](https://docs.sixlabors.com/articles/imagesharp/index.html#license).

## Admin sign-in persistence

The private `/admin` diagnostics page uses MSAL's `localStorage` account and token cache
to reuse sign-in across tabs and browser restarts. Passwords and diagnostic records
are not stored. Redirect state and the validated return path remain in tab-scoped
`sessionStorage`; admin API requests still use bearer tokens, not authentication cookies.

MSAL renews tokens silently when permitted by Microsoft Entra session and MFA policies.
Expired or revoked sessions can still require interactive sign-in. Use **Sign out** on
shared devices to clear the cached sign-in and end the Microsoft session. Clearing site
data or using a separate browser profile also prevents reuse of the cached sign-in.

## Admin usage statistics

The authenticated `/admin` page includes distinct anonymous-browser counts for visits
and successful package generation for iOS, Google Play, and Microsoft Store. Select
UTC today, the last 7 or 30 days (including today), or the trailing 12 or 24 calendar
months. A browser counts once per metric per window, not once per visit or package.
These are not signed-in accounts, downloads, or confirmed store publications.
Microsoft Store developer/test packages and Meta Quest packages are excluded.

The public SPA creates a random UUID in first-party `localStorage` and sends it in
`x-pwabuilder-visitor-id`. Visits are sent at most once per UTC day after a successful
response; successful packaging is recorded by the backend, including queued Google
Play jobs without browser polling. Cosmos stores only a SHA-256-derived identifier,
metric, latest active UTC date, and TTL, plus per-metric coverage markers. It does
not store submitted URLs, names, email addresses, IP addresses, or fingerprints in
these usage records. The identifier is pseudonymous, not an authenticated identity.
Clearing browser data or switching browsers/devices increases counts; blocked
storage, scripts, missing identifiers, and telemetry failures can undercount.

### Cosmos deployment

Provision a **dedicated** shared container (default `usage`) with partition key
`/id`. Enable item TTL with container default TTL `-1`; activity items expire
after 800 days and coverage markers never expire. Retain the normal indexing
policy covering `type`, `metric`, and `lastDay` for the aggregate queries.
Do not reuse the short-retention analyses container.

Configure all three services to use the **same account, database, and usage
container**, keeping staging and production separate:

- Main web app: `AppSettings__AzureCosmosAccountEndpoint`,
  `AppSettings__AzureCosmosDatabaseName`, `AppSettings__AzureCosmosUsageContainerName`,
  and `AppSettings__AzureManagedIdentityApplicationId`. Existing Cosmos settings
  still apply; local development uses in-memory counters.
- Microsoft Store: `AppSettings__UsageCosmosEndpoint`,
  `AppSettings__UsageCosmosDatabaseName`, `AppSettings__CosmosDbUsageContainerName`,
  and its existing `AppSettings__AzureManagedIdentityApplicationId`. The optional usage
  account/database override existing Cosmos defaults without redirecting package
  storage.
- Google Play: `USAGE_COSMOS_ENDPOINT`, `USAGE_COSMOS_DATABASE`,
  `USAGE_COSMOS_CONTAINER` (default `usage`), and the existing
  `AZURE_MANAGED_IDENTITY_APPLICATION_ID` (`AZURE_CLIENT_ID` is also accepted).

Grant each service managed identity Cosmos data-plane create/read/patch rights on
the usage container; the main web identity also needs cross-partition query rights.
The Cosmos DB Built-in Data Contributor role scoped to the container provides these
operations. No service creates the database/container or changes its TTL/indexing.
Deploy the frontend and all packaging services together, then verify each metric
with a real successful package and an authorized `/api/admin/statistics` request.
The C# writer is shared from the Microsoft Store app's `Common` directory so its
app-local Docker context and the main app's repository-root context both build.

Collection coverage begins at each metric's first recorded event. No historical
unique-user backfill is possible from existing diagnostics or package telemetry.
A metric with no coverage marker is **unavailable**, not zero; a started metric
with no activity in a window is zero. Windows touching or preceding the first
collection day are marked incomplete. Writes are best effort with bounded I/O
timeouts so analytics failures do not fail package generation; investigate the
sanitized usage warnings for gaps. Missing coverage remains visible until a
successful write, but later write outages cannot be reconstructed automatically.

`GET /api/admin/statistics` uses the existing Entra admin policy, returns aggregate
counts only, caches snapshots server-side for five minutes, and sends `no-store`.
Read errors return 503 rather than fabricated zeroes. The statistics panel can be
retried independently of existing diagnostics.