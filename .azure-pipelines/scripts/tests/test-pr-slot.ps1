$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot '..\manage-pr-slot.ps1'
$sub = '00000000-1111-2222-3333-444444444444'
$sha = 'a' * 40
$newSha = 'b' * 40
$arm = '/subscriptions/' + $sub + '/resourceGroups/pwabuilder-prod/providers/Microsoft.Web/sites'
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('prslot-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot | Out-Null
$savedEnv = @{}
foreach ($name in 'BUILD_REASON', 'BUILD_REPOSITORY_NAME', 'BUILD_REPOSITORY_PROVIDER', 'BUILD_SOURCEBRANCH', 'BUILD_BUILDID',
    'SYSTEM_PULLREQUEST_ISFORK', 'SYSTEM_PULLREQUEST_TARGETBRANCH', 'SYSTEM_PULLREQUEST_PULLREQUESTNUMBER',
    'SYSTEM_PULLREQUEST_SOURCECOMMITID', 'AGENT_TEMPDIRECTORY') {
    $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
}

function Start-Sleep { param($Seconds, $Milliseconds) $global:T.Sleeps.Add($Seconds) }

function az {
    $command = $args -join ' '
    $global:T.Commands.Add($command)
    $global:LASTEXITCODE = 0
    foreach ($fail in $global:T.Fail) {
        if ($command -like "*$fail*") { $global:LASTEXITCODE = 1; return }
    }
    switch -Wildcard ($command) {
        'account show *' { return $global:T.Subscription }
        'webapp deployment slot list *' { return (ConvertTo-Json -InputObject @($global:T.Slots | ForEach-Object { @{ name = "$($global:T.App)/$_" } }) -Compress) }
        'webapp deployment slot delete *' { $global:T.Deleted.Add($args[[Array]::IndexOf($args, '--slot') + 1]); return '{}' }
        'webapp log download *' { $global:T.LogDownloads++; $global:LASTEXITCODE = 1; return }
        'acr repository show *' { return ($global:T.Acr | ConvertTo-Json -Compress -Depth 5) }
        'rest --method get *slots/pr-*/config/web*' {
            $merged = @{} + $global:T.TargetConfig
            foreach ($k in $global:T.Patch.Keys) { $merged[$k] = $global:T.Patch[$k] }
            return (@{ properties = $merged } | ConvertTo-Json -Compress -Depth 5)
        }
        'rest --method get *slots/*/config/web*' { return (@{ properties = $global:T.SourceConfig } | ConvertTo-Json -Compress -Depth 5) }
        'rest --method get *slots/pr-*' {
            return (@{ id = 'x'; tags = $global:T.Tags; properties = @{ defaultHostName = $global:T.HostName } } | ConvertTo-Json -Compress -Depth 5)
        }
        'rest --method get *' { return (@{ id = 'x'; identity = $global:T.Identity; properties = $global:T.Site } | ConvertTo-Json -Compress -Depth 8) }
        'rest --method post *config/appsettings/list*' { return (@{ properties = $global:T.Settings } | ConvertTo-Json -Compress) }
        'rest --method post *config/connectionstrings/list*' { return (@{ properties = @{} } | ConvertTo-Json -Compress) }
        'rest --method patch *' {
            $body = Get-Content -LiteralPath $args[[Array]::IndexOf($args, '--body') + 1].Substring(1) -Raw | ConvertFrom-Json -AsHashtable
            foreach ($k in $body.properties.Keys) { $global:T.Patch[$k] = $body.properties[$k] }
            return '{}'
        }
        'rest --method put *' {
            $body = Get-Content -LiteralPath $args[[Array]::IndexOf($args, '--body') + 1].Substring(1) -Raw | ConvertFrom-Json -AsHashtable
            $global:T.Puts.Add(@{ Url = $command; Body = $body })
            return '{}'
        }
        default { return '{}' }
    }
}

function Invoke-WebRequest {
    param($Uri, $Headers, $TimeoutSec, $MaximumRedirection, [switch] $SkipHttpErrorCheck)
    if ("$Uri" -like 'https://api.github.com/*') {
        $global:T.GitHubCalls++
        $index = [Math]::Min($global:T.GitHubCalls, $global:T.GitHub.Count) - 1
        $reply = $global:T.GitHub[$index]
        if ($reply.Throw) { throw 'network down' }
        return [pscustomobject]@{ StatusCode = $reply.Status; Content = $reply.Body; Headers = $(if ($reply.Headers) { $reply.Headers } else { @{} }) }
    }
    $global:T.Ready.Add("$Uri")
    return [pscustomobject]@{ StatusCode = $global:T.ReadyStatus; Content = ''; Headers = @{} }
}

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw "FAILED: $Message" }
}

