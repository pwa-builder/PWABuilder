param(
    [Parameter(Mandatory)][uri] $Url,
    [ValidateRange(1, 600)][int] $TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $Url.IsAbsoluteUri -or $Url.Scheme -ne 'https') { throw 'An absolute HTTPS packager URL is required.' }
$download = Join-Path ([IO.Path]::GetTempPath()) ('pwabuilder-package-smoke-' + [guid]::NewGuid().ToString('N') + '.zip')
try {
    # Omit the manifest so the deployed container must discover it and download public icons itself.
    $body = @{
        packageId = 'PWABuilder.DeploymentSmokeTest'
        url = 'https://pwa-builder.github.io/nimbus/'
        version = '1.0.0'
    } | ConvertTo-Json
    $response = Invoke-WebRequest -Method Post -Uri ([uri]::new($Url, '/Msix/GenerateZip')) `
        -ContentType 'application/json' -Body $body -TimeoutSec $TimeoutSeconds `
        -MaximumRedirection 0 -SkipHttpErrorCheck -OutFile $download -PassThru
    if ($response.StatusCode -ne 200) {
        throw "Windows packaging smoke test returned HTTP $($response.StatusCode). Check the deployed container's outbound connectivity and packaging logs."
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($download)
    try {
        $bundles = @($archive.Entries | Where-Object FullName -like '*.msixbundle')
        $sideloads = @($archive.Entries | Where-Object FullName -like '*.sideload.msix')
        if ($bundles.Count -ne 1 -or $sideloads.Count -ne 1) {
            throw 'Windows packaging smoke test did not return a store bundle and a sideload package.'
        }
        foreach ($entry in @($bundles[0], $sideloads[0])) {
            $stream = $entry.Open()
            try {
                $package = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
                try {
                    $manifestName = if ($entry -eq $bundles[0]) { 'AppxMetadata/AppxBundleManifest.xml' } else { 'AppxManifest.xml' }
                    $manifest = $package.GetEntry($manifestName)
                    if ($null -eq $manifest -or $manifest.Length -eq 0) {
                        throw 'Windows packaging smoke test returned a package without its manifest.'
                    }
                    if ($entry -eq $sideloads[0] -and
                        @($package.Entries | Where-Object { $_.FullName -like '*.png' -and $_.Length -gt 0 }).Count -eq 0) {
                        throw 'Windows packaging smoke test returned a package without generated PNG images.'
                    }
                } finally {
                    $package.Dispose()
                }
            } finally {
                $stream.Dispose()
            }
        }
    } finally {
        $archive.Dispose()
    }
    Write-Host "Windows packaging smoke test passed: $Url"
} finally {
    if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force }
}
