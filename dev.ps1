#Requires -Version 7
<#
.SYNOPSIS
  Starts the whole iPath development stack: installs the UI packages when package-lock.json changed, builds the Api,
  starts Mailpit, the Api (Development, Sqlite) with seed-dev, and the Vite dev server. Ctrl+C stops what this script started.

.DESCRIPTION
  Before anything starts it checks that the Api and UI ports are free (it never kills a running stack: stop that one with
  Ctrl+C in its window), then compares a hash of ui/package-lock.json with ui/node_modules/.ipath-lock-hash and runs
  'npm ci' when the stamp is missing or different, or node_modules is damaged. At the end it prints a summary.

.PARAMETER Fresh
  Deletes the development database first (ui/.dev/ipath-dev.db), so seed-dev starts from an empty database.

.PARAMETER Demo
  Runs seed-demo after seed-dev (needs a build that has the command). Generated demo passwords are printed once on this
  console by the command itself; they are not written anywhere.

.PARAMETER DryRun
  Prints what the script would do (port check, package decision, seeds) and starts, installs and deletes nothing.

.PARAMETER ApiPort / UiPort / MailpitSmtpPort / MailpitHttpPort
  Move the stack off the defaults 5080 / 5173 / 1025 / 8025 (a second checkout, tests). A Mailpit on other ports gets its
  own container name.

.PARAMETER ExitAfterSummary
  Stops everything again right after the summary (a smoke test of the start-up).

.EXAMPLE
  ./dev.ps1
  ./dev.ps1 -Fresh -Demo
  ./dev.ps1 -DryRun
#>
param(
  [switch]$Fresh,
  [switch]$Demo,
  [switch]$DryRun,
  [switch]$ExitAfterSummary,
  [int]$ApiPort = 5080,
  [int]$UiPort = 5173,
  [int]$MailpitSmtpPort = 1025,
  [int]$MailpitHttpPort = 8025
)

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$api = Join-Path $repo 'src/iPath.Api'
$ui = Join-Path $repo 'ui'
$dataDir = Join-Path $ui '.dev'
$db = Join-Path $dataDir 'ipath-dev.db'
$lockFile = Join-Path $ui 'package-lock.json'
$stampFile = Join-Path $ui 'node_modules/.ipath-lock-hash'
$appUrl = "http://localhost:$UiPort/"
$apiUrl = "http://localhost:$ApiPort"
# 127.0.0.1, not localhost: Podman's IPv6 port forward accepts the connection but never answers.
$mailpitUrl = "http://127.0.0.1:$MailpitHttpPort"
$mailpitName = $MailpitHttpPort -eq 8025 ? 'ipath-mailpit' : "ipath-mailpit-$MailpitHttpPort"
$mailpitImage = 'docker.io/axllent/mailpit:v1.32.0'

function Test-Url([string]$url) {
  try { $null = Invoke-WebRequest -Uri $url -TimeoutSec 2 -SkipHttpErrorCheck; return $true } catch { return $false }
}

function Wait-Url([string]$url, [int]$seconds, [System.Diagnostics.Process]$process, [string]$what) {
  $deadline = (Get-Date).AddSeconds($seconds)
  while (-not (Test-Url $url)) {
    if ($process -and $process.HasExited) { throw "$what stopped (exit code $($process.ExitCode))." }
    if ((Get-Date) -gt $deadline) { throw "$what did not answer at $url within $seconds s." }
    Start-Sleep -Milliseconds 500
  }
}

function Stop-Tree([System.Diagnostics.Process]$process) {
  if ($process -and -not $process.HasExited) {
    & taskkill.exe /PID $process.Id /T /F *> $null
  }
}

