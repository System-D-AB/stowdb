# Origin: Highway, scripts/run.ps1 (spec 002 design § 7).
# Runs the StowDB server in the foreground, with this line's configuration unless --config is given.
[CmdletBinding()]
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$PassthroughArgs
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir

$exePath = Join-Path $rootDir "bin\stowdbs.exe"
if (-not (Test-Path $exePath)) {
    $devExe = Join-Path $rootDir "src\Stow.Server.Host\bin\Release\net10.0\win-x64\publish\stowdbs.exe"
    if (Test-Path $devExe) {
        $exePath = $devExe
    } else {
        $devDebugExe = Join-Path $rootDir "src\Stow.Server.Host\bin\Debug\net10.0\stowdbs.exe"
        if (Test-Path $devDebugExe) {
            $exePath = $devDebugExe
        }
    }
}

if (-not (Test-Path $exePath)) {
    Write-Error "Could not find the stowdbs executable at '$exePath'."
    exit 1
}

$configPath = Join-Path $rootDir "config\stowdb.json"

$allArgs = @()
if ($PassthroughArgs -notcontains "--config") {
    if (Test-Path $configPath) {
        $allArgs += @("--config", $configPath)
    }
}

if ($PassthroughArgs) {
    $allArgs += $PassthroughArgs
}

& $exePath @allArgs
exit $LASTEXITCODE