function New-PrJson([int] $Number, [string] $State, [string] $Head = $sha, [string] $Repo = 'pwa-builder/PWABuilder', [string] $Base = 'main') {
    return (@{ number = $Number; state = $State; head = @{ sha = $Head; repo = @{ full_name = $Repo } }; base = @{ ref = $Base } } | ConvertTo-Json -Compress -Depth 5)
}

$apps = @{
    web = @{ Name = 'pwabuilder'; Source = 'preview'; Repo = 'pwabuilder'; Windows = $false; Ready = '/' }
    gp = @{ Name = 'pwabuilder-cloudapk'; Source = 'staging'; Repo = 'pwabuilder/cloudapk-prod'; Windows = $false; Ready = '/ping' }
    ms = @{ Name = 'pwabuilder-windows-docker'; Source = 'staging'; Repo = 'pwa-windows'; Windows = $true; Ready = '/' }
}
$identities = @{
    type = 'SystemAssigned, UserAssigned'
    userAssignedIdentities = @{
        '/subscriptions/s/identities/pull' = @{ clientId = 'pull-client' }
        '/subscriptions/s/identities/other' = @{ clientId = 'other-client' }
    }
}

function Reset-Case($case) {
    $key = if ($case.App) { $case.App } else { 'web' }
    $a = $apps[$key]
    $digest = 'sha256:' + ('c' * 64)
    $tag = "pwabuilder.azurecr.io/$($a.Repo):pr-123-$sha-777-1"
    $global:T = [pscustomobject]@{
        App = $a.Name; Commands = [System.Collections.Generic.List[string]]::new(); Deleted = [System.Collections.Generic.List[string]]::new()
        Puts = [System.Collections.Generic.List[object]]::new(); Sleeps = [System.Collections.Generic.List[object]]::new()
        Ready = [System.Collections.Generic.List[string]]::new(); ReadyStatus = $(if ($case.ReadyStatus) { $case.ReadyStatus } else { 200 })
        LogDownloads = 0; GitHubCalls = 0; Patch = @{}
        Subscription = $(if ($case.Subscription) { $case.Subscription } else { $sub })
        Fail = @($case.Fail | Where-Object { $_ })
        Slots = @($(if ($case.ContainsKey('Slots')) { $case.Slots } else { @($a.Source) }))
        Tags = $case.Tags
        HostName = $(if ($case.HostName) { $case.HostName } else { "$($a.Name)-pr-123.azurewebsites.net" })
        GitHub = @($(if ($case.GitHub) { $case.GitHub } else { @(@{ Status = 200; Body = (New-PrJson 123 'open') }) }))
        Acr = $(if ($case.Acr) { $case.Acr } else { @{ digest = $digest; changeableAttributes = @{ writeEnabled = -not $a.Windows; deleteEnabled = -not $a.Windows } } })
        Identity = $(if ($case.Identity) { $case.Identity } else { $identities })
        Settings = @{ KeepMe = 'a "quoted" value & more'; AppSettings__AzureManagedIdentityApplicationId = '' }
        Site = @{ reserved = -not $a.Windows; isXenon = $a.Windows; virtualNetworkSubnetId = '/subscriptions/s/resourceGroups/rg/providers/Microsoft.Network/virtualNetworks/vn/subnets/sn' }
        SourceConfig = $(if ($case.SourceConfig) { $case.SourceConfig } else {
            @{ autoSwapSlotName = ''; acrUseManagedIdentityCreds = $true; acrUserManagedIdentityID = 'pull-client'
               ($(if ($a.Windows) { 'windowsFxVersion' } else { 'linuxFxVersion' })) = 'DOCKER|old' } })
        TargetConfig = @{ autoSwapSlotName = '' }
    }
    if ($case.Site) { foreach ($k in $case.Site.Keys) { $global:T.Site[$k] = $case.Site[$k] } }
    if ($case.Settings) { foreach ($k in $case.Settings.Keys) { $global:T.Settings[$k] = $case.Settings[$k] } }
    $env:BUILD_REASON = 'PullRequest'
    $env:BUILD_REPOSITORY_NAME = 'pwa-builder/PWABuilder'
    $env:BUILD_REPOSITORY_PROVIDER = 'GitHub'
    $env:BUILD_SOURCEBRANCH = 'refs/pull/123/merge'
    $env:BUILD_BUILDID = '777'
    $env:SYSTEM_PULLREQUEST_ISFORK = 'False'
    $env:SYSTEM_PULLREQUEST_TARGETBRANCH = 'main'
    $env:SYSTEM_PULLREQUEST_PULLREQUESTNUMBER = '123'
    $env:SYSTEM_PULLREQUEST_SOURCECOMMITID = $sha
    $env:AGENT_TEMPDIRECTORY = $tempRoot
    foreach ($k in $case.Env.Keys) { [Environment]::SetEnvironmentVariable($k, $case.Env[$k]) }
    return @{ App = $a; Tag = $tag; Reference = $(if ($a.Windows) { $tag } else { "pwabuilder.azurecr.io/$($a.Repo)@$digest" }) }
}

