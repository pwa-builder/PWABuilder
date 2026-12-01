<#
Creates, updates, and deletes the per-pull-request deployment slots (pr-<N>) of the PWABuilder App Services.

  Deploy   Runs in a pull request build. Clones the app's source slot into pr-<N>, deploys the image built by the
           same run, waits for readiness, and writes the slot URL to the pipeline run summary.
  Cleanup  Runs in the scheduled cleanup pipeline. Deletes pr-<N> slots whose pull request GitHub reports as closed.

Trust boundary: pull request builds run the pipeline YAML (and this script) from the pull request branch, so the
checks below limit accidents and fork abuse but cannot stop someone who can push a branch to this repository.
Pipeline and service connection settings must keep fork builds away from secrets.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Deploy', 'Cleanup')][string] $Operation,
    [string] $AppName,
    [string] $ImageReference = $env:IMAGE_REFERENCE,
    [string] $ImageTag = $env:IMAGE_TAG,
    [string] $ExpectedSubscriptionId = $env:EXPECTED_SUBSCRIPTION_ID,
    [string[]] $CleanupApps,
    [switch] $DryRun,
    [ValidateRange(1, 7200)][int] $ReadyTimeoutSeconds = 1800,
    [ValidateRange(1, 60)][int] $PollIntervalSeconds = 15,
    [ValidateRange(0, 1800)][int] $GitHubRetryBudgetSeconds = 120
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$TrustedRepository = 'pwa-builder/PWABuilder'
$ResourceGroup = 'pwabuilder-prod'
$Registry = 'pwabuilder.azurecr.io'
$ApiVersion = '2024-11-01'
$PrNumberPattern = '[1-9][0-9]{0,8}'

# The only apps and source slots this script may touch. Pull request slots are always named pr-<number>.
$AppCatalog = @{
    'pwabuilder' = @{
        SourceSlot = 'preview'; Windows = $false; AcrRepository = 'pwabuilder'; ReadyPath = '/'
        QueueSetting = 'AppSettings__AnalysisJobQueueName'; QueuePrefix = 'analysis-jobs'
    }
    'pwabuilder-cloudapk' = @{
        # The packager reads its queue name from NODE_ENV only (no per-slot setting), so PR slots share the
        # non-production queue with staging until the app supports a queue-name setting.
        SourceSlot = 'staging'; Windows = $false; AcrRepository = 'pwabuilder/cloudapk-prod'; ReadyPath = '/ping'
        QueueSetting = $null; QueuePrefix = $null
    }
    'pwabuilder-windows-docker' = @{
        SourceSlot = 'staging'; Windows = $true; AcrRepository = 'pwa-windows'; ReadyPath = '/'
        QueueSetting = $null; QueuePrefix = $null
    }
}

function Assert-Match([string] $Value, [string] $Pattern, [string] $What) {
    # Never echo the rejected value: it can come from an untrusted pull request.
    if ($Value -cnotmatch $Pattern) { throw "Invalid $What." }
}

function Write-Safe([string] $Text) {
    # Neutralize Azure Pipelines logging commands in text that did not originate in this script.
    Write-Host ($Text -replace '#(?=#)', '#-')
}

function Invoke-Azure([string[]] $Arguments) {
    $result = & az @Arguments --only-show-errors --output json
    if ($LASTEXITCODE -ne 0) {
        throw "Azure CLI failed: $($Arguments[0..2] -join ' ')"
    }
    if ($result) { return ($result -join "`n" | ConvertFrom-Json) }
}

function Assert-Subscription {
    Assert-Match $ExpectedSubscriptionId '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' 'expected subscription ID'
    $subscription = & az account show --query id --output tsv --only-show-errors
    if ($LASTEXITCODE -ne 0 -or $subscription -cne $ExpectedSubscriptionId) {
        throw 'The ARM service connection is not using the expected PWA Builder subscription.'
    }
    return $subscription
}

