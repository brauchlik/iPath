#Requires -Version 7
<#
.SYNOPSIS
  One artefact for every host: builds the UI, publishes the API with the UI in wwwroot, into artifacts/publish.
  No secrets. Run from anywhere; needs the .NET SDK and Node 22+.

.PARAMETER Output
  The publish folder (default artifacts/publish under the repository; it is deleted first).

.PARAMETER Container
  Also builds the container image: 'daemon' (into the local Docker/Podman daemon), 'tar' (artifacts/ipath-api.tar.gz,
  for docker load / podman load) or 'registry:<registry>' (pushes). Needs -Tag.

.PARAMETER Tag
  The image tag (for example the date or the commit), never only 'latest', so a rollback has something to go back to.
#>
param(
  [string]$Output,
  [ValidateScript({ $_ -in @('', 'daemon', 'tar') -or $_ -like 'registry:*' })][string]$Container = '',
  [string]$Tag = ''
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Output) { $Output = Join-Path $repo 'artifacts/publish' }
$ui = Join-Path $repo 'ui'
$api = Join-Path $repo 'src/iPath.Api/iPath.Api.csproj'

Push-Location $ui
try {
  npm ci
  if ($LASTEXITCODE) { throw 'npm ci failed' }
  npm run build
  if ($LASTEXITCODE) { throw 'npm run build failed' }
} finally { Pop-Location }

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
dotnet publish $api -c Release -o $Output --no-self-contained
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Write-Host "Published to $Output"

if ($Container) {
  if (-not $Tag) { throw 'A container build needs -Tag.' }
  $publishArgs = @('publish', $api, '-c', 'Release', '/t:PublishContainer', "-p:ContainerImageTags=$Tag")
  # VERSION2: the build the About page and GET /api/version show: the short commit (when this is a git checkout) and the UTC time.
  $commit = (git -C $repo rev-parse --short HEAD 2>$null)
  if ($LASTEXITCODE -eq 0 -and $commit) { $publishArgs += "-p:IPathCommit=$commit" }
  $publishArgs += "-p:IPathBuiltOn=$([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'))"
  if ($Container -eq 'tar') {
    $archive = Join-Path $repo 'artifacts/ipath-api.tar.gz'
    $publishArgs += "-p:ContainerArchiveOutputPath=$archive"
  } elseif ($Container -like 'registry:*') {
    $publishArgs += "-p:ContainerRegistry=$($Container.Substring(9))"
  }
  dotnet @publishArgs
  if ($LASTEXITCODE) { throw 'container build failed' }
}
