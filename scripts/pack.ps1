# Spec 020 R4: one run writes the .NET client's package and its symbols package, at the release's version:
#   artifacts/nuget/StowDB.Client.{version}.nupkg and .snupkg
# It does not publish. Pushing to nuget.org is the maintainer's step (CONTRIBUTING.md, Releasing).
[CmdletBinding()]
param(
    [string]$Version = "2.0.0",
    [string]$OutputDir = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\nuget"
}

if (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $repoRoot $OutputDir
}

$project = Join-Path $repoRoot "src\Stow.Client\Stow.Client.csproj"

Write-Host "=========================================="
Write-Host " Packing StowDB.Client"
Write-Host " Version : $Version"
Write-Host " Output  : $OutputDir"
Write-Host "=========================================="

# ContinuousIntegrationBuild makes the build deterministic and its source paths the repository's (R3.3); the
# informational version is the release's version, as the archives' is (R3.4).
& dotnet pack $project -c $Configuration -o $OutputDir --nologo -v quiet `
    /p:Version=$Version /p:InformationalVersion=$Version /p:ContinuousIntegrationBuild=true
if ($LASTEXITCODE -ne 0) {
    throw "dotnet pack failed with exit code $LASTEXITCODE"
}

foreach ($extension in @(".nupkg", ".snupkg")) {
    $item = Get-Item (Join-Path $OutputDir "StowDB.Client.$Version$extension")
    Write-Host "Wrote $($item.Name) ($([Math]::Round($item.Length / 1KB, 1)) KB)"
}