$writes = 'webapp deployment slot create *', 'webapp stop *', 'webapp start *', 'webapp restart *', 'tag update *', 'webapp identity assign *',
    'webapp vnet-integration add *', 'rest --method patch *', 'rest --method put *', 'webapp deployment slot delete *'
function Get-Count($pattern) { return @($global:T.Commands | Where-Object { $_ -like $pattern }).Count }
function Get-WriteCount { return ($writes | ForEach-Object { Get-Count $_ } | Measure-Object -Sum).Sum }

$deployCases = @(
    @{ Name = 'Creates a web PR slot, cloning preview, stopping before one start'; Expect = 'create' }
    @{ Name = 'Updates an existing slot without recreating it'; Expect = 'update'; Slots = @('preview', 'pr-123'); Tags = @{ prBuildId = '700' } }
    @{ Name = 'Redeploys the same build ID (re-run attempt)'; Expect = 'update'; Slots = @('preview', 'pr-123'); Tags = @{ prBuildId = '777' } }
    @{ Name = 'Web PR analysis queue does not inherit a production queue override'; Expect = 'create'; Settings = @{ AppSettings__AnalysisJobQueueName = 'analysis-jobs-production' } }
    @{ Name = 'Web PR redeploy replaces an old isolated queue override'; Expect = 'update'; Slots = @('preview', 'pr-123'); Settings = @{ AppSettings__AnalysisJobQueueName = 'analysis-jobs-pr-123' } }
    @{ Name = 'Skips when the slot already runs a newer build'; Expect = 'skip'; Slots = @('preview', 'pr-123'); Tags = @{ prBuildId = '900' } }
    @{ Name = 'Closed PR turns a deploy into a delete'; Expect = 'delete'; Slots = @('preview', 'pr-123'); GitHub = @(@{ Status = 200; Body = (New-PrJson 123 'closed') }) }
    @{ Name = 'Closed PR without a slot does nothing'; Expect = 'skip'; GitHub = @(@{ Status = 200; Body = (New-PrJson 123 'closed') }) }
    @{ Name = 'Superseded head commit is skipped'; Expect = 'skip'; GitHub = @(@{ Status = 200; Body = (New-PrJson 123 'open' $newSha) }) }
    @{ Name = 'PR retargeted away from main is skipped'; Expect = 'skip'; GitHub = @(@{ Status = 200; Body = (New-PrJson 123 'open' $sha 'pwa-builder/PWABuilder' 'dev') }) }
    @{ Name = 'Head repo outside the trusted repo is skipped'; Expect = 'skip'; GitHub = @(@{ Status = 200; Body = (New-PrJson 123 'open' $sha 'someone/PWABuilder') }) }
    @{ Name = 'GitHub rate limit does not block a deploy'; Expect = 'create'; GitHub = @(@{ Status = 403; Body = '{}'; Headers = @{ 'x-ratelimit-remaining' = '0'; 'x-ratelimit-reset' = '99999999999' } }) }
    @{ Name = 'GitHub outage does not block a deploy'; Expect = 'create'; GitHub = @(@{ Throw = $true }) }
    @{ Name = 'Google Play uses /ping and the nonproduction package job queue'; Expect = 'create'; App = 'gp' }
    @{ Name = 'Google Play ignores a production queue override'; Expect = 'create'; App = 'gp'; Settings = @{ PACKAGE_JOB_QUEUE_NAME = 'googleplay-package-jobs-prod' } }
    @{ Name = 'Google Play redeploy replaces an old isolated queue override'; Expect = 'update'; App = 'gp'; Slots = @('staging', 'pr-123'); Settings = @{ PACKAGE_JOB_QUEUE_NAME = 'googleplay-package-jobs-pr-123' } }
    @{ Name = 'Microsoft Store deploys the locked unique tag via windowsFxVersion'; Expect = 'create'; App = 'ms' }
    @{ Name = 'Fork PR is refused before any Azure call'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_ISFORK = 'True' }; NoAzure = $true }
    @{ Name = 'Missing fork flag is refused'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_ISFORK = '$(System.PullRequest.IsFork)' }; NoAzure = $true }
    @{ Name = 'Non-PR build is refused'; Expect = 'error'; Env = @{ BUILD_REASON = 'IndividualCI'; BUILD_SOURCEBRANCH = 'refs/heads/main' }; NoAzure = $true }
    @{ Name = 'Wrong target branch is refused'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_TARGETBRANCH = 'release' }; NoAzure = $true }
    @{ Name = 'Wrong repository is refused'; Expect = 'error'; Env = @{ BUILD_REPOSITORY_NAME = 'someone/PWABuilder' }; NoAzure = $true }
    @{ Name = 'Leading-zero PR number is refused'; Expect = 'error'; Env = @{ BUILD_SOURCEBRANCH = 'refs/pull/0123/merge' }; NoAzure = $true }
    @{ Name = 'Non-numeric PR ref is refused'; Expect = 'error'; Env = @{ BUILD_SOURCEBRANCH = 'refs/pull/12;3/merge' }; NoAzure = $true }
    @{ Name = 'Mismatched reported PR number is refused'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_PULLREQUESTNUMBER = '124' }; NoAzure = $true }
    @{ Name = 'Invalid head commit is refused'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_SOURCECOMMITID = 'abc' }; NoAzure = $true }
    @{ Name = 'Image tag for another commit is refused'; Expect = 'error'; Env = @{ SYSTEM_PULLREQUEST_SOURCECOMMITID = $newSha }; NoAzure = $true }
    @{ Name = 'Unsupported app is refused'; Expect = 'error'; AppName = 'pwabuilder-production'; NoAzure = $true }
    @{ Name = 'Wrong subscription is refused before any write'; Expect = 'error'; Subscription = '99999999-1111-2222-3333-444444444444' }
    @{ Name = 'Image digest that does not match the built tag is refused'; Expect = 'error'; Reference = ('pwabuilder.azurecr.io/pwabuilder@sha256:' + ('d' * 64)) }
    @{ Name = 'Unlocked Windows tag is refused'; Expect = 'error'; App = 'ms'; Acr = @{ digest = ('sha256:' + ('c' * 64)); changeableAttributes = @{ writeEnabled = $true; deleteEnabled = $true } } }
    @{ Name = 'Auto-swap on the source slot is refused'; Expect = 'error'; SourceConfig = @{ autoSwapSlotName = 'production'; acrUseManagedIdentityCreds = $true; linuxFxVersion = 'DOCKER|old' } }
    @{ Name = 'Source without managed-identity ACR pulls is refused'; Expect = 'error'; SourceConfig = @{ autoSwapSlotName = ''; acrUseManagedIdentityCreds = $false; linuxFxVersion = 'DOCKER|old' } }
    @{ Name = 'Ambiguous pull identity is refused'; Expect = 'error'; SourceConfig = @{ autoSwapSlotName = ''; acrUseManagedIdentityCreds = $true; linuxFxVersion = 'DOCKER|old' } }
    @{ Name = 'System-assigned-only source is refused'; Expect = 'error'; Identity = @{ type = 'SystemAssigned' } }
    @{ Name = 'Unexpected slot hostname is refused'; Expect = 'error'; HostName = 'evil.example.com' }
    @{ Name = 'Readiness timeout fails the run and prints diagnostics'; Expect = 'notready'; ReadyStatus = 503 }
    @{ Name = 'Slot creation failure surfaces'; Expect = 'error'; Fail = 'webapp deployment slot create' }
    @{ Name = 'Settings copy failure surfaces'; Expect = 'error'; Fail = 'rest --method put' }
)