function Get-TempDirectory {
    if ($env:AGENT_TEMPDIRECTORY) { return $env:AGENT_TEMPDIRECTORY }
    return [System.IO.Path]::GetTempPath()
}

function Send-ArmBody([string] $Method, [string] $Url, [object] $Body) {
    $path = Join-Path (Get-TempDirectory) ('pwabuilder-prslot-' + [guid]::NewGuid().ToString('N') + '.json')
    try {
        New-Item -ItemType File -Path $path | Out-Null
        if (-not $IsWindows) { & chmod 600 $path }
        $Body | ConvertTo-Json -Depth 20 -Compress | Set-Content -LiteralPath $path -Encoding utf8
        # The body (which can hold app settings) goes through a private file, never arguments or logs.
        Invoke-Azure @('rest', '--method', $Method, '--url', $Url, '--body', "@$path") | Out-Null
    } finally {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
}

function Get-Header($Response, [string] $Name) {
    if ($null -eq $Response.Headers -or -not $Response.Headers.ContainsKey($Name)) { return $null }
    return [string] (@($Response.Headers[$Name])[0])
}

# Reads a pull request from the public GitHub API. Status is open, closed, or unknown; unknown must never lead
# to a deletion. Rate limits are retried within a bounded budget.
function Get-PullRequestState([int] $Number) {
    $uri = "https://api.github.com/repos/$TrustedRepository/pulls/$Number"
    $headers = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28'; 'User-Agent' = 'pwabuilder-pr-slots' }
    $deadline = [DateTime]::UtcNow.AddSeconds($GitHubRetryBudgetSeconds)
    $reason = 'no response'
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        $response = $null
        try {
            $response = Invoke-WebRequest -Uri $uri -Headers $headers -TimeoutSec 30 -MaximumRedirection 0 -SkipHttpErrorCheck
        } catch {
            $reason = 'request failed'
        }
        $wait = [Math]::Min([double] 60, 5 * [Math]::Pow(2, $attempt - 1))
        if ($null -ne $response) {
            $status = [int] $response.StatusCode
            if ($status -eq 200) {
                try { $pr = $response.Content | ConvertFrom-Json } catch { $pr = $null }
                if ($null -ne $pr -and [int] $pr.number -eq $Number -and $pr.state -cin @('open', 'closed')) {
                    return [pscustomobject]@{
                        Status = $pr.state; HeadSha = [string] $pr.head.sha; BaseRef = [string] $pr.base.ref
                        HeadRepository = [string] $pr.head.repo.full_name; Reason = ''
                    }
                }
                return [pscustomobject]@{ Status = 'unknown'; Reason = 'unexpected GitHub response' }
            }
            $reason = "GitHub returned HTTP $status"
            if ($status -in 403, 429) {
                $retryAfter = Get-Header $response 'Retry-After'
                $remaining = Get-Header $response 'x-ratelimit-remaining'
                $reset = Get-Header $response 'x-ratelimit-reset'
                if ($retryAfter -match '^[0-9]{1,9}$') { $wait = [double] $retryAfter }
                elseif ($remaining -eq '0' -and $reset -match '^[0-9]{1,12}$') {
                    $resetAt = [double] $reset
                    $nowUnix = [double] [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
                    $wait = [Math]::Max([double] 1, $resetAt - $nowUnix + 1)
                }
            } elseif ($status -lt 500) {
                # 404 and other definitive client errors are not proof that a PR is closed.
                return [pscustomobject]@{ Status = 'unknown'; Reason = $reason }
            }
        }
        $wait = [Math]::Min([double] 86400, [double] $wait)
        if ([DateTime]::UtcNow.AddSeconds($wait) -gt $deadline) { break }
        Start-Sleep -Seconds ([int] [Math]::Ceiling($wait))
    }
    return [pscustomobject]@{ Status = 'unknown'; Reason = $reason }
}

function Get-SlotNames([string] $App) {
    $slots = @(Invoke-Azure @('webapp', 'deployment', 'slot', 'list', '--name', $App, '--resource-group', $ResourceGroup))
    return @($slots | ForEach-Object { ($_.name -split '/')[-1] })
}

function Remove-PrSlot([string] $App, [string] $Slot) {
    Assert-Match $Slot "^pr-$PrNumberPattern`$" 'slot name'
    if (-not $AppCatalog.ContainsKey($App)) { throw 'Unsupported app.' }
    Invoke-Azure @('webapp', 'deployment', 'slot', 'delete', '--name', $App, '--resource-group', $ResourceGroup, '--slot', $Slot) | Out-Null
}

function Publish-Summary([string] $FileName, [string] $Markdown) {
    $path = Join-Path (Get-TempDirectory) $FileName
    Set-Content -LiteralPath $path -Value $Markdown -Encoding utf8
    Write-Host "##vso[task.uploadsummary]$path"
}

function Get-PullRequestContext {
    if ($env:BUILD_REASON -cne 'PullRequest') { throw 'PR slots are only deployed by pull request builds.' }
    if ($env:BUILD_REPOSITORY_NAME -cne $TrustedRepository -or $env:BUILD_REPOSITORY_PROVIDER -cne 'GitHub') {
        throw "Only pull requests of GitHub repository $TrustedRepository are supported."
    }
    if ($env:SYSTEM_PULLREQUEST_ISFORK -cne 'False') { throw 'Pull requests from forks are never deployed.' }
    if ($env:SYSTEM_PULLREQUEST_TARGETBRANCH -cnotin @('main', 'refs/heads/main')) {
        throw 'Only pull requests that target main are deployed.'
    }
    if ($env:BUILD_SOURCEBRANCH -cnotmatch "^refs/pull/($PrNumberPattern)/merge`$") {
        throw 'The build source is not a pull request merge ref.'
    }
    $number = $Matches[1]
    $reportedNumber = $env:SYSTEM_PULLREQUEST_PULLREQUESTNUMBER
    if (-not [string]::IsNullOrWhiteSpace($reportedNumber) -and -not $reportedNumber.StartsWith('$(') -and $reportedNumber -cne $number) {
        throw 'The pull request number does not match the build source.'
    }
    Assert-Match $env:SYSTEM_PULLREQUEST_SOURCECOMMITID '^[0-9a-f]{40}$' 'pull request head commit'
    Assert-Match $env:BUILD_BUILDID '^[1-9][0-9]{0,11}$' 'build ID'
    return [pscustomobject]@{
        Number = [int] $number; Slot = "pr-$number"
        HeadSha = $env:SYSTEM_PULLREQUEST_SOURCECOMMITID; BuildId = [int64] $env:BUILD_BUILDID
    }
}

function Assert-ImageNames($Config, $Context) {
    $repository = "$Registry/$($Config.AcrRepository)"
    $tagPattern = "^$([regex]::Escape($repository)):pr-$($Context.Number)-$($Context.HeadSha)-$($Context.BuildId)-[1-9][0-9]*`$"
    Assert-Match $ImageTag $tagPattern 'image tag (it must be the pull request image built by this run)'
    if ($Config.Windows) {
        # Windows App Service misparses digest references, so the unique tag is deployed.
        if ($ImageReference -cne $ImageTag) { throw 'The Windows image reference must be the unique image tag.' }
    } else {
        Assert-Match $ImageReference "^$([regex]::Escape($repository))@sha256:[0-9a-f]{64}`$" 'immutable image reference'
    }
}

function Test-RegistryImage($Config) {
    $acrTag = $ImageTag -replace "^$([regex]::Escape($Registry))/", ''
    $registryImage = Invoke-Azure @('acr', 'repository', 'show', '--name', 'pwabuilder', '--image', $acrTag)
    if ([string] $registryImage.digest -cnotmatch '^sha256:[0-9a-f]{64}$') {
        throw 'The registry did not return a valid digest for the image tag.'
    }
    if ($Config.Windows) {
        if ($registryImage.changeableAttributes.writeEnabled -ne $false -or $registryImage.changeableAttributes.deleteEnabled -ne $false) {
            throw 'The image tag is not locked (write and delete disabled), so it could change after deployment.'
        }
    } elseif (($ImageReference -replace '^.*@', '') -cne $registryImage.digest) {
        throw 'The image digest does not match the image tag built by this run.'
    }
}
function Wait-Ready([string] $Url) {
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $ReadyTimeoutSeconds) {
        $remaining = $ReadyTimeoutSeconds - $timer.Elapsed.TotalSeconds
        $requestTimeout = [int] [Math]::Max(1, [Math]::Min(30, [Math]::Floor($remaining)))
        $response = $null
        try {
            $response = Invoke-WebRequest -Uri $Url -TimeoutSec $requestTimeout -MaximumRedirection 0 -SkipHttpErrorCheck
        } catch [System.Net.Http.HttpRequestException] {
            Write-Host "Waiting for the PR slot: $($_.Exception.Message)"
        } catch [System.Threading.Tasks.TaskCanceledException] {
            Write-Host 'Waiting for the PR slot: HTTP request timed out.'
        }
        if ($null -ne $response -and [int] $response.StatusCode -eq 200) {
            Write-Host "The PR slot returned HTTP 200: $Url"
            return $true
        }
        if ($null -ne $response) { Write-Host "Waiting for the PR slot: HTTP $([int] $response.StatusCode)." }
        $sleepSeconds = [Math]::Min($PollIntervalSeconds, [Math]::Max(0, $ReadyTimeoutSeconds - $timer.Elapsed.TotalSeconds))
        if ($sleepSeconds -gt 0) { Start-Sleep -Seconds $sleepSeconds }
    }
    return $false
}

