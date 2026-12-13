# Origin: Highway, scripts/package.ps1 (spec 002 design § 7 and its addendum).
# One run writes the two archives of a release (spec 002 R10.1 as amended):
#   stowdb-server-{version}-{rid}   server/{line}/ : bin, config, backups, data, logs, scripts, LINE, README, licences
#   stowdb-tools-{version}-{rid}    bin, README, licences
# .zip for Windows, .tar.gz otherwise.
[CmdletBinding()]
param(
    [string]$Version = "2.0.0",
    [string]$Rid = "win-x64",
    [string]$OutputDir = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\dist"
}

if (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $repoRoot $OutputDir
}

# The archive format follows the target: Windows gets .zip, everything else .tar.gz, the format each platform's
# operators expect.
$winTarget = $Rid -like 'win*'
$extension = if ($winTarget) { ".zip" } else { ".tar.gz" }

# The line is the major version: the data format never changes within a major, so every 2.x upgrades in place in
# server/2/, and only a new major gets a new directory with new data (R2.2).
$line = ($Version -split '[.-]')[0]

$serverName = "stowdb-server-$Version-$Rid"
$toolsName = "stowdb-tools-$Version-$Rid"
$stageRoot = Join-Path $repoRoot "artifacts\temp-stowdb-$Version-$Rid"
$serverStage = Join-Path $stageRoot "server"
$toolsStage = Join-Path $stageRoot "tools"
$serverArchive = Join-Path $OutputDir ($serverName + $extension)
$toolsArchive = Join-Path $OutputDir ($toolsName + $extension)

Write-Host "=========================================="
Write-Host " Packaging StowDB"
Write-Host " Version : $Version"
Write-Host " RID     : $Rid"
Write-Host " Server  : $serverArchive   (server/$line/)"
Write-Host " Tools   : $toolsArchive"
Write-Host "=========================================="

if (Test-Path $stageRoot) {
    Remove-Item -Path $stageRoot -Recurse -Force
}
New-Item -Path $serverStage, $toolsStage -ItemType Directory -Force | Out-Null

if (-not (Test-Path $OutputDir)) {
    New-Item -Path $OutputDir -ItemType Directory -Force | Out-Null
}

function Publish-Project([string]$project, [string]$target) {
    Write-Host "Publishing self-contained $project..."
    $projectPath = Join-Path $repoRoot "src\$project\$project.csproj"
    & dotnet publish $projectPath -c $Configuration -r $Rid --self-contained /p:Version=$Version /p:InformationalVersion=$Version -o $target --nologo -v quiet
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish of $project failed with exit code $LASTEXITCODE"
    }
}

function Copy-Guide([string]$template, [string]$target) {
    $source = Join-Path $repoRoot "engineering\distribution\$template"
    if (-not (Test-Path $source)) {
        throw "Guide template not found: $source"
    }
    $content = (Get-Content -Path $source -Raw) -replace '\{version\}', $Version -replace '\{line\}', $line
    [System.IO.File]::WriteAllText($target, $content, (New-Object System.Text.UTF8Encoding($false)))
}

function Copy-Licences([string]$target) {
    foreach ($file in @("LICENSE", "THIRD-PARTY-NOTICES.md")) {
        $source = Join-Path $repoRoot $file
        if (-not (Test-Path $source)) {
            throw "Required file not found: $source"
        }
        Copy-Item -Path $source -Destination (Join-Path $target $file) -Force
    }
}

# ---- the server archive: server/{line}/ --------------------------------------------------------------------------
$lineDir = Join-Path $serverStage "server\$line"
$binDir = Join-Path $lineDir "bin"
$configDir = Join-Path $lineDir "config"
$scriptsDir = Join-Path $lineDir "scripts"
New-Item -Path $lineDir, $configDir, $scriptsDir, (Join-Path $lineDir "backups"), (Join-Path $lineDir "data"), (Join-Path $lineDir "logs") -ItemType Directory -Force | Out-Null
Set-Content -Path (Join-Path $lineDir "LINE") -Value $line -NoNewline -Encoding ascii   # read by the service scripts

Publish-Project "Stow.Server.Host" $binDir

$srcConfig = Join-Path $repoRoot "config\stowdb.json"
if (-not (Test-Path $srcConfig)) {
    throw "Required configuration file not found: $srcConfig"
}
Copy-Item -Path $srcConfig -Destination (Join-Path $configDir "stowdb.json") -Force

