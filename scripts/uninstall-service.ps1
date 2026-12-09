# Origin: Highway, scripts/uninstall-service.ps1 (spec 002 design § 7).
# Stops and removes the StowDB service. Data, configuration and logs are left as they are (spec 002 R4.5).
[CmdletBinding()]
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$PassthroughArgs
)

$ErrorActionPreference = 'Stop'

function Test-IsAdmin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdmin)) {
    Write-Host "Requesting Administrator elevation..."
    $scriptPath = $MyInvocation.MyCommand.Path
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$scriptPath`"")
    if ($PassthroughArgs) {
        $argList += $PassthroughArgs
    }
    Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs
    exit 0
}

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

$allArgs = @("--uninstall")
if ($PassthroughArgs) {
    $allArgs += $PassthroughArgs
}

& $exePath @allArgs
$exitCode = $LASTEXITCODE
exit $exitCode
