<#
.SYNOPSIS
    Builds a portable Windows release of Backseat into dist/Backseat-win-x64/ and zips it.
.DESCRIPTION
    Runs the .NET verification gate unless -SkipVerify, publishes Backseat.App and
    Backseat.MemCli for win-x64, bundles docs/config/profiles, verifies required
    artifacts, and creates dist/Backseat-<version>-win-x64.zip.

    Tradeoff: the default -SelfContained is true (larger zip, no .NET runtime
    prerequisite on the target PC). Pass -SelfContained:$false for a smaller
    framework-dependent build that requires the .NET 10 Desktop Runtime.
#>
[CmdletBinding()]
param(
    [switch]$SkipVerify,
    # Bool/switch-like value, default $true. Typed as object so that
    # -SelfContained:$false works both for direct script calls (Boolean) and
    # when launched through "powershell.exe -File" (which passes a string).
    [object]$SelfContained = $true,
    [string]$Configuration = "Release",
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

if ($SelfContained -is [System.Management.Automation.SwitchParameter]) {
    $SelfContained = [bool]$SelfContained
} elseif ($SelfContained -is [bool]) {
    # Already a Boolean.
} elseif ($SelfContained -is [string]) {
    $selfContainedText = $SelfContained.Trim().TrimStart('$')
    if ($selfContainedText -ieq "true" -or $selfContainedText -eq "1") {
        $SelfContained = $true
    } elseif ($selfContainedText -ieq "false" -or $selfContainedText -eq "0") {
        $SelfContained = $false
    } else {
        throw "SelfContained must be true or false, got '$SelfContained'."
    }
} elseif ($null -eq $SelfContained) {
    throw "SelfContained must be true or false."
} else {
    throw "SelfContained must be true or false, got '$SelfContained'."
}

function Get-ProjectVersion {
    param([string]$ProjectPath)

    if (-not (Test-Path -LiteralPath $ProjectPath)) {
        return ""
    }

    try {
        [xml]$document = Get-Content -LiteralPath $ProjectPath -Raw
        $node = $document.SelectSingleNode("//Version")
        if ($null -ne $node) {
            return $node.InnerText.Trim()
        }
    } catch {
        return ""
    }

    return ""
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

$validConfigurations = @("Debug", "Release")
$matchedConfiguration = $null
foreach ($candidate in $validConfigurations) {
    if ([string]::Equals($Configuration, $candidate, [System.StringComparison]::OrdinalIgnoreCase)) {
        $matchedConfiguration = $candidate
        break
    }
}
if ($null -eq $matchedConfiguration) {
    throw "Configuration must be Debug or Release, got '$Configuration'."
}
$Configuration = $matchedConfiguration

$resolvedVersion = ""
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $resolvedVersion = $Version.Trim()
} else {
    $resolvedVersion = Get-ProjectVersion (Join-Path $RepoRoot "dotnet\Directory.Build.props")
    if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
        $resolvedVersion = Get-ProjectVersion (Join-Path $RepoRoot "dotnet\src\Backseat.App\Backseat.App.csproj")
    }
    if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
        $resolvedVersion = "1.0.0"
    }
}
if ($resolvedVersion -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]*$') {
    throw "Invalid version '$resolvedVersion'. Version must match ^[0-9A-Za-z][0-9A-Za-z._-]*$."
}
$Version = $resolvedVersion

$DistRoot = Join-Path $RepoRoot "dist"
$StageDir = Join-Path $DistRoot "Backseat-win-x64"
$ZipPath = Join-Path $DistRoot ("Backseat-" + $Version + "-win-x64.zip")
$MemTempDir = Join-Path $DistRoot ".memcli-publish"

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

