# PWABuilder
The simplest way to create [progressive web apps](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps) across platforms and devices.

This repo is home to several projects in the PWABuilder family of tools. 

## Tools

| Tools  | Overview | Source | Docs | Contribute |
|-------| ----- | -------- | -------------- | --------|
| [PWABuilder.com](https://pwabuilder.com) | The best way to package PWAs for various stores. | [/apps/pwabuilder](/apps/pwabuilder) | [PWABuilder docs](https://docs.pwabuilder.com) | [Wiki](https://github.com/pwa-builder/PWABuilder/wiki)
| [PWA Studio](https://marketplace.visualstudio.com/items?itemName=PWABuilder.pwa-studio) | PWA Studio makes VSCode the BEST developer environment for building Progressive Web Apps. | [/apps/pwabuilder-vscode](/apps/pwabuilder-vscode) | [PWA Studio docs](https://docs.pwabuilder.com/#/studio/quick-start) | [Wiki](https://github.com/pwa-builder/PWABuilder/wiki)
| [PWA Starter](https://github.com/pwa-builder/pwa-starter) | Our opinionated and production tested progressive web app (PWA) template for creating new projects. | [Repo](https://github.com/pwa-builder/pwa-starter) | [PWA Starter docs](https://docs.pwabuilder.com/#/starter/quick-start) | [Wiki](https://github.com/pwa-builder/PWABuilder/wiki)

## Docs

| Docs | Source | Contribute |
| -------- | -------------- | --------|
| [docs.pwabuilder.com](https://docs.pwabuilder.com) | [/docs](/docs) | [Wiki](https://github.com/pwa-builder/PWABuilder/wiki/Documentation)
| [blog.pwabuilder.com](https://blog.pwabuilder.com) | [/apps/blog](/apps/blog) | [/apps/blog](/apps/blog)

## Components

| Components  | Overview | Source | Docs | Contribute |
|-------| ----- | -------- | -------------- | --------|
| `<pwa-install>`<br /><br /> [![npm version](https://badge.fury.io/js/@khmyznikov%2Fpwainstall.svg)](https://badge.fury.io/js/@khmyznikov%2Fpwainstall) | Web component for great PWA install experience | [pwa-install](https://github.com/khmyznikov/pwa-install) | [pwa-install](https://github.com/khmyznikov/pwa-install) | [Wiki](https://github.com/khmyznikov/pwa-install?tab=readme-ov-file#pwa-install)


## Recommended Development setup

You will need the following things properly installed on your computer.

* [Node.js](http://nodejs.org/)
* [NPM](https://www.npmjs.com/get-npm)
* [.NET 9.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) 
* [Docker Desktop]()

You should also be familiar with [TypeScript](https://www.typescriptlang.org/) which we use for this project. This helps give you more guidance as you code from [intellisense](https://code.visualstudio.com/docs/editor/intellisense) when using [VSCode](https://code.visualstudio.com/).


We recommend the following tools for your dev setup:

* Editor: [VSCode](https://code.visualstudio.com/)
* Terminal: [Windows Terminal](https://www.microsoft.com/en-us/p/windows-terminal-preview/9n0dx20hk701?activetab=pivot:overviewtab) or [hyper](https://hyper.is/)

Additionally, when you open the project in VS Code, you'll be prompted to install recommended extensions.

### Development

Set the `NODE_BIN` environment variable, `.vscode/launch.json` for VS code and `apps\pwabuilder\Properties\launchSettings.json` for Visual Studio:
- Windows: `C:/Program Files/nodejs/node.exe`
- Mac: `/usr/local/bin/node`
- Linux: `/usr/bin/node`

Using VS Code (App and API)
- Run `VSCode Run and Debug` (F5 key) to build the project and start a local Edge browser.
- Closing the Edge browser will terminate the debug session.

Using Visual Studio (API only)
- Open the solution and run the `https` profile (F5 key)

Alternatively, build the `Dockerfile.production` container and access it from `http://localhost:8080` 

### Deployment

The web app, Microsoft Store, and Google Play deployment workflows publish uniquely tagged
images containing the commit SHA, workflow run ID, and run attempt. The web app
and Google Play workflows deploy the digest captured from their pushed image.
Windows App Service misparses digest references, so the Microsoft Store workflow
deploys its unique tag after locking it in ACR against writes and deletion.
Locking must succeed before the build publishes its deployment output; the build
identity needs permission to update ACR image attributes.
Neither approach uses a mutable `:production` or `:latest` tag, preventing a
subsequent preview build from changing the image a slot pulls on restart or scale-out.

Promote the tested image by swapping slots or deploying its exact digest (the
locked unique tag for Windows). Existing production slots using mutable tags
must be pinned separately to their verified known-good image references;
changing these workflows does not update live slots.
Retain images referenced by deployed slots and images needed for rollback.
Locked Windows tags must be explicitly unlocked before intentional cleanup.
Breaking web app and Google Play API changes still require coordinated releases.

Windows staging and all PR slots must return HTTP 200 from their root URL within
30 minutes before deployment succeeds or PR links are published. Checks retry
warming-up responses and connection failures without accepting redirects.
On timeout, the workflow attempts to download platform logs and uploads them as
a startup diagnostics artifact retained for three days; it still fails if log
collection fails. No logging settings are changed.
Run the deployment regression checks with PowerShell 7:
`pwsh -NoProfile -File .github/scripts/tests/test-windows-deployment.ps1`,
`pwsh -NoProfile -File .github/scripts/tests/test-webapp-readiness.ps1`, and
`pwsh -NoProfile -File .github/scripts/tests/test-pr-slot.ps1`.

Service image builds use `docker build --pull --no-cache` to refresh base images
and rerun OS and runtime package installation rather than reuse cached layers.
This increases build time but allows serviced .NET, Node.js, and OS packages to
be picked up on rebuild. Explicitly pinned inputs still require source updates;
the Windows packager installs .NET SDK 10.0.404 (runtime 10.0.15) and verifies
the installer against Microsoft's published SHA-512 checksum.
The web image uses .NET runtime 10.0.15 and Node.js 26.13.1; the Android image
uses Node.js 24.22.3. Linux final images upgrade OS packages during the build.
Keep these pins serviced when new security releases are published.
The web frontend pins Workbox's build-time `brace-expansion` dependency to patched
5.0.12 because the deployment package mirror does not provide 5.1.2. Verify that a
replacement tarball is available from the configured mirror before updating this pin.
After a runtime update, verify versions and vulnerability scan results in the
built images, test the staging slots, and promote the verified image references through
the normal deployment process. A source change or rebuild alone does not
remediate an already deployed image or older images retained in the registry.

#### Pull request deployment slots

Pushes to `main` deploy changed services to their existing shared slots:
`pwabuilder/preview`, `pwabuilder-windows-docker/staging`, and
`pwabuilder-cloudapk/staging`. Manual packager workflow runs also use their shared
slots. The web app deploys to shared preview only on a push to `main` (including
PR merges); manual web workflow runs build an image but do not deploy it.
PRs targeting `main` from branches in this repository instead create or update
`pr-<number>` slots on the affected apps. Fork PRs are skipped before any build
or Azure login. The deployed slot URLs appear in workflow run summaries and
GitHub's `staging` environment deployment records. After deployment, a separate
job refreshes a `PR deployments` section of the PR description with successful
service links for that commit. Hidden `pwabuilder-pr-deployments:start` and
`pwabuilder-pr-deployments:end` markers delimit the managed section; text outside
those markers is preserved. Publishing jobs share a per-PR concurrency lock and
collect all successful service deployments so concurrent builds do not lose links.
Only publishing receives `pull-requests: write`; Azure deployment retains read
access. Failed, closed, superseded, and fork PR deployments do not publish links.

The three service workflows retain their own builds and call `deploy-pr-slot.yml`
for PR deployment. `delete-pr-slots.yml` handles both merged and unmerged closed
PRs, without path filters, and executes only the trusted default branch.
Cleanup checks all three apps and tolerates missing slots, but reports Azure
errors. Deploy and cleanup jobs share a per-app/PR concurrency lock and recheck
the current PR state; obsolete builds are skipped, late builds clean up closed
PRs, and cleanup skips reopened PRs. A reopened PR gets a fresh deployment.
If cleanup fails or is cancelled, rerun the cleanup workflow run.

Before enabling PR deployments, configure Azure and GitHub:

* Ensure each App Service plan has spare deployment slots and enough shared
  compute capacity. Slots require Standard, Premium, or Isolated plans.
  Standard supports five deployment slots per app, including existing staging
  slots; reaching the limit fails deployment rather than replacing another slot.
* Grant the deployment identities permission to list apps, read source slot
  configuration, and create, configure, restart, and delete slots on their
  corresponding apps. `AZURE_WESTUS3_APP_ID` handles the web app,
  `AZURE_EASTUS_APP_ID` handles Microsoft Store, and `AZURE_CENTRALUS_APP_ID`
  handles Google Play. The existing `AZURE_WESTUS_APP_ID` build identity still
  pushes packager images to ACR. Subscription and tenant secrets are unchanged.
* Configure federated OIDC credentials for the contexts used by these workflows.
  This repository uses customized subjects with stable owner/repository IDs:
  builds without a GitHub environment use
  `repository_owner_id:11843769:repository_id:33142199:ref:refs/heads/main` or
  `repository_owner_id:11843769:repository_id:33142199:pull_request`;
  PR deployments and cleanup use
  `repository_owner_id:11843769:repository_id:33142199:environment:staging`.
  The existing Azure identities already trust these required subjects.
  The web deployment identity `pwabuilder-managed-id-west-us-3` explicitly trusts
  the staging-environment subject for PR deployment and cleanup; its existing
  main and PR-build credentials are preserved.
  Keep any GitHub `staging` environment protection rules compatible with PR
  deployments and cleanup. Required approval rules also delay slot deletion.
* Source slots must have auto-swap disabled and working container registry
  authentication. User-assigned identities are attached to PR slots without
  creating new role assignments; the workflow identity needs permission to
  assign them, and those identities need existing access to ACR and any runtime
  dependencies. A source with both system- and user-assigned identities is
  supported: PR slots use the existing user-assigned identity, not a new
  system-assigned principal. The helper selects the configured ACR identity or
  the single attached user identity, sets the PR slot's ACR client ID and
  `AZURE_CLIENT_ID`, and fills an empty
  `AppSettings__AzureManagedIdentityApplicationId` with that client ID.
  It rejects system-only or ambiguous identity configurations. Existing source
  slots retain their original identity selections.
* Each deployment identity has **Managed Identity Operator** scoped to its own
  existing user-assigned identity and **Network Contributor** scoped to the
  existing staging subnet, plus **Reader** scoped to the subnet's parent VNet.
  Some Azure CLI versions read the parent VNet even when delegation checks are
  skipped; Reader allows that lookup without granting VNet write permissions.
  PR slots attach those identities and join those
  subnets without changing subnet delegation or source slot configuration.
  These grants do not authorize changing unrelated identities or networks.
  Runtime data permissions (such as Cosmos DB data roles) are separate from
  these deployment permissions and must cover the selected user identity.
  Microsoft Store's `pwabuilder-managed-id-east-us` has Cosmos DB Built-in Data
  Contributor scoped to `pwabuilder-cosmosdb`'s
  `PWABuilder/PWABuilderPackages` container for PR package analytics.
* Review the cloned staging configuration, credentials, network dependencies,
  and background workers. PR slots share staging databases, queues, and other
  configured dependencies; they are not isolated test infrastructure. Private
  endpoints are not automatically provisioned by this workflow. VNet integration
  reuses the source slot's subnet, which must have spare addresses for PR slots.
  All source app settings and typed connection strings, including sticky values,
  are copied explicitly on deployment. Only the PR slot's values are written;
  app-wide sticky setting metadata and source/production values are unchanged.
  Configuration values are not printed or passed as command-line arguments;
  temporary request files are private on Linux and removed even after failure.
* Google Play PR slots explicitly share `googleplay-package-jobs-nonprod` with
  staging. Workers from staging or any PR slot can process each other's jobs
  and access their signing inputs, so a successful package does not establish
  which revision processed it.

The web PR slot retains the preview slot's packaging endpoints. It does not
automatically route to matching PR packager slots, and the existing Android
endpoint allowlist is unchanged. Packager PR slots can be tested directly.
Never swap a PR slot into production. Deleting a slot does not delete its ACR
images; apply an image retention policy that preserves deployed and rollback
digests.

Run the slot lifecycle regression checks with
`pwsh -NoProfile -File .github/scripts/tests/test-pr-slot.ps1`.
They simulate Azure and GitHub responses without changing cloud resources.
Run PR-description publishing tests with
`node --test .github/scripts/tests/test-pr-deployment-links.cjs`.

## License

All files on the PWABuilder repository are subject to the MIT license. Please read the License file at the root of the project.


---

This project has adopted the [Microsoft Open Source Code of Conduct](https://opensource.microsoft.com/codeofconduct/). For more information see the [Code of Conduct FAQ](https://opensource.microsoft.com/codeofconduct/faq/) or contact [opencode@microsoft.com](mailto:opencode@microsoft.com) with any additional questions or comments.
