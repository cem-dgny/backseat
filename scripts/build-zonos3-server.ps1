<#
.SYNOPSIS
    Builds the local zonos3-server.exe sidecar for Backseat from Zyphra/ZONOS3-Mini.
.DESCRIPTION
    Clones Zyphra/ZONOS3-Mini into a temporary directory under TEMP (never inside
    the Backseat repository), initializes the ggml and zyphra-textnorm submodules,
    builds zonos3-server.exe with CMake, copies the executable plus runtime DLLs to
    the output directory, and prints the SHA-256 digest. The temporary directory is
    removed on exit unless -KeepTemp is passed.
.PARAMETER OutputDir
    Destination directory for zonos3-server.exe and its runtime DLLs. Defaults to
    %LOCALAPPDATA%\game-copilot\models\zonos3-mini\bin.
.PARAMETER RepositoryUrl
    Git repository URL for the ZONOS3-Mini runtime. Defaults to the upstream repo.
.PARAMETER Branch
    Branch cloned shallowly before the pinned commit is checked out.
.PARAMETER Commit
    Pinned commit SHA. Pass an empty string to build the branch head instead.
.PARAMETER EnableCuda
    Configure with -DGGML_CUDA=ON. Requires nvcc on PATH.
.PARAMETER CudaArchitectures
    Optional CMAKE_CUDA_ARCHITECTURES value, for example "89" or "native".
.PARAMETER CheckPrerequisitesOnly
    Check the toolchain and print the resolved paths without cloning or building.
.PARAMETER KeepTemp
    Keep the temporary clone and build directory for diagnosis.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = "",
    [string]$RepositoryUrl = "https://github.com/Zyphra/ZONOS3-Mini.git",
    [string]$Branch = "main",
    [string]$Commit = "9d9dfaae33f8b8303f22966e7b047fb976f261b2",
    [switch]$EnableCuda,
    [string]$CudaArchitectures = "",
    [switch]$CheckPrerequisitesOnly,
    [switch]$KeepTemp
)

$ErrorActionPreference = "Stop"
$script:TempDir = ""
$script:TempRoot = ""
$exitCode = 0

function Write-Step {
    param([string]$Message)
    Write-Host "--> $Message" -ForegroundColor Yellow
}

function Find-ToolOnPathOrCandidates {
    param(
        [string]$Name,
        [string[]]$Candidates
    )

    $command = Get-Command $Name -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    foreach ($candidate in $Candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate)) {
            return $candidate
        }
    }

    return $null
}

function Get-VsWherePath {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"),
        (Join-Path $env:ProgramFiles "Microsoft Visual Studio\Installer\vswhere.exe")
    )
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate)) {
            return $candidate
        }
    }

    return $null
}

function Resolve-CMakePath {
    $direct = Find-ToolOnPathOrCandidates -Name "cmake" -Candidates @()
    if ($direct) {
        return $direct
    }

    $vsWhere = Get-VsWherePath
    if (-not $vsWhere) {
        return $null
    }

    $installs = @(& $vsWhere -all -products * -property installationPath 2>$null)
    foreach ($install in $installs) {
        if ([string]::IsNullOrWhiteSpace($install)) {
            continue
        }

        $candidate = Join-Path $install "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    return $null
}

function Resolve-CargoPath {
    $cargoExe = "cargo.exe"
    if (-not [string]::IsNullOrWhiteSpace($env:OS) -and $env:OS -eq "Windows_NT") {
        $cargoExe = "cargo.exe"
    } else {
        $cargoExe = "cargo"
    }

    $candidates = @(
        (Join-Path (Join-Path $env:USERPROFILE ".cargo\bin") $cargoExe)
    )
    return Find-ToolOnPathOrCandidates -Name "cargo" -Candidates $candidates
}

function Resolve-MsvcPath {
    $direct = Find-ToolOnPathOrCandidates -Name "cl" -Candidates @()
    if ($direct) {
        return $direct
    }

    $vsWhere = Get-VsWherePath
    if (-not $vsWhere) {
        return $null
    }

    $installs = @(& $vsWhere -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null)
    foreach ($install in $installs) {
        if ([string]::IsNullOrWhiteSpace($install)) {
            continue
        }

        $toolRoot = Join-Path $install "VC\Tools\MSVC"
        if (-not (Test-Path -LiteralPath $toolRoot)) {
            continue
        }

        $versions = Get-ChildItem -LiteralPath $toolRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending
        foreach ($version in $versions) {
            $candidate = Join-Path $version.FullName "bin\Hostx64\x64\cl.exe"
            if (Test-Path -LiteralPath $candidate) {
                return $candidate
            }
        }
    }

    return $null
}

function Resolve-NvccPath {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:CUDA_PATH)) {
        $candidates += (Join-Path $env:CUDA_PATH "bin\nvcc.exe")
    }

    $cudaRoot = Join-Path $env:ProgramFiles "NVIDIA GPU Computing Toolkit\CUDA"
    if (Test-Path -LiteralPath $cudaRoot) {
        $versions = Get-ChildItem -LiteralPath $cudaRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending
        foreach ($version in $versions) {
            $candidates += (Join-Path $version.FullName "bin\nvcc.exe")
        }
    }

    return Find-ToolOnPathOrCandidates -Name "nvcc" -Candidates $candidates
}