if (-not $SkipVerify) {
    Write-Host "--> Running verify-dotnet.ps1 ($Configuration)" -ForegroundColor Yellow
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RepoRoot "scripts\verify-dotnet.ps1") -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if (-not (Test-Path -LiteralPath $DistRoot)) {
    New-Item -ItemType Directory -Path $DistRoot -Force | Out-Null
}
if (Test-Path -LiteralPath $StageDir) {
    Remove-Item -LiteralPath $StageDir -Recurse -Force
}
if (Test-Path -LiteralPath $MemTempDir) {
    Remove-Item -LiteralPath $MemTempDir -Recurse -Force
}
if (Test-Path -LiteralPath $ZipPath) {
    Remove-Item -LiteralPath $ZipPath -Force
}
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

$selfContainedValue = if ($SelfContained) { "true" } else { "false" }
$appProject = Join-Path $RepoRoot "dotnet\src\Backseat.App\Backseat.App.csproj"
$memProject = Join-Path $RepoRoot "dotnet\src\Backseat.MemCli\Backseat.MemCli.csproj"

# Backseat.App.csproj has a CopyMemCliOutput target that reads MemCli from the
# non-RID bin\<Configuration>\net10.0 path, so populate that path before the
# RID publish. The RID-published MemCli files are copied to the stage afterward.
Write-Host "--> Building Backseat.MemCli host prerequisites ($Configuration)" -ForegroundColor Yellow
& dotnet build $memProject -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed for Backseat.MemCli with exit code $LASTEXITCODE."
}

Write-Host "--> Publishing Backseat.App ($Configuration, win-x64, self-contained=$selfContainedValue)" -ForegroundColor Yellow
& dotnet publish $appProject -c $Configuration -r win-x64 --self-contained $selfContainedValue --nologo -p:PublishSingleFile=false -o $StageDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for Backseat.App with exit code $LASTEXITCODE."
}

Write-Host "--> Publishing Backseat.MemCli ($Configuration, win-x64, self-contained=$selfContainedValue)" -ForegroundColor Yellow
$memFiles = @(
    "backseat-mem.exe",
    "backseat-mem.dll",
    "backseat-mem.deps.json",
    "backseat-mem.runtimeconfig.json"
)
try {
    & dotnet publish $memProject -c $Configuration -r win-x64 --self-contained $selfContainedValue --nologo -p:PublishSingleFile=false -o $MemTempDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for Backseat.MemCli with exit code $LASTEXITCODE."
    }

    foreach ($name in $memFiles) {
        $source = Join-Path $MemTempDir $name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
            throw "MemCli publish output is missing $name."
        }
        Copy-Item -LiteralPath $source -Destination (Join-Path $StageDir $name) -Force
    }

    $stageCore = Join-Path $StageDir "Backseat.Core.dll"
    $memCore = Join-Path $MemTempDir "Backseat.Core.dll"
    if (-not (Test-Path -LiteralPath $stageCore) -and (Test-Path -LiteralPath $memCore)) {
        Copy-Item -LiteralPath $memCore -Destination $stageCore -Force
    }
} finally {
    if (Test-Path -LiteralPath $MemTempDir) {
        Remove-Item -LiteralPath $MemTempDir -Recurse -Force
    }
}

Copy-Item -LiteralPath (Join-Path $RepoRoot "config.example.toml") -Destination (Join-Path $StageDir "config.example.toml") -Force
Copy-Item -LiteralPath (Join-Path $RepoRoot "README.md") -Destination (Join-Path $StageDir "README.md") -Force
Copy-Item -LiteralPath (Join-Path $RepoRoot "USER_MANUAL.md") -Destination (Join-Path $StageDir "USER_MANUAL.md") -Force
Copy-Item -LiteralPath (Join-Path $RepoRoot "LICENSE") -Destination (Join-Path $StageDir "LICENSE") -Force
Copy-Item -LiteralPath (Join-Path $RepoRoot "THIRD_PARTY_NOTICES.md") -Destination (Join-Path $StageDir "THIRD_PARTY_NOTICES.md") -Force