function Write-StartupDiagnostics([string] $App, [string] $Slot) {
    $logZip = Join-Path (Get-TempDirectory) ('pwabuilder-prslot-logs-' + [guid]::NewGuid().ToString('N') + '.zip')
    try {
        & az webapp log download --name $App --resource-group $ResourceGroup --slot $Slot --log-file $logZip --only-show-errors
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $logZip)) {
            Write-Host 'Could not download PR slot diagnostics.'
            return
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead($logZip)
        try {
            $entries = @($archive.Entries | Where-Object { $_.Name -match '(?i)docker.*\.(log|txt)$' } |
                Sort-Object LastWriteTime -Descending | Select-Object -First 2)
            foreach ($entry in $entries) {
                $reader = [System.IO.StreamReader]::new($entry.Open())
                try { $lines = $reader.ReadToEnd() -split "`r?`n" } finally { $reader.Dispose() }
                Write-Host "Last lines of $($entry.Name):"
                $lines | Select-Object -Last 100 | ForEach-Object { Write-Safe ('  ' + $_) }
            }
        } finally {
            $archive.Dispose()
        }
    } catch {
        Write-Host 'Could not read PR slot diagnostics.'
    } finally {
        if (Test-Path -LiteralPath $logZip) { Remove-Item -LiteralPath $logZip -Force }
    }
}

