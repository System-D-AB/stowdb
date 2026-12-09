# Origin: Highway, scripts/install-service.ps1 (spec 002 design § 7).
# Installs and starts the StowDB service from this line, with this line's configuration (spec 002 R4.2 to R4.4).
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

$configPath = Join-Path $rootDir "config\stowdb.json"
$lineFile = Join-Path $rootDir "LINE"
$line = if (Test-Path $lineFile) { (Get-Content $lineFile -Raw).Trim() } else { "(unversioned)" }

# R4.3: one StowDB service, re-pointed per line. If the service already runs another line's binaries, stop it and
# remove it first, saying which line it replaces; that line's data and configuration stay untouched for the way back.
$serviceName = "StowDB"
$passed = @($PassthroughArgs | Where-Object { $_ })
$nameAt = [Array]::IndexOf([string[]]$passed, "--service-name")
if ($nameAt -ge 0 -and $nameAt + 1 -lt $passed.Count) { $serviceName = $passed[$nameAt + 1] }

$existing = Get-CimInstance Win32_Service -Filter "Name='$serviceName'" -ErrorAction SilentlyContinue
if ($existing) {
    $existingExe = ($existing.PathName -replace '^"([^"]+)".*$', '$1') -replace '^(\S+).*$', '$1'
    $existingRoot = Split-Path -Parent (Split-Path -Parent $existingExe)
    if ($existingRoot -ieq $rootDir) {
        Write-Host "Service '$serviceName' already runs this line ($rootDir); reinstalling it."
    } else {
        Write-Host "Service '$serviceName' runs another line: $existingRoot"
        Write-Host "Replacing it with line $line ($rootDir). To go back later, run that line's scripts\install-service.ps1."
    }
    if ($existing.State -ne 'Stopped') {
        Write-Host "Stopping '$serviceName'..."
        Stop-Service -Name $serviceName -Force -ErrorAction Stop
    }
    & $exePath --uninstall --service-name $serviceName | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Could not remove the existing '$serviceName' service (exit $LASTEXITCODE)."
        exit 1
    }
}

# R4.4: a port still held now belongs to a server started by hand, or to another program. Refuse, naming it.
# The ports are read from the lines `--validate` prints: "  api.port : 5000", "  explorer.port : 5001".
$cfgArgs = @("--validate")
if ($PassthroughArgs -contains "--config") {
    $configAt = [Array]::IndexOf([string[]]$passed, "--config")
    if ($configAt -ge 0 -and $configAt + 1 -lt $passed.Count) { $cfgArgs += @("--config", $passed[$configAt + 1]) }
} elseif (Test-Path $configPath) {
    $cfgArgs += @("--config", $configPath)
}
$effective = & $exePath @cfgArgs 2>&1
if ($LASTEXITCODE -ne 0) {
    $effective | ForEach-Object { Write-Host $_ }
    Write-Error "The configuration is not valid (exit $LASTEXITCODE); the service was not installed."
    exit 1
}
$ports = @($effective | Select-String '^\s+api\.port\s+:\s+(\d+)' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value })
if ($effective | Select-String '^\s+explorer\.enabled\s+:\s+True') {
    $ports += @($effective | Select-String '^\s+explorer\.port\s+:\s+(\d+)' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value })
}
foreach ($port in $ports) {
    $holder = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($holder) {
        $proc = Get-Process -Id $holder.OwningProcess -ErrorAction SilentlyContinue
        Write-Error "Port $port is already in use by '$($proc.ProcessName)' (pid $($holder.OwningProcess)). Stop it, then run this script again."
        exit 1
    }
}

$allArgs = @("--install", "--start")
if ($PassthroughArgs -notcontains "--config" -and (Test-Path $configPath)) {
    $allArgs += @("--config", $configPath)
}

if ($PassthroughArgs) {
    $allArgs += $PassthroughArgs
}

& $exePath @allArgs
$exitCode = $LASTEXITCODE

if ($exitCode -ne 0) {
    Write-Warning "Service installation exited with code $exitCode."
} else {
    Write-Host "Service '$serviceName' now runs StowDB line $line from $rootDir."
    Write-Host "The first admin token is in config\admin.token (written once, on the first start)."
}
exit $exitCode