foreach ($case in $deployCases) {
    $ctx = Reset-Case $case
    $appName = if ($case.AppName) { $case.AppName } else { $ctx.App.Name }
    $reference = if ($case.Reference) { $case.Reference } else { $ctx.Reference }
    $failed = $false
    try {
        & $scriptPath -Operation Deploy -AppName $appName -ImageReference $reference -ImageTag $ctx.Tag `
            -ExpectedSubscriptionId $sub -ReadyTimeoutSeconds 1 -PollIntervalSeconds 1 -GitHubRetryBudgetSeconds 20 6>$null
    } catch {
        $failed = $true
        if ($case.Expect -notin 'error', 'notready') { throw "$($case.Name): $($_.Exception.Message)" }
    }
    Assert-True ($failed -eq ($case.Expect -in 'error', 'notready')) "$($case.Name): unexpected error result"
    if ($case.Name -like 'Ambiguous*') {
        # The mock source config has no acrUserManagedIdentityID, so two identities are ambiguous.
        Assert-True ($failed) 'ambiguity must fail'
    }
    switch ($case.Expect) {
        'create' {
            Assert-True ((Get-Count 'webapp deployment slot create *--slot pr-123*--configuration-source *') -eq 1) "$($case.Name): must clone the source slot"
            Assert-True ((Get-Count "*--configuration-source $($ctx.App.Source)*") -eq 1) "$($case.Name): must clone from $($ctx.App.Source)"
        }
        'update' { Assert-True ((Get-Count 'webapp deployment slot create *') -eq 0) "$($case.Name): must reuse the slot" }
        'skip' { Assert-True ((Get-WriteCount) -eq 0) "$($case.Name): must not change anything" }
        'delete' {
            Assert-True ($global:T.Deleted.Count -eq 1 -and $global:T.Deleted[0] -ceq 'pr-123') "$($case.Name): must delete only pr-123"
            Assert-True ((Get-Count 'webapp stop *') -eq 0 -and $global:T.Puts.Count -eq 0) "$($case.Name): must not deploy"
        }
        'notready' {
            Assert-True ($global:T.LogDownloads -eq 1) "$($case.Name): must try to download diagnostics"
            Assert-True ((Get-Count 'webapp restart *') -eq 0) "$($case.Name): must not restart"
        }
        'error' {
            if ($case.NoAzure) { Assert-True ($global:T.Commands.Count -eq 0) "$($case.Name): must be refused before contacting Azure" }
            if ($case.Subscription) { Assert-True ((Get-WriteCount) -eq 0) "$($case.Name): must not write" }
            Assert-True ((Get-Count 'webapp deployment slot delete *') -eq 0) "$($case.Name): must not delete"
        }
    }
    if ($case.Expect -in 'create', 'update') {
        $a = $ctx.App
        Assert-True ((Get-Count 'webapp start *--slot pr-123*') -eq 1) "$($case.Name): must start exactly once"
        Assert-True ((Get-Count 'webapp restart *') -eq 0) "$($case.Name): must not issue a second restart"
        $order = @($global:T.Commands | ForEach-Object { if ($_ -like 'webapp stop *') { 'stop' } elseif ($_ -like 'rest --method patch *' -or $_ -like 'rest --method put *') { 'write' } elseif ($_ -like 'webapp start *') { 'start' } })
        Assert-True (($order -join ',') -ceq 'stop,write,write,write,start') "$($case.Name): order must be stop, config writes, start (was $($order -join ','))"
        Assert-True ($global:T.Ready.Count -eq 1 -and $global:T.Ready[0] -ceq "https://$($a.Name)-pr-123.azurewebsites.net$($a.Ready)") "$($case.Name): must poll the PR slot at $($a.Ready)"
        $fx = if ($a.Windows) { 'windowsFxVersion' } else { 'linuxFxVersion' }
        Assert-True ($global:T.Patch[$fx] -ceq "DOCKER|$($ctx.Reference)") "$($case.Name): must set $fx to the run's image"
        Assert-True ($global:T.Patch.acrUserManagedIdentityID -ceq 'pull-client' -and $global:T.Patch.acrUseManagedIdentityCreds -eq $true) "$($case.Name): must keep managed-identity pulls"
        $settings = @($global:T.Puts | Where-Object { $_.Url -like '*slots/pr-123/config/appsettings?*' })
        Assert-True ($settings.Count -eq 1 -and $settings[0].Body.properties.KeepMe -ceq 'a "quoted" value & more') "$($case.Name): must copy app settings intact"
        Assert-True ($settings[0].Body.properties.AppSettings__AzureManagedIdentityApplicationId -ceq 'pull-client') "$($case.Name): must fill an empty runtime identity"
        $queueSettings = @('AppSettings__AnalysisJobQueueName', 'PACKAGE_JOB_QUEUE_NAME')
        $expectedQueue = @{ 'pwabuilder' = @('AppSettings__AnalysisJobQueueName', 'analysis-jobs-staging'); 'pwabuilder-cloudapk' = @('PACKAGE_JOB_QUEUE_NAME', 'googleplay-package-jobs-nonprod') }[$a.Name]
        if ($expectedQueue) {
            Assert-True ($settings[0].Body.properties.($expectedQueue[0]) -ceq $expectedQueue[1]) "$($case.Name): PR slot must use $($expectedQueue[1])"
        }
        foreach ($name in $queueSettings) {
            if (-not $expectedQueue -or $name -cne $expectedQueue[0]) {
                Assert-True (-not $settings[0].Body.properties.ContainsKey($name)) "$($case.Name): must not invent a queue setting ($name)"
            }
        }
        Assert-True ((Get-Count 'rest --method put *slots/pr-123/config/connectionstrings?*') -eq 1) "$($case.Name): must copy connection strings"
        Assert-True ((Get-Count 'webapp vnet-integration add *--slot pr-123*--skip-delegation-check*') -eq 1) "$($case.Name): must join the source subnet"
        Assert-True ((Get-Count 'webapp identity assign *--slot pr-123*pull*') -eq 1) "$($case.Name): must assign the source identities"
        Assert-True ((Get-Count 'tag update *slots/pr-123*prBuildId=777*') -eq 1) "$($case.Name): must record the build ID"
        $touched = @($global:T.Commands | Where-Object { $_ -match '--slot (preview|staging|production)' -and $_ -notmatch '^(webapp deployment slot list)' })
        Assert-True ($touched.Count -eq 0) "$($case.Name): must never act on a non-PR slot"
        $writeUrls = @($global:T.Commands | Where-Object { $_ -like 'rest --method put *' -or $_ -like 'rest --method patch *' })
        Assert-True (@($writeUrls | Where-Object { $_ -notlike '*slots/pr-123/*' }).Count -eq 0) "$($case.Name): writes must target pr-123 only"
        $summary = Get-Content -LiteralPath (Join-Path $tempRoot "pr-slot-$($a.Name)-123.md") -Raw
        Assert-True ($summary -like "*https://$($a.Name)-pr-123.azurewebsites.net*") "$($case.Name): summary must carry the slot URL"
    }
    Write-Host "ok - $($case.Name)"
}

# Cleanup
function Invoke-Cleanup([hashtable] $Case, [switch] $DryRun, [string[]] $AppList) {
    $c = @{ Slots = $Case.Slots; GitHub = $Case.GitHub; Fail = $Case.Fail; Env = @{ BUILD_REASON = 'Schedule'; BUILD_SOURCEBRANCH = 'refs/heads/main' } }
    if ($Case.Env) { foreach ($k in $Case.Env.Keys) { $c.Env[$k] = $Case.Env[$k] } }
    Reset-Case $c | Out-Null
    $global:T.GitHub = $Case.GitHub
    $global:T | Add-Member -NotePropertyName PerPr -NotePropertyValue $Case.PerPr -Force
    $global:T | Add-Member -NotePropertyName Seen -NotePropertyValue @{} -Force
    $params = @{ Operation = 'Cleanup'; ExpectedSubscriptionId = $sub; GitHubRetryBudgetSeconds = 30 }
    if ($DryRun) { $params.DryRun = $true }
    if ($AppList) { $params.CleanupApps = $AppList }
    & $scriptPath @params 6>$null
}

# One GitHub reply per PR number, keyed by the number in the request URL.
function Invoke-WebRequest {
    param($Uri, $Headers, $TimeoutSec, $MaximumRedirection, [switch] $SkipHttpErrorCheck)
    if ("$Uri" -like 'https://api.github.com/*') {
        $global:T.GitHubCalls++
        $number = [int] ("$Uri" -replace '^.*/pulls/', '')
        $replies = @($global:T.PerPr[$number])
        if (-not $global:T.Seen.ContainsKey($number)) { $global:T.Seen[$number] = 0 }
        $global:T.Seen[$number]++
        $reply = $replies[[Math]::Min($global:T.Seen[$number], $replies.Count) - 1]
        if ($reply.Throw) { throw 'network down' }
        return [pscustomobject]@{ StatusCode = $reply.Status; Content = $reply.Body; Headers = $(if ($reply.Headers) { $reply.Headers } else { @{} }) }
    }
    $global:T.Ready.Add("$Uri")
    return [pscustomobject]@{ StatusCode = $global:T.ReadyStatus; Content = ''; Headers = @{} }
}

$closed = { param($n) @{ Status = 200; Body = (New-PrJson $n 'closed') } }
$open = { param($n) @{ Status = 200; Body = (New-PrJson $n 'open') } }

# Closed deleted, open kept, rate-limited skipped, 404 skipped; non-PR and malformed slots never touched.
Invoke-Cleanup @{
    Slots = @('preview', 'maintenance', 'pr-1', 'pr-2', 'pr-3', 'pr-4', 'pr-007', 'pr-abc', 'pr-12x', 'staging')
    PerPr = @{
        1 = @(& $closed 1); 2 = @(& $open 2)
        3 = @(@{ Status = 403; Body = '{}'; Headers = @{ 'Retry-After' = '9999' } })
        4 = @(@{ Status = 404; Body = '{}' })
    }
} -AppList 'pwabuilder'
Assert-True ($global:T.Deleted.Count -eq 1 -and $global:T.Deleted[0] -ceq 'pr-1') 'cleanup must delete only the closed PR slot'
Assert-True ($global:T.Sleeps.Count -eq 0) 'a rate limit longer than the budget must not sleep'
Write-Host 'ok - cleanup deletes only closed pr-<number> slots and skips unknown states'

# Rate limit that clears within the budget is retried.
Invoke-Cleanup @{
    Slots = @('pr-1')
    PerPr = @{ 1 = @(@{ Status = 429; Body = '{}'; Headers = @{ 'Retry-After' = '3' } }, (& $closed 1)) }
} -AppList 'pwabuilder'
Assert-True ($global:T.Deleted.Count -eq 1 -and $global:T.Sleeps.Count -eq 1 -and $global:T.Sleeps[0] -eq 3) 'cleanup must honor Retry-After and then delete'
Write-Host 'ok - cleanup retries a rate limit within its budget'

# Network failure never deletes.
Invoke-Cleanup @{ Slots = @('pr-1'); PerPr = @{ 1 = @(@{ Throw = $true }) } } -AppList 'pwabuilder'
Assert-True ($global:T.Deleted.Count -eq 0) 'cleanup must not delete when GitHub is unreachable'
Write-Host 'ok - cleanup never deletes on a network failure'

# Reopened between the two reads.
Invoke-Cleanup @{ Slots = @('pr-1'); PerPr = @{ 1 = @((& $closed 1), (& $open 1)) } } -AppList 'pwabuilder'
Assert-True ($global:T.Deleted.Count -eq 0) 'cleanup must recheck before deleting'
Write-Host 'ok - cleanup rechecks the PR state immediately before deleting'

# Dry run.
Invoke-Cleanup @{ Slots = @('pr-1'); PerPr = @{ 1 = @(& $closed 1) } } -DryRun -AppList 'pwabuilder'
Assert-True ($global:T.Deleted.Count -eq 0) 'dry run must not delete'
Assert-True ((Get-Count 'webapp deployment slot delete *') -eq 0) 'dry run must not call delete'
Write-Host 'ok - cleanup dry run deletes nothing'

# Deletion failure is reported after the whole table is processed.
$failed = $false
try { Invoke-Cleanup @{ Slots = @('pr-1'); PerPr = @{ 1 = @(& $closed 1) }; Fail = 'webapp deployment slot delete' } -AppList 'pwabuilder' } catch { $failed = $true }
Assert-True $failed 'a failed deletion must fail the run'
Write-Host 'ok - cleanup fails the run when a deletion fails'

# All apps by default; each app's closed slot is deleted, shared PR numbers are read once.
Invoke-Cleanup @{ Slots = @('pr-5'); PerPr = @{ 5 = @(& $closed 5) } }
Assert-True ($global:T.Deleted.Count -eq 3) 'cleanup must cover all three apps by default'
Assert-True ($global:T.GitHubCalls -eq 4) 'each PR must be read once, plus one recheck per delete'
Write-Host 'ok - cleanup covers all three apps'

# Refuses to run outside main / scheduled-or-manual.
foreach ($env2 in @(@{ BUILD_SOURCEBRANCH = 'refs/heads/feature' }, @{ BUILD_REASON = 'PullRequest' }, @{ BUILD_REASON = 'IndividualCI' })) {
    $failed = $false
    try { Invoke-Cleanup @{ Slots = @('pr-1'); PerPr = @{ 1 = @(& $closed 1) }; Env = $env2 } -AppList 'pwabuilder' } catch { $failed = $true }
    Assert-True ($failed -and $global:T.Commands.Count -eq 0) 'cleanup must refuse untrusted triggers before contacting Azure'
}
Write-Host 'ok - cleanup refuses non-main and non-scheduled runs'

foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) }
Remove-Item -LiteralPath $tempRoot -Recurse -Force
Write-Host 'All PR slot script tests passed.'