function Invoke-Deploy {
    if (-not $AppCatalog.ContainsKey($AppName)) { throw 'Unsupported app.' }
    $config = $AppCatalog[$AppName]
    $context = Get-PullRequestContext
    $slot = $context.Slot
    Assert-ImageNames $config $context
    $subscription = Assert-Subscription
    Test-RegistryImage $config

    # Recheck the pull request right before touching Azure. A closed PR turns the deployment into a cleanup
    # (a late build can outlive the pull request); a superseded head commit is skipped. If GitHub cannot be
    # reached (for example, rate limited) the deployment continues: the build-ID guard below still stops older
    # builds from overwriting newer ones, and the scheduled cleanup removes the slot if the PR is closed.
    $pr = Get-PullRequestState $context.Number
    if ($pr.Status -ceq 'unknown') {
        Write-Host "##vso[task.logissue type=warning]Could not verify the pull request state ($($pr.Reason)); continuing."
    } elseif ($pr.Status -ceq 'closed') {
        if (@(Get-SlotNames $AppName) -ccontains $slot) {
            Remove-PrSlot $AppName $slot
            Write-Host "The pull request is closed. Deleted $AppName/$slot."
        } else {
            Write-Host "The pull request is closed. There is no slot to delete for $AppName/$slot."
        }
        return
    } elseif ($pr.HeadSha -cne $context.HeadSha -or $pr.BaseRef -cne 'main' -or $pr.HeadRepository -cne $TrustedRepository) {
        Write-Host 'Skipping deployment: the pull request has a newer commit or is outside the trusted scope.'
        return
    }

    $siteBase = "/subscriptions/$subscription/resourceGroups/$ResourceGroup/providers/Microsoft.Web/sites/$AppName"
    $sourceId = "$siteBase/slots/$($config.SourceSlot)"
    $targetId = "$siteBase/slots/$slot"
    $arm = 'https://management.azure.com'
    $target = @('--name', $AppName, '--resource-group', $ResourceGroup, '--slot', $slot)
    $exists = @(Get-SlotNames $AppName) -ccontains $slot

    if ($exists) {
        $existing = Invoke-Azure @('rest', '--method', 'get', '--url', "$arm${targetId}?api-version=$ApiVersion")
        $deployedBuild = $null
        if ($existing.tags -and $existing.tags.prBuildId -match '^[0-9]+$') { $deployedBuild = [int64] $existing.tags.prBuildId }
        if ($null -ne $deployedBuild -and $deployedBuild -gt $context.BuildId) {
            Write-Host "Skipping deployment: $AppName/$slot already runs a newer build."
            return
        }
    }

    # Validate and read the source slot before changing anything.
    $source = Invoke-Azure @('rest', '--method', 'get', '--url', "$arm${sourceId}?api-version=$ApiVersion")
    $sourceConfig = (Invoke-Azure @('rest', '--method', 'get', '--url', "$arm${sourceId}/config/web?api-version=$ApiVersion")).properties
    $fxProperty = if ($config.Windows) { 'windowsFxVersion' } else { 'linuxFxVersion' }
    if ($config.Windows) {
        if ($source.properties.reserved -ne $false -or $source.properties.isXenon -ne $true) {
            throw 'The source slot must be a Windows container slot.'
        }
    } elseif ($source.properties.reserved -ne $true) {
        throw 'The source slot must be a Linux slot.'
    }
    if (-not [string]::IsNullOrWhiteSpace($sourceConfig.autoSwapSlotName)) {
        throw "Disable auto-swap on $AppName/$($config.SourceSlot) before cloning PR slots."
    }
    if ([string] $sourceConfig.$fxProperty -notlike 'DOCKER|*') {
        throw 'Expected a source slot that already runs a Docker container.'
    }
    if ($sourceConfig.acrUseManagedIdentityCreds -ne $true) {
        throw 'Configure and verify managed-identity ACR pulls on the source slot before enabling PR slots.'
    }
    $userIdentities = @()
    if ($source.identity.userAssignedIdentities) {
        $userIdentities = @($source.identity.userAssignedIdentities.PSObject.Properties)
    }
    if ($userIdentities.Count -eq 0) {
        throw "The source slot needs an attached user-assigned identity; a system-assigned identity cannot be cloned."
    }
    $selected = if ($sourceConfig.acrUserManagedIdentityID) {
        @($userIdentities | Where-Object { $_.Value.clientId -eq $sourceConfig.acrUserManagedIdentityID })
    } else { $userIdentities }
    if ($selected.Count -ne 1) {
        throw 'Cannot uniquely select the registry pull identity of the source slot (set acrUserManagedIdentityID on it).'
    }
    $clientId = [string] $selected[0].Value.clientId
    $settings = Invoke-Azure @('rest', '--method', 'post', '--url', "$arm${sourceId}/config/appsettings/list?api-version=$ApiVersion")
    $connections = Invoke-Azure @('rest', '--method', 'post', '--url', "$arm${sourceId}/config/connectionstrings/list?api-version=$ApiVersion")
    if ($null -eq $settings.properties -or $null -eq $connections.properties) {
        throw 'Azure did not return the source app settings and connection strings.'
    }
    $settings.properties | Add-Member -NotePropertyName AZURE_CLIENT_ID -NotePropertyValue $clientId -Force
    $runtimeIdentity = $settings.properties.PSObject.Properties['AppSettings__AzureManagedIdentityApplicationId']
    if ($runtimeIdentity -and [string]::IsNullOrWhiteSpace($runtimeIdentity.Value)) { $runtimeIdentity.Value = $clientId }
    if ($config.QueueSetting) {
        # Without its own queue the PR slot would share the source slot's queue, and the source slot (running
        # different code) could process this pull request's jobs.
        $settings.properties | Add-Member -NotePropertyName $config.QueueSetting -NotePropertyValue "$($config.QueuePrefix)-$slot" -Force
    }

    if (-not $exists) {
        Invoke-Azure (@('webapp', 'deployment', 'slot', 'create') + $target + @('--configuration-source', $config.SourceSlot)) | Out-Null
    }
    # Every configuration write restarts a running site, and an explicit restart on top of that interrupts
    # container startup. Stop the slot first, make all changes, then start it exactly once.
    Invoke-Azure (@('webapp', 'stop') + $target) | Out-Null
    Invoke-Azure @('tag', 'update', '--resource-id', $targetId, '--operation', 'Merge', '--tags',
        "prBuildId=$($context.BuildId)", "prHeadSha=$($context.HeadSha)") | Out-Null
    Invoke-Azure (@('webapp', 'identity', 'assign') + $target + @('--identities') + @($userIdentities.Name)) | Out-Null
    if ($source.properties.virtualNetworkSubnetId) {
        $subnet = [string] $source.properties.virtualNetworkSubnetId
        $vnet = $subnet -replace '/subnets/[^/]+$', ''
        # Reuse the delegated subnet without changing its delegation.
        Invoke-Azure (@('webapp', 'vnet-integration', 'add') + $target +
            @('--vnet', $vnet, '--subnet', $subnet, '--skip-delegation-check')) | Out-Null
    }
    $webConfigUrl = "$arm${targetId}/config/web?api-version=$ApiVersion"
    $webProperties = @{ acrUseManagedIdentityCreds = $true; acrUserManagedIdentityID = $clientId }
    $webProperties[$fxProperty] = "DOCKER|$ImageReference"
    Send-ArmBody 'patch' $webConfigUrl @{ properties = $webProperties }
    $targetConfig = (Invoke-Azure @('rest', '--method', 'get', '--url', $webConfigUrl)).properties
    if ([string] $targetConfig.$fxProperty -cne "DOCKER|$ImageReference" -or
        -not [string]::IsNullOrWhiteSpace($targetConfig.autoSwapSlotName)) {
        throw 'The PR slot did not persist the requested image reference.'
    }
    Send-ArmBody 'put' "$arm${targetId}/config/appsettings?api-version=$ApiVersion" @{ properties = $settings.properties }
    Send-ArmBody 'put' "$arm${targetId}/config/connectionstrings?api-version=$ApiVersion" @{ properties = $connections.properties }
    Invoke-Azure (@('webapp', 'start') + $target) | Out-Null

    $deployed = Invoke-Azure @('rest', '--method', 'get', '--url', "$arm${targetId}?api-version=$ApiVersion")
    $hostName = [string] $deployed.properties.defaultHostName
    Assert-Match $hostName "^$([regex]::Escape($AppName))-$([regex]::Escape($slot))(?:-[a-z0-9]+)?(?:\.[a-z0-9-]+)?\.azurewebsites\.net`$" 'PR slot hostname'
    $url = "https://$hostName"
    if (-not (Wait-Ready "$url$($config.ReadyPath)")) {
        Write-Host "##vso[task.logissue type=error]$AppName/$slot did not return HTTP 200 within $ReadyTimeoutSeconds seconds."
        Write-StartupDiagnostics $AppName $slot
        throw "$AppName/$slot did not become ready. The slot keeps the failed image so it can be inspected; push a fix to redeploy it."
    }

    Publish-Summary "pr-slot-$AppName-$($context.Number).md" @"
### PR #$($context.Number) preview: $AppName

[$url]($url)

Head commit ``$($context.HeadSha)``, build $($context.BuildId).
"@
    Write-Host "##vso[task.setvariable variable=prSlotUrl;isOutput=true]$url"
    Write-Host "Deployed $AppName/$slot to $url."
}