function Invoke-Native {
    param(
        [string]$FilePath,
        [string[]]$Arguments
    )

    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw ("Command failed with exit code {0}: {1} {2}" -f $LASTEXITCODE, $FilePath, ($Arguments -join " "))
    }
}

function Assert-NoReparsePointChain {
    param(
        [string]$Path,
        [string]$Label
    )

    $current = [System.IO.Path]::GetFullPath($Path)
    while (-not [string]::IsNullOrWhiteSpace($current)) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ("{0} contains a symlink or junction at {1}." -f $Label, $current)
            }
        }

        $parent = [System.IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $current) {
            break
        }

        $current = $parent
    }
}

function Remove-TempBuildDirectory {
    if ([string]::IsNullOrWhiteSpace($script:TempDir)) {
        return
    }

    if ($KeepTemp) {
        Write-Host ("Keeping temporary build directory: {0}" -f $script:TempDir)
        return
    }

    if (-not (Test-Path -LiteralPath $script:TempDir)) {
        return
    }

    $resolvedTemp = [System.IO.Path]::GetFullPath($script:TempDir)
    $rootPrefix = $script:TempRoot.TrimEnd([char[]]@('\', '/')) + [System.IO.Path]::DirectorySeparatorChar
    $leaf = Split-Path -Leaf $resolvedTemp
    if ($resolvedTemp.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase) -and
        $leaf.StartsWith("zonos3-server-build-", [System.StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedTemp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

try {
    Write-Host "=== ZONOS3-Mini sidecar build ===" -ForegroundColor Cyan
    Write-Step "Checking build prerequisites"

    $git = Find-ToolOnPathOrCandidates -Name "git" -Candidates @()
    $cmake = Resolve-CMakePath
    $cargo = Resolve-CargoPath
    $cl = Resolve-MsvcPath
    $nvcc = Resolve-NvccPath

    if (-not $git) {
        throw "git was not found. Install Git for Windows (https://git-scm.com/download/win) and reopen the terminal."
    }

    if (-not $cmake) {
        throw "cmake was not found on PATH or in Visual Studio. Install CMake (https://cmake.org/download/) or the CMake tools component of Visual Studio, then reopen the terminal."
    }

    if (-not $cargo) {
        throw "cargo was not found on PATH or in %USERPROFILE%\.cargo\bin. Install Rust from https://rustup.rs and reopen the terminal."
    }

    if (-not $cl) {
        throw "MSVC cl.exe was not found on PATH and no Visual Studio C++ toolset was detected. Install the Desktop development with C++ workload in Visual Studio, or run this script from a Developer PowerShell for Visual Studio."
    }

    if ($EnableCuda -and -not $nvcc) {
        throw "nvcc was not found on PATH or under CUDA_PATH. Install the NVIDIA CUDA Toolkit or add nvcc to PATH, then retry with -EnableCuda."
    }

    Write-Host ("git:   {0}" -f $git)
    Write-Host ("cmake: {0}" -f $cmake)
    Write-Host ("cargo: {0}" -f $cargo)
    Write-Host ("msvc:  {0}" -f $cl)
    if ($nvcc) {
        Write-Host ("nvcc:  {0}" -f $nvcc)
    } else {
        Write-Host "nvcc:  not found (CUDA build disabled)"
    }

    if ($CheckPrerequisitesOnly) {
        Write-Host "Prerequisite check passed." -ForegroundColor Green
        exit 0
    }

    $repoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot)).TrimEnd([char[]]@('\', '/'))
    $script:TempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
    $tempRootComparable = $script:TempRoot.TrimEnd([char[]]@('\', '/'))
    if ([string]::Equals($tempRootComparable, $repoRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
        $tempRootComparable.StartsWith(($repoRoot + [System.IO.Path]::DirectorySeparatorChar), [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "The TEMP directory resolves inside the Backseat repository. Point TEMP at a directory outside the repository and retry."
    }

    $script:TempDir = Join-Path $script:TempRoot ("zonos3-server-build-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $script:TempDir -Force | Out-Null
    Write-Host ("Temp build directory: {0}" -f $script:TempDir)

    Write-Step ("Cloning {0} (branch {1})" -f $RepositoryUrl, $Branch)
    Invoke-Native -FilePath $git -Arguments @("clone", "--depth", "1", "--branch", $Branch, "--single-branch", $RepositoryUrl, $script:TempDir)

    if (-not [string]::IsNullOrWhiteSpace($Commit)) {
        $currentCommit = (& $git -C $script:TempDir rev-parse HEAD 2>$null | Select-Object -First 1)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($currentCommit)) {
            throw "Could not read the cloned repository commit."
        }

        if (-not [string]::Equals($currentCommit.Trim(), $Commit.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Host ("Checking out pinned commit {0}" -f $Commit)
            & $git -C $script:TempDir fetch --depth 1 origin $Commit
            if ($LASTEXITCODE -ne 0) {
                & $git -C $script:TempDir fetch origin $Commit
                if ($LASTEXITCODE -ne 0) {
                    throw ("Could not fetch pinned commit {0} from {1}." -f $Commit, $RepositoryUrl)
                }
            }

            Invoke-Native -FilePath $git -Arguments @("-C", $script:TempDir, "checkout", "--detach", $Commit)
        }
    }

    Write-Step "Initializing ggml and zyphra-textnorm submodules"
    & $git -C $script:TempDir submodule update --init --depth 1 servers/ggml/ggml third_party/zyphra-textnorm
    if ($LASTEXITCODE -ne 0) {
        & $git -C $script:TempDir submodule update --init servers/ggml/ggml third_party/zyphra-textnorm
        if ($LASTEXITCODE -ne 0) {
            throw "Could not initialize the servers/ggml/ggml and third_party/zyphra-textnorm submodules."
        }
    }

    $ggmlSource = Join-Path $script:TempDir "servers\ggml"
    $buildDir = Join-Path $ggmlSource "build-backseat"
    if (-not (Test-Path -LiteralPath (Join-Path $ggmlSource "CMakeLists.txt"))) {
        throw ("The ZONOS3-Mini checkout does not contain servers\ggml\CMakeLists.txt at {0}." -f $ggmlSource)
    }

    $env:PATH = (Split-Path -Parent $cmake) + ";" + (Split-Path -Parent $cargo) + ";" + $env:PATH
    if ($EnableCuda -and $nvcc) {
        $env:PATH = (Split-Path -Parent $nvcc) + ";" + $env:PATH
    }

    $cmakeArguments = @("-S", $ggmlSource, "-B", $buildDir, "-DCMAKE_BUILD_TYPE=Release")
    if ($EnableCuda) {
        $cmakeArguments += "-DGGML_CUDA=ON"
        if (-not [string]::IsNullOrWhiteSpace($CudaArchitectures)) {
            $cmakeArguments += ("-DCMAKE_CUDA_ARCHITECTURES={0}" -f $CudaArchitectures)
        }
    }

    Write-Step "Configuring zonos3-server"
    Invoke-Native -FilePath $cmake -Arguments $cmakeArguments

    Write-Step "Building zonos3-server (Release)"
    Invoke-Native -FilePath $cmake -Arguments @("--build", $buildDir, "--config", "Release", "--target", "zonos3-server", "--parallel")

    $builtExe = Get-ChildItem -LiteralPath $buildDir -Recurse -Filter "zonos3-server.exe" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if (-not $builtExe) {
        throw ("Build completed but zonos3-server.exe was not found under {0}." -f $buildDir)
    }

    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $localAppData = $env:LOCALAPPDATA
        if ([string]::IsNullOrWhiteSpace($localAppData)) {
            $localAppData = [Environment]::GetFolderPath("LocalApplicationData")
        }

        $OutputDir = Join-Path $localAppData "game-copilot\models\zonos3-mini\bin"
    }

    $outputFull = [System.IO.Path]::GetFullPath($OutputDir)
    Assert-NoReparsePointChain -Path $outputFull -Label "OutputDir"
    New-Item -ItemType Directory -Path $outputFull -Force | Out-Null
    $destExe = Join-Path $outputFull "zonos3-server.exe"
    Copy-Item -LiteralPath $builtExe.FullName -Destination $destExe -Force

    $copiedDlls = New-Object System.Collections.Generic.List[string]
    $exeDir = Split-Path -Parent $builtExe.FullName
    $dllSources = @()
    $dllSources += Get-ChildItem -LiteralPath $exeDir -Filter "*.dll" -File -ErrorAction SilentlyContinue
    $dllSources += Get-ChildItem -LiteralPath $buildDir -Recurse -Filter "ggml*.dll" -File -ErrorAction SilentlyContinue

    if ($EnableCuda -and -not [string]::IsNullOrWhiteSpace($env:CUDA_PATH)) {
        $cudaBin = Join-Path $env:CUDA_PATH "bin"
        if (Test-Path -LiteralPath $cudaBin) {
            foreach ($pattern in @("cudart64_*.dll", "cublas64_*.dll", "cublasLt64_*.dll", "nvrtc64_*.dll", "nvToolsExt64_*.dll")) {
                $dllSources += Get-ChildItem -LiteralPath $cudaBin -Filter $pattern -File -ErrorAction SilentlyContinue
            }
        }
    }

    foreach ($dll in ($dllSources | Sort-Object FullName -Unique)) {
        if ($null -eq $dll) {
            continue
        }

        $destDll = Join-Path $outputFull $dll.Name
        Copy-Item -LiteralPath $dll.FullName -Destination $destDll -Force
        if (-not $copiedDlls.Contains($dll.Name)) {
            $copiedDlls.Add($dll.Name)
        }
    }

    $exeInfo = Get-Item -LiteralPath $destExe
    $exeHash = (Get-FileHash -LiteralPath $destExe -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ""
    Write-Host ("Installed: {0}" -f $destExe)
    Write-Host ("Size:      {0} bytes" -f $exeInfo.Length)
    Write-Host ("SHA-256:   {0}" -f $exeHash)
    if ($copiedDlls.Count -gt 0) {
        Write-Host ("Copied DLLs ({0}): {1}" -f $copiedDlls.Count, ($copiedDlls -join ", "))
    } else {
        Write-Host "Copied DLLs: none"
    }

    if ($EnableCuda) {
        Write-Host "CUDA backend requested (-DGGML_CUDA=ON)."
    } else {
        Write-Host "CPU backend build (default)."
    }

    Write-Host "Done." -ForegroundColor Green
} catch {
    Write-Host ("[ERROR] " + $_.Exception.Message) -ForegroundColor Red
    $exitCode = 1
} finally {
    Remove-TempBuildDirectory
}

exit $exitCode