# The operator's scripts for the target platform only (R10.3).
$scriptsToCopy = if ($winTarget) {
    @("run.bat", "run.ps1", "install-service.bat", "install-service.ps1", "uninstall-service.ps1")
} else {
    @("run.sh", "install-service.sh", "uninstall-service.sh", "stowdb.service")
}
foreach ($s in $scriptsToCopy) {
    $srcScript = Join-Path $repoRoot "scripts\$s"
    if (-not (Test-Path $srcScript)) {
        throw "Required script not found: $srcScript"
    }
    $target = Join-Path $scriptsDir $s
    if (-not $winTarget) {
        # A Windows checkout may hold these with CRLF; bash and systemd need LF.
        $text = [System.IO.File]::ReadAllText($srcScript) -replace "`r`n", "`n"
        [System.IO.File]::WriteAllText($target, $text, (New-Object System.Text.UTF8Encoding($false)))
    } else {
        Copy-Item -Path $srcScript -Destination $target -Force
    }
}

Copy-Guide "server-README.md" (Join-Path $lineDir "README.md")
Copy-Licences $lineDir

# ---- the tools archive: bin, README, licences ----------------------------------------------------------------------
Publish-Project "Stow.Tools" (Join-Path $toolsStage "bin")
Copy-Guide "tools-README.md" (Join-Path $toolsStage "README.md")
Copy-Licences $toolsStage

# ---- the archives ----------------------------------------------------------------------------------------------------
function Write-Archive([string]$stageDir, [string]$archivePath) {
    if (Test-Path $archivePath) {
        Remove-Item -Path $archivePath -Force
    }

    Write-Host "Compressing $archivePath..."

    if ($winTarget) {
        Add-Type -AssemblyName System.IO.Compression          # ZipArchive, ZipArchiveMode
        Add-Type -AssemblyName System.IO.Compression.FileSystem   # ZipFile, ZipFileExtensions

        # Entries are written one at a time with forward-slash names on purpose. Under Windows PowerShell 5.1,
        # ZipFile::CreateFromDirectory names entries with backslashes, which the ZIP specification forbids
        # (APPNOTE 4.4.17). Windows opens such an archive, but `unzip` on Linux warns and macOS can produce files
        # literally named "bin\stowdbs.exe". A release archive has to unpack anywhere.
        $zip = [System.IO.Compression.ZipFile]::Open($archivePath, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            $stageFull = (Resolve-Path $stageDir).Path.TrimEnd('\')
            foreach ($file in Get-ChildItem -Path $stageDir -Recurse -File) {
                $entryName = $file.FullName.Substring($stageFull.Length + 1).Replace('\', '/')
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $zip, $file.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }

            # An empty directory needs an explicit entry with a trailing slash: writing files alone would drop
            # backups/, data/ and logs/, which the layout promises.
            foreach ($dir in Get-ChildItem -Path $stageDir -Recurse -Directory) {
                if (-not (Get-ChildItem -Path $dir.FullName -Recurse -File)) {
                    $dirEntry = $dir.FullName.Substring($stageFull.Length + 1).Replace('\', '/') + '/'
                    $zip.CreateEntry($dirEntry) | Out-Null
                }
            }
        }
        finally {
            $zip.Dispose()
        }
    }
    else {
        # A gzip-compressed tar. `tar` on Windows 10 and later is bsdtar and writes POSIX entries with forward
        # slashes. It cannot stamp the Unix execute bit, so run.sh and install-service.sh chmod +x the binary on
        # first use and the scripts are run as `bash <script>`.
        # On Windows, call its own bsdtar by path: a Git or MSYS tar earlier on PATH reads "C:" as a remote host.
        $windowsTar = if ($env:SystemRoot) { Join-Path $env:SystemRoot 'System32\tar.exe' } else { $null }
        $tarExe = if ($windowsTar -and (Test-Path $windowsTar)) { $windowsTar } else { 'tar' }
        & $tarExe -czf $archivePath -C $stageDir .
        if ($LASTEXITCODE -ne 0) {
            throw "tar failed with exit code $LASTEXITCODE"
        }
    }

    $item = Get-Item $archivePath
    Write-Host "Wrote $($item.Name) ($([Math]::Round($item.Length / 1MB, 2)) MB)"
}

Write-Archive $serverStage $serverArchive
Write-Archive $toolsStage $toolsArchive

Remove-Item -Path $stageRoot -Recurse -Force