$stageProfiles = Join-Path $StageDir "profiles"
New-Item -ItemType Directory -Path $stageProfiles -Force | Out-Null
$poe2TemplatePath = Join-Path $RepoRoot "profiles\poe2.template.md"
if (-not (Test-Path -LiteralPath $poe2TemplatePath -PathType Leaf)) {
    throw "Missing starter profile template: profiles\poe2.template.md"
}
Copy-Item -LiteralPath $poe2TemplatePath -Destination (Join-Path $stageProfiles "poe2.md") -Force
Copy-Item -LiteralPath (Join-Path $RepoRoot "profiles\general.md") -Destination (Join-Path $stageProfiles "general.md") -Force

$stageIcon = Join-Path $StageDir "Assets\Backseat.ico"
if (-not (Test-Path -LiteralPath $stageIcon)) {
    New-Item -ItemType Directory -Path (Join-Path $StageDir "Assets") -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $RepoRoot "dotnet\src\Backseat.App\Assets\Backseat.ico") -Destination $stageIcon -Force
}

$requiredFiles = @(
    "Backseat.App.exe",
    "Backseat.App.dll",
    "Backseat.Core.dll",
    "backseat-mem.exe",
    "backseat-mem.dll",
    "backseat-mem.deps.json",
    "backseat-mem.runtimeconfig.json",
    "Assets/Backseat.ico",
    "config.example.toml",
    "README.md",
    "USER_MANUAL.md",
    "LICENSE",
    "THIRD_PARTY_NOTICES.md",
    "profiles/poe2.md",
    "profiles/general.md"
)
$problems = New-Object System.Collections.Generic.List[string]
foreach ($relative in $requiredFiles) {
    $fullPath = Join-Path $StageDir ($relative.Replace('/', '\'))
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        $problems.Add(("missing: {0}" -f $relative))
    } elseif ((Get-Item -LiteralPath $fullPath).Length -le 0) {
        $problems.Add(("empty: {0}" -f $relative))
    }
}
if ($problems.Count -gt 0) {
    throw ("Staged output verification failed:`n" + ($problems -join "`n"))
}

$iconBytes = [System.IO.File]::ReadAllBytes($stageIcon)
if ($iconBytes.Length -lt 4 -or $iconBytes[0] -ne 0 -or $iconBytes[1] -ne 0 -or $iconBytes[2] -ne 1 -or $iconBytes[3] -ne 0) {
    throw "Invalid ICO header in $stageIcon (expected 00 00 01 00)."
}

$stageCorePath = Join-Path $StageDir "Backseat.Core.dll"
$coreText = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($stageCorePath))
$requiredMarkers = @("name: character-memory", "name: gear-locker", "name: session-compact")
$missingMarkers = New-Object System.Collections.Generic.List[string]
foreach ($marker in $requiredMarkers) {
    if ($coreText.IndexOf($marker, [System.StringComparison]::Ordinal) -lt 0) {
        $missingMarkers.Add($marker)
    }
}
if ($missingMarkers.Count -gt 0) {
    throw ("Embedded skill marker(s) missing from Backseat.Core.dll: " + ($missingMarkers -join ", "))
}

$stagePoe2Hash = (Get-FileHash -LiteralPath (Join-Path $stageProfiles "poe2.md") -Algorithm SHA256).Hash
$templateHash = (Get-FileHash -LiteralPath $poe2TemplatePath -Algorithm SHA256).Hash
if ($stagePoe2Hash -ne $templateHash) {
    throw "Staged profiles/poe2.md does not match profiles/poe2.template.md."
}

