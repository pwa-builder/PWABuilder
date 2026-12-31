$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot '..\test-windows-packaging.ps1'

function New-TestZip([hashtable] $Entries) {
    $stream = [IO.MemoryStream]::new()
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $Entries.Keys) {
            $entry = $archive.CreateEntry($name)
            $content = if ($Entries[$name] -is [byte[]]) { $Entries[$name] } else { [Text.Encoding]::UTF8.GetBytes($Entries[$name]) }
            $output = $entry.Open()
            try { $output.Write($content, 0, $content.Length) } finally { $output.Dispose() }
        }
    } finally {
        $archive.Dispose()
    }
    try { return ,$stream.ToArray() } finally { $stream.Dispose() }
}

function Invoke-WebRequest {
    param($Uri, $Method, $ContentType, $Body, $TimeoutSec, $MaximumRedirection, $OutFile,
        [switch] $SkipHttpErrorCheck, [switch] $PassThru)
    if ("$Uri" -cne 'https://packager.example/Msix/GenerateZip' -or $Method -ne 'Post') {
        throw 'The smoke gate must generate a package, not check the home page.'
    }
    $request = $Body | ConvertFrom-Json
    if ($ContentType -ne 'application/json' -or $request.url -cne 'https://pwa-builder.github.io/nimbus/' -or
        $request.manifest -or $request.manifestUrl -or -not $request.packageId -or -not $request.version) {
        throw 'The smoke request must exercise manifest discovery for Nimbus.'
    }
    if ($TimeoutSec -ne 180 -or $MaximumRedirection -ne 0 -or -not $SkipHttpErrorCheck -or -not $PassThru) {
        throw 'The packaging request must be bounded and must not follow redirects.'
    }
    $global:WindowsPackagingSmokeTest.DownloadPath = $OutFile
    [IO.File]::WriteAllBytes($OutFile, $global:WindowsPackagingSmokeTest.ResponseBytes)
    return [pscustomobject]@{ StatusCode = $global:WindowsPackagingSmokeTest.Status }
}

$cases = @(
    @{ Name = 'Accepts a bundle and a sideload package with generated images' }
    @{ Name = 'Rejects the production HTTP 500 even if the body is a ZIP'; Status = 500; Reject = $true }
    @{ Name = 'Rejects a container warmup response'; Status = 202; Reject = $true }
    @{ Name = 'Rejects an HTTP 200 HTML page'; Html = $true; Reject = $true }
    @{ Name = 'Rejects an archive with no store bundle'; NoBundle = $true; Reject = $true }
    @{ Name = 'Rejects a sideload package with no manifest'; NoManifest = $true; Reject = $true }
    @{ Name = 'Rejects a sideload package with no generated images'; NoImages = $true; Reject = $true }
    @{ Name = 'Rejects an invalid store bundle'; InvalidBundle = $true; Reject = $true }
)
try {
    foreach ($case in $cases) {
        $packageEntries = @{ 'AppxManifest.xml' = '<Package />'; 'Assets/icon.png' = [byte[]](137, 80, 78, 71, 13, 10, 26, 10) }
        if ($case.NoManifest) { $packageEntries.Remove('AppxManifest.xml') }
        if ($case.NoImages) { $packageEntries.Remove('Assets/icon.png') }
        $bundleEntries = @{ 'AppxMetadata/AppxBundleManifest.xml' = '<Bundle />' }
        $entries = @{ 'Nimbus.sideload.msix' = (New-TestZip $packageEntries) }
        if (-not $case.NoBundle) {
            $entries['Nimbus.msixbundle'] = if ($case.InvalidBundle) { [Text.Encoding]::UTF8.GetBytes('not a bundle') } else { New-TestZip $bundleEntries }
        }
        $global:WindowsPackagingSmokeTest = @{
            ResponseBytes = if ($case.Html) { [Text.Encoding]::UTF8.GetBytes('<html>healthy home page</html>') } else { New-TestZip $entries }
            Status = if ($case.Status) { $case.Status } else { 200 }
            DownloadPath = $null
        }
        $failure = $null
        try { & $scriptPath -Url 'https://packager.example/' } catch { $failure = $_ }
        if ([bool]$failure -ne [bool]$case.Reject) { throw "$($case.Name): unexpected result: $failure" }
        if (-not $global:WindowsPackagingSmokeTest.DownloadPath) { throw "$($case.Name): the packaging endpoint was not exercised." }
        if (Test-Path -LiteralPath $global:WindowsPackagingSmokeTest.DownloadPath) { throw "$($case.Name): the downloaded response was not cleaned up." }
        Write-Host "PASS: $($case.Name)"
    }
} finally {
    Remove-Variable WindowsPackagingSmokeTest -Scope Global -ErrorAction SilentlyContinue
}

& {
    $pipeline = Get-Content (Join-Path $PSScriptRoot '..\..\microsoft-store.yml') -Raw
    $function = [regex]::Match($pipeline, '(?ms)^ {24}function Set-PreviewImage.*?(?=^ {24}function Wait-Preview)')
    if (-not $function.Success) { throw 'Staging image deployment function not found.' }
    . ([scriptblock]::Create(($function.Value -replace '(?m)^ {24}', '')))
    $configUrl = 'https://management.example/config'
    $oldTemp = $env:AGENT_TEMPDIRECTORY
    $oldExitCode = $global:LASTEXITCODE
    $env:AGENT_TEMPDIRECTORY = [IO.Path]::GetTempPath()
    function Invoke-SlotAction([string] $Action) { $events.Add($Action) }
    function Wait-Preview([int] $TimeoutSeconds, [int] $ExpectedStatusCode = 200) {
        if ($ExpectedStatusCode -ne 403) { throw 'Must observe the stopped endpoint, not a healthy old container.' }
        $events.Add('observed-stopped')
        return $stopReady
    }
    function az {
        $global:LASTEXITCODE = 0
        if ($args -contains 'patch') { $events.Add('patch') } else { return 'DOCKER|test' }
    }
    try {
        foreach ($stopReady in @($true, $false)) {
            $events = [Collections.Generic.List[string]]::new()
            $failure = $null
            try { Set-PreviewImage 'DOCKER|test' } catch { $failure = $_ }
            if ($stopReady) {
                if ($failure -or ($events -join ',') -cne 'stop,observed-stopped,patch,start') {
                    throw "A new deployment must wait for the old endpoint to stop before updating its image: $events $failure"
                }
            } elseif (-not $failure -or ($events -join ',') -cne 'stop,observed-stopped,start') {
                throw 'An unobserved stop must fail without patching the image, while attempting to restore the running slot.'
            }
            Write-Host "PASS: Staging image update requires observed stop=$stopReady"
        }
    } finally {
        $env:AGENT_TEMPDIRECTORY = $oldTemp
        $global:LASTEXITCODE = $oldExitCode
    }
}
