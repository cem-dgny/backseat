<#
.SYNOPSIS
    Deterministic verification gate for the Backseat .NET 10 + WPF solution.
.DESCRIPTION
    Runs dotnet build with warnings as errors, dotnet test (excluding live
    integration traits by default), and a U+2014 em dash scan across dotnet/,
    this script, and docs/specs/dotnet-port*.md.
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$SkipTests,
    [switch]$SkipEmDash,
    [string]$TestFilter = "",
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Continue"
$Stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

function Invoke-GateStep {
    param(
        [string]$Label,
        [scriptblock]$Action
    )

    Write-Host "--> $Label" -ForegroundColor Yellow
    $global:LASTEXITCODE = 0
    & $Action
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        Write-Host "[FAIL] $Label (exit code $code)" -ForegroundColor Red
        exit $code
    }
    Write-Host "[PASS] $Label" -ForegroundColor Green
    Write-Host ""
}

function Get-EmDashScanFiles {
    param([string]$Root)

    $files = New-Object System.Collections.Generic.List[string]
    $dotnetDir = Join-Path $Root "dotnet"
    $excludedDirs = @("bin", "obj", ".vs", "TestResults", "artifacts")
    $binaryExtensions = @(
        ".dll", ".exe", ".pdb", ".onnx", ".bin", ".png", ".jpg", ".jpeg",
        ".webp", ".gif", ".ico", ".zip", ".nupkg", ".cache", ".snk", ".pfx",
        ".pdf", ".so", ".dylib"
    )

    if (Test-Path -LiteralPath $dotnetDir) {
        Get-ChildItem -LiteralPath $dotnetDir -Recurse -File -Force | ForEach-Object {
            $file = $_
            $relative = $file.FullName.Substring($dotnetDir.Length).TrimStart('\', '/')
            $segments = @($relative -split '[\\/]')
            $skip = $false
            foreach ($segment in $segments) {
                if ($excludedDirs -contains $segment) {
                    $skip = $true
                    break
                }
            }
            if (-not $skip -and ($binaryExtensions -notcontains $file.Extension.ToLowerInvariant())) {
                $files.Add($file.FullName)
            }
        }
    }

    $scriptPath = Join-Path $Root "scripts\verify-dotnet.ps1"
    if (Test-Path -LiteralPath $scriptPath) {
        $files.Add($scriptPath)
    }

    $specsDir = Join-Path $Root "docs\specs"
    if (Test-Path -LiteralPath $specsDir) {
        Get-ChildItem -LiteralPath $specsDir -Filter "dotnet-port*.md" -File | ForEach-Object {
            $files.Add($_.FullName)
        }
    }

    $extraPaths = @(
        "scripts\publish-dotnet.ps1",
        "docs\specs\batch-c-dotnet.md",
        "docs\specs\batch-c-extras.md",
        "docs\specs\batch-d1-ux-polish.md",
        "docs\specs\batch-d2-sessions.md",
        "docs\specs\batch-d3-silero-vad.md",
        "docs\specs\batch-d4-poe2-profiles.md",
        "docs\specs\batch-d5-multi-provider.md",
        "docs\specs\batch-f-conversation-mode.md",
        "docs\specs\batch-g-single-chat.md",
        "docs\specs\batch-h-poe2-sync.md",
        "docs\specs\batch-i-adaptive-memory.md",
        "docs\specs\batch-j-soul-memory.md",
        "docs\specs\batch-k-ui-ux-redesign.md",
        "docs\specs\batch-l-tool-calling-memory.md",
        "docs\specs\batch-o-supertonic-tts.md",
        "docs\specs\batch-p-chatterbox-turbo-tts.md",
        "docs\specs\batch-q-gamer-onboarding.md",
        "README.md",
        "USER_MANUAL.md",
        "docs\BOT_PLAYBOOK.md"
    )
    foreach ($extraPath in $extraPaths) {
        $fullPath = Join-Path $Root $extraPath
        if ((Test-Path -LiteralPath $fullPath) -and ($files -notcontains $fullPath)) {
            $files.Add($fullPath)
        }
    }

    return $files
}

Write-Host "=== Backseat .NET Verify Gate ===" -ForegroundColor Cyan
Write-Host "Repo:          $RepoRoot"
Write-Host "Configuration: $Configuration"
Write-Host ""

Push-Location $RepoRoot
try {
    if (-not $SkipBuild) {
        Invoke-GateStep -Label "dotnet build dotnet/Backseat.sln -c $Configuration -warnaserror" -Action {
            & dotnet build "dotnet/Backseat.sln" -c $Configuration --nologo -warnaserror
        }
    }

    if (-not $SkipTests) {
        $effectiveFilter = if ($TestFilter -and $TestFilter.Trim().Length -gt 0) {
            $TestFilter
        } else {
            "Category!=Integration&Category!=Cuda&Category!=LiveUi"
        }
        Invoke-GateStep -Label "dotnet test dotnet/Backseat.sln -c $Configuration (filter: $effectiveFilter)" -Action {
            & dotnet test "dotnet/Backseat.sln" -c $Configuration --no-build --nologo --logger "console;verbosity=minimal" --filter $effectiveFilter
        }
    }

    if (-not $SkipEmDash) {
        Invoke-GateStep -Label "em dash scan (U+2014)" -Action {
            $files = Get-EmDashScanFiles -Root $RepoRoot
            $findings = New-Object System.Collections.Generic.List[string]
            $emDash = [char]0x2014
            foreach ($file in $files) {
                if (-not (Test-Path -LiteralPath $file)) {
                    continue
                }
                $lines = [System.IO.File]::ReadAllLines($file)
                for ($i = 0; $i -lt $lines.Length; $i++) {
                    if ($lines[$i].IndexOf($emDash) -ge 0) {
                        $display = $file.Substring($RepoRoot.Length).TrimStart('\', '/')
                        $findings.Add(("{0}:{1}" -f $display, ($i + 1)))
                    }
                }
            }
            if ($findings.Count -gt 0) {
                foreach ($finding in $findings) {
                    Write-Host "[FAIL] em dash found at $finding" -ForegroundColor Red
                }
                $global:LASTEXITCODE = 1
            } else {
                Write-Host "Scanned $($files.Count) files; no U+2014 found."
            }
        }
    }
} finally {
    Pop-Location
}

$Stopwatch.Stop()
$elapsed = "{0:N2}s" -f $Stopwatch.Elapsed.TotalSeconds
Write-Host "=== DOTNET VERIFY PASSED ($elapsed) ===" -ForegroundColor Green
exit 0