function Invoke-Cleanup {
    if ($env:BUILD_SOURCEBRANCH -cne 'refs/heads/main' -or $env:BUILD_REASON -cnotin @('Schedule', 'Manual') -or
        $env:BUILD_REPOSITORY_NAME -cne $TrustedRepository) {
        throw 'PR slot cleanup only runs from the main branch of the trusted repository, scheduled or manually.'
    }
    Assert-Subscription | Out-Null
    $apps = if ($CleanupApps) { $CleanupApps } else { @($AppCatalog.Keys | Sort-Object) }
    $states = @{}
    $rows = [System.Collections.Generic.List[object]]::new()
    foreach ($app in $apps) {
        if (-not $AppCatalog.ContainsKey($app)) { throw 'Unsupported app.' }
        foreach ($slot in @(Get-SlotNames $app | Where-Object { $_ -cmatch "^pr-$PrNumberPattern`$" } | Sort-Object)) {
            $number = [int] ($slot -replace '^pr-', '')
            if (-not $states.ContainsKey($number)) { $states[$number] = Get-PullRequestState $number }
            $state = $states[$number]
            $decision = 'keep'
            $reason = 'PR is open'
            if ($state.Status -ceq 'unknown') {
                $decision = 'skip'
                $reason = "PR state unknown: $($state.Reason)"
            } elseif ($state.Status -ceq 'closed') {
                # Read the state again immediately before deleting, in case the PR was reopened.
                $recheck = Get-PullRequestState $number
                if ($recheck.Status -cne 'closed') {
                    $decision = 'skip'
                    $reason = 'PR state changed or could not be confirmed'
                } elseif ($DryRun) {
                    $decision = 'would-delete'
                    $reason = 'PR is closed (dry run)'
                } else {
                    try {
                        Remove-PrSlot $app $slot
                        $decision = 'deleted'
                        $reason = 'PR is closed'
                    } catch {
                        $decision = 'delete-failed'
                        $reason = 'Azure rejected the deletion'
                    }
                }
            }
            $rows.Add([pscustomobject]@{ App = $app; Slot = $slot; PR = $number; PRState = $state.Status; Decision = $decision; Reason = $reason })
        }
    }
    if ($rows.Count -eq 0) { Write-Host 'No pr-<number> slots found.' }
    else { Write-Host (($rows | Format-Table -AutoSize | Out-String -Width 200).TrimEnd()) }
    $markdown = "### PR slot cleanup$(if ($DryRun) { ' (dry run)' })`n`n| App | Slot | PR state | Decision | Reason |`n|---|---|---|---|---|`n" +
        (($rows | ForEach-Object { "| $($_.App) | $($_.Slot) | $($_.PRState) | $($_.Decision) | $($_.Reason) |" }) -join "`n")
    Publish-Summary 'pr-slot-cleanup.md' $markdown
    if (@($rows | Where-Object Decision -ceq 'delete-failed').Count -gt 0) { throw 'At least one PR slot could not be deleted.' }
    if (@($rows | Where-Object Decision -ceq 'skip').Count -gt 0) {
        Write-Host '##vso[task.complete result=SucceededWithIssues;]Some slots were skipped because their PR state could not be confirmed.'
    }
}

switch ($Operation) {
    'Deploy' { Invoke-Deploy }
    'Cleanup' { Invoke-Cleanup }
}
$global:LASTEXITCODE = 0


