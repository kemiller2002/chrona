# Runs this project's pinned Praxis CLI (DF-ROS-2026-A049, DF-ROS-2026-A050), on
# Windows. The self-contained native release for the pinned version is
# installed side by side under $env:ECHELON_HOME (default ~\.echelon) on
# first use, without changing which version your global commands run.
$ErrorActionPreference = "Stop"

$projectRoot = $PSScriptRoot
$homeDir = if ($env:ECHELON_HOME) { $env:ECHELON_HOME } else { Join-Path $HOME ".echelon" }

function Read-PinnedVersion([string]$path, [string]$property) {
    if (-not (Test-Path $path)) { return $null }
    $value = (Get-Content -Raw $path | ConvertFrom-Json).$property
    if ($value -is [string] -and $value.Trim().Length -gt 0) { return $value.Trim() }
    return $null
}

$version = Read-PinnedVersion (Join-Path $projectRoot ".echelon\ros.json") "installedVersion"
if (-not $version) { $version = Read-PinnedVersion (Join-Path $projectRoot "ros.json") "rosVersion" }
if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+$') {
    [Console]::Error.WriteLine("praxis: no usable pinned version in .echelon\ros.json (installedVersion) or ros.json (rosVersion).")
    exit 1
}

function Invoke-Download([string]$uri, [string]$outFile) {
    # Retries any failure with exponential backoff, then fails clearly.
    # PRAXIS_DOWNLOAD_ATTEMPTS (default 5) and PRAXIS_DOWNLOAD_RETRY_DELAY
    # (whole seconds, default 2) tune it; checksum verification is unaffected.
    $attempts = 0
    if (-not [int]::TryParse($env:PRAXIS_DOWNLOAD_ATTEMPTS, [ref]$attempts) -or $attempts -lt 1) { $attempts = 5 }
    $delay = 0
    if (-not [int]::TryParse($env:PRAXIS_DOWNLOAD_RETRY_DELAY, [ref]$delay) -or $delay -lt 0) { $delay = 2 }
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $outFile
            return
        }
        catch {
            if ($attempt -ge $attempts) {
                throw "Could not download $uri after $attempt attempt(s): $($_.Exception.Message)"
            }
            [Console]::Error.WriteLine("Download attempt $attempt of $attempts failed for $uri; retrying in ${delay}s.")
            Start-Sleep -Seconds $delay
            $delay = $delay * 2
        }
    }
}

$praxis = Join-Path $homeDir "tools\praxis\$version\praxis.cmd"
if (-not (Test-Path $praxis)) {
    $installerUrl = if ($env:PRAXIS_INSTALLER_URL) { $env:PRAXIS_INSTALLER_URL } else { "https://raw.githubusercontent.com/kemiller2002/praxis/main/scripts/install-native.ps1" }
    $installer = Join-Path ([IO.Path]::GetTempPath()) ("praxis-install-" + [Guid]::NewGuid().ToString("N") + ".ps1")
    try {
        Invoke-Download $installerUrl $installer
        & $installer -Version $version -InstallBase $homeDir -NoActivate | Out-Host
    }
    finally {
        Remove-Item -Force -ErrorAction SilentlyContinue $installer
    }
}

& $praxis @args
exit $LASTEXITCODE