function Test-Command([string]$name) {
  [bool](Get-ChildItem -Path $api -Recurse -Filter '*.cs' -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch "Name = `"$name`"" -List)
}

function Get-PackageAction {
  if (-not (Test-Path $lockFile)) { throw "$lockFile is missing." }
  $hash = (Get-FileHash $lockFile -Algorithm SHA256).Hash
  $modules = Join-Path $ui 'node_modules'
  if (-not (Test-Path $modules)) { return @{ Install = $true; Reason = 'node_modules is missing'; Hash = $hash } }
  if (-not (Test-Path $stampFile)) { return @{ Install = $true; Reason = 'no lock stamp (first run with this script)'; Hash = $hash } }
  if ((Get-Content -Raw $stampFile).Trim() -ne $hash) { return @{ Install = $true; Reason = 'package-lock.json changed'; Hash = $hash } }
  if (-not (Test-Path (Join-Path $modules '.bin/vite')) -and -not (Test-Path (Join-Path $modules '.bin/vite.cmd'))) {
    return @{ Install = $true; Reason = 'node_modules is damaged (vite is missing)'; Hash = $hash }
  }
  @{ Install = $false; Reason = 'package-lock.json unchanged'; Hash = $hash }
}

foreach ($tool in 'dotnet', 'npm', 'podman') {
  if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not on the PATH." }
}

# Before npm ci or any build: nothing of this stack may run yet (a running Vite or Api locks files).
foreach ($port in $ApiPort, $UiPort) {
  if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port $port is in use: stop the running stack first (Ctrl+C in its window)."
  }
}

if ($Demo -and -not (Test-Command 'seed-demo')) { throw 'seed-demo is not available in this build.' }

$npm = (Get-Command 'npm.cmd' -ErrorAction SilentlyContinue)?.Source ?? (Get-Command 'npm').Source
$packages = Get-PackageAction
$packagesReinstalled = $false
$seeds = @('seed-dev') + ($Demo ? @('seed-demo') : @())

if ($DryRun) {
  Write-Host 'Dry run: nothing is started, installed or deleted.'
  Write-Host "Ports $ApiPort and $UiPort are free."
  Write-Host ($packages.Install ? "Would run 'npm ci' in ui/ ($($packages.Reason))." : "Packages up to date ($($packages.Reason)); no npm ci.")
  Write-Host "Would start Mailpit on $MailpitHttpPort (or use the one that runs), build the Api, run: $($seeds -join ', ')."
  if ($Fresh) { Write-Host "Would delete $db first (-Fresh)." }
  Write-Host "Would serve the app at $appUrl and the Api at $apiUrl."
  return
}

if ($packages.Install) {
  Write-Host "Installing the UI packages: npm ci ($($packages.Reason))..."
  Remove-Item -Force -ErrorAction SilentlyContinue $stampFile
  Push-Location $ui
  try { & $npm ci } finally { Pop-Location }
  if ($LASTEXITCODE -ne 0) { throw "npm ci failed (exit code $LASTEXITCODE); nothing was started." }
  Set-Content -Path $stampFile -Value $packages.Hash -NoNewline
  $packagesReinstalled = $true
}

# The ICD-O value sets are licensed files kept outside the repository: IPATH_VALUESETS_DIR names the folder with ValueSet/*.json and CodeSystem/*.json.
$valueSetsDir = $env:IPATH_VALUESETS_DIR
$repoValueSets = Join-Path $repo 'valuesets'
if ([string]::IsNullOrWhiteSpace($valueSetsDir) -and (Test-Path -LiteralPath $repoValueSets -PathType Container)) { $valueSetsDir = $repoValueSets }
$valueSetFiles = @()
$valueSetWarning = $null
if ([string]::IsNullOrWhiteSpace($valueSetsDir)) {
  $valueSetWarning = 'IPATH_VALUESETS_DIR is not set and there is no valuesets/ folder in the repository folder: the body site and morphology lists will not be available.'
} else {
  $valueSetFiles = @(Get-ChildItem -Path (Join-Path $valueSetsDir 'ValueSet') -Filter '*.json' -File -ErrorAction SilentlyContinue)
  if ($valueSetFiles.Count -eq 0) {
    $valueSetWarning = "The value-set folder ($valueSetsDir) has no ValueSet/*.json files: the body site and morphology lists will not be available."
  }
}
if ($valueSetWarning) { Write-Warning $valueSetWarning }
# The old images are served read-only from the legacy share: IPATH_LEGACY_IMAGES_DIR names the folder. Unset: the feature is off and placeholders show as before.
$legacyImagesDir = $env:IPATH_LEGACY_IMAGES_DIR
$legacyImagesWarning = $null
if (-not [string]::IsNullOrWhiteSpace($legacyImagesDir) -and -not (Test-Path -LiteralPath $legacyImagesDir -PathType Container)) {
  $legacyImagesWarning = 'IPATH_LEGACY_IMAGES_DIR is set but the folder does not exist or cannot be reached: the old images will show as placeholders.'
  Write-Warning $legacyImagesWarning
}
# Only for the processes started here; restored at the end so the calling shell is left as it was.
$envVars = @{
  ASPNETCORE_ENVIRONMENT    = 'Development'
  DOTNET_ENVIRONMENT        = 'Development'
  ASPNETCORE_URLS           = $apiUrl
  App__PublicBaseUrl        = $appUrl
  Database__Provider        = 'Sqlite'
  ConnectionStrings__Sqlite = "Data Source=$db"
  Mail__Host                = '127.0.0.1'
  Mail__Port                = "$MailpitSmtpPort"
  IPATH_UI_PORT             = "$UiPort"
  IPATH_API_URL             = $apiUrl
}
if (-not [string]::IsNullOrWhiteSpace($valueSetsDir)) { $envVars['ValueSets__Folder'] = $valueSetsDir }
if (-not [string]::IsNullOrWhiteSpace($legacyImagesDir)) { $envVars['Files__LegacyImages__Folder'] = $legacyImagesDir }
$savedEnv = @{}
foreach ($name in $envVars.Keys) {
  $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
  [Environment]::SetEnvironmentVariable($name, $envVars[$name])
}

$startedMailpit = $false
$apiProcess = $null
$viteProcess = $null
try {
  if (Test-Url "$mailpitUrl/api/v1/info") {
    Write-Host "Mailpit is already running at $mailpitUrl; using it."
  } else {
    Write-Host 'Starting Mailpit (Podman)...'
    & podman rm -f $mailpitName *> $null
    # Loopback only: Mailpit shows every confirm link to whoever can reach it.
    & podman run -d --rm --name $mailpitName -p "127.0.0.1:${MailpitSmtpPort}:1025" -p "127.0.0.1:${MailpitHttpPort}:8025" $mailpitImage | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'podman run failed for Mailpit.' }
    $startedMailpit = $true
    Wait-Url "$mailpitUrl/api/v1/info" 30 $null 'Mailpit'
  }

  New-Item -ItemType Directory -Force $dataDir | Out-Null
  if ($Fresh) {
    Remove-Item -Force -ErrorAction SilentlyContinue $db, "$db-wal", "$db-shm"
    Write-Host 'Fresh start: the development database was deleted.'
  }

  Write-Host 'Building the Api...'
  Push-Location $api
  try {
    & dotnet build --nologo -v q -clp:ErrorsOnly
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
    Write-Host 'Running seed-dev (idempotent)...'
    & dotnet run --no-build --no-launch-profile -- seed-dev
    if ($LASTEXITCODE -ne 0) { throw 'seed-dev failed (see above).' }
    if ($Demo) {
      Write-Host 'Running seed-demo (the generated demo passwords are printed once, below)...'
      & dotnet run --no-build --no-launch-profile -- seed-demo
      if ($LASTEXITCODE -ne 0) { throw 'seed-demo failed (see above).' }
    }
  } finally {
    Pop-Location
  }

  Write-Host "Starting the Api on $apiUrl ..."
  $apiProcess = Start-Process -FilePath 'dotnet' -ArgumentList 'run', '--no-build', '--no-launch-profile' `
    -WorkingDirectory $api -NoNewWindow -PassThru
  Wait-Url "$apiUrl/health" 120 $apiProcess 'The Api'

  Write-Host "Starting Vite on $appUrl ..."
  $viteProcess = Start-Process -FilePath $npm -ArgumentList 'run', 'dev' -WorkingDirectory $ui -NoNewWindow -PassThru
  Wait-Url $appUrl 60 $viteProcess 'Vite'

  Write-Host ''
  Write-Host "  App:      $appUrl"
  Write-Host "  Mailpit:  $mailpitUrl  (the confirm mails arrive here)"
  Write-Host "  Api:      $apiUrl  (OpenAPI: $apiUrl/openapi/v1.json)"
  Write-Host '  Admin:    the seeded admin''s email, user name and password are Seed:Admin:* in'
  Write-Host '            src/iPath.Api/appsettings.Development.json (or your user secrets, if you set them).'
  Write-Host "  Database: $db"
  if ($valueSetWarning) {
    Write-Host "  ICD-O:    WARNING: $valueSetWarning"
    Write-Host '            Set IPATH_VALUESETS_DIR to the folder with ValueSet/*.json and CodeSystem/*.json, then start again.'
  } else {
    Write-Host "  ICD-O:    $($valueSetFiles.Count) ValueSet files from IPATH_VALUESETS_DIR: $(($valueSetFiles.BaseName | Sort-Object) -join ', ')"
    Write-Host '            (the Api log line "ICD-O value sets loaded" says which of them it accepted)'
  }
  if ($legacyImagesWarning) {
    Write-Host "  Images:   WARNING: $legacyImagesWarning"
  } elseif (-not [string]::IsNullOrWhiteSpace($legacyImagesDir)) {
    Write-Host '  Images:   old images are served read-only from IPATH_LEGACY_IMAGES_DIR (run check-legacy-images to match them)'
  } else {
    Write-Host '  Images:   IPATH_LEGACY_IMAGES_DIR is not set: old images show as placeholders'
  }
  Write-Host "  Seeds:    $($seeds -join ', ')"
  Write-Host ('  Packages: ' + ($packagesReinstalled ? "reinstalled ($($packages.Reason))" : 'unchanged, no npm ci'))
  Write-Host ''
  Write-Host 'Press Ctrl+C to stop.'

  if ($ExitAfterSummary) { return }

  while (-not $apiProcess.HasExited -and -not $viteProcess.HasExited) {
    Start-Sleep -Seconds 1
  }
  if ($apiProcess.HasExited) { Write-Warning "The Api stopped (exit code $($apiProcess.ExitCode))." }
  if ($viteProcess.HasExited) { Write-Warning "Vite stopped (exit code $($viteProcess.ExitCode))." }
} finally {
  Write-Host 'Stopping...'
  Stop-Tree $viteProcess
  Stop-Tree $apiProcess
  if ($startedMailpit) { & podman rm -f $mailpitName *> $null }
  foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) }
  Write-Host 'Stopped.'
}