$forbiddenStagePaths = @(
    "config.toml",
    "SOUL.md",
    ".backseat-ui-state.json",
    "profiles\guides",
    "profiles\memory",
    "profiles\.backseat-history",
    "profiles\.backseat-sessions"
)
$leakedPaths = New-Object System.Collections.Generic.List[string]
foreach ($relative in $forbiddenStagePaths) {
    if (Test-Path -LiteralPath (Join-Path $StageDir $relative)) {
        $leakedPaths.Add($relative.Replace('\', '/'))
    }
}
if ($leakedPaths.Count -gt 0) {
    throw ("Staged output must not contain user or live files: " + ($leakedPaths -join ", "))
}
$forbiddenStagePatterns = @(
    "profiles\*_gear.md",
    "profiles\*_character.json",
    "profiles\*_handoff.md",
    "profiles\*_pob2.json"
)
foreach ($pattern in $forbiddenStagePatterns) {
    $leakedProfileFiles = @(Get-ChildItem -Path (Join-Path $StageDir $pattern) -File -ErrorAction SilentlyContinue)
    if ($leakedProfileFiles.Count -gt 0) {
        $names = ($leakedProfileFiles | ForEach-Object { $_.Name }) -join ", "
        throw "Staged output must not contain user profile data: $names"
    }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = @(Get-ChildItem -LiteralPath $StageDir -Recurse -File)
$fileCount = $files.Count
$stageRootPath = (Resolve-Path -LiteralPath $StageDir).Path.TrimEnd('\', '/')
$archiveStream = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
try {
    $writer = [System.IO.Compression.ZipArchive]::new($archiveStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($stageRootPath.Length).TrimStart('\', '/')
            $entryName = $relative.Replace('\', '/')
            if ($entryName.Contains('\')) {
                throw "Archive entry path contains a backslash: $entryName"
            }
            $entry = $writer.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entryStream = $entry.Open()
            try {
                $input = [System.IO.File]::OpenRead($file.FullName)
                try {
                    $input.CopyTo($entryStream)
                } finally {
                    $input.Dispose()
                }
            } finally {
                $entryStream.Dispose()
            }
        }
    } finally {
        $writer.Dispose()
    }
} finally {
    $archiveStream.Dispose()
}
if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) {
    throw "Archive was not created: $ZipPath"
}

$archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $backslashEntries = @($archive.Entries | Where-Object { $_.FullName.Contains('\') })
    if ($backslashEntries.Count -gt 0) {
        $sample = ($backslashEntries | Select-Object -First 5 | ForEach-Object { $_.FullName }) -join ", "
        throw "Archive contains backslash entry names: $sample"
    }
    $zipEntryCount = @($archive.Entries | Where-Object { -not ($_.FullName.EndsWith("/") -or $_.FullName.EndsWith("\")) }).Count
} finally {
    $archive.Dispose()
}
if ($zipEntryCount -ne $fileCount) {
    throw "Archive entry count ($zipEntryCount) does not match staged file count ($fileCount)."
}

$stageBytes = [long](($files | Measure-Object -Property Length -Sum).Sum)
$zipBytes = [long](Get-Item -LiteralPath $ZipPath).Length
$sha256 = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash

Write-Host ""
Write-Host "Staged folder: dist/Backseat-win-x64"
Write-Host "Archive:       dist/Backseat-$Version-win-x64.zip"
Write-Host "File count:    $fileCount"
Write-Host "Total size:    $stageBytes bytes staged, $zipBytes bytes zip"
Write-Host "SHA256:        $sha256"
if ($SelfContained) {
    Write-Host "Mode:          self-contained"
} else {
    Write-Host "Mode:          framework-dependent"
}
Write-Host ""

$agyCommand = Get-Command agy -ErrorAction SilentlyContinue
if ($null -eq $agyCommand) {
    Write-Host "[WARN] agy CLI not found on PATH. Install and sign in to agy before launching Backseat." -ForegroundColor Yellow
}

Write-Host "First run:"
Write-Host "- config.example.toml is copied to config.toml if config.toml is missing."
Write-Host "- CUDA 13 speech uses CUDA DLLs from the app folder, CUDA_PATH, or PATH."
Write-Host "- If cuDNN 9 is missing, Backseat downloads cuDNN 9.29.0.40 into %LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13."
Write-Host "- Whisper and Kokoro caches live under %LOCALAPPDATA%\game-copilot\models\whisper and %LOCALAPPDATA%\game-copilot\models\kokoro."
Write-Host "- agy is required on PATH and must be signed in to your subscription."
