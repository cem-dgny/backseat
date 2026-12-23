<#
.SYNOPSIS
    Generates docs/CODE_MAP.md, a deterministic structural map of the Backseat repo.
.DESCRIPTION
    Zero-dependency generator (Windows PowerShell 5.1 and PowerShell 7+).
    Uses only built-in .NET file IO and regex; no Python, Node, Roslyn, or
    network access. Reads C# and TOML sources, emits sorted UTF-8 (no BOM)
    Markdown with LF line endings and no timestamps, so git diffs only change
    when code structure or scanned test invariants change.
.PARAMETER Check
    Generate the expected Markdown in memory and compare it with
    docs/CODE_MAP.md after normalizing line endings. Does not modify the file.
    Exits 0 when up to date, 1 when missing or stale.
.PARAMETER RepoRoot
    Optional repository root override. Defaults to the parent of this script.
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [string]$RepoRoot = ""
)

$ErrorActionPreference = "Stop"
$Stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $root = Split-Path -Parent $PSScriptRoot
} else {
    $candidate = $RepoRoot
    if (-not [System.IO.Path]::IsPathRooted($candidate)) {
        $candidate = Join-Path (Get-Location).Path $candidate
    }
    $root = [System.IO.Path]::GetFullPath($candidate)
}
$root = $root.TrimEnd([char[]]@('\', '/'))
$srcRoot = Join-Path $root 'dotnet\src'
$testsRoot = Join-Path $root 'dotnet\tests'

# Directory names pruned from every recursive file and folder scan. Matching is
# case-insensitive so Windows build outputs (bin/obj) and tool caches never
# affect counts, interface extraction, edges, tests, or the folder map.
$excludedDirNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($excludedName in @('bin', 'obj', '.git', '.vs', 'TestResults', 'node_modules')) {
    [void]$excludedDirNames.Add($excludedName)
}

function Get-FilesUnder {
    param([string]$BasePath, [string[]]$Extensions)
    $found = New-Object System.Collections.ArrayList
    if (-not [System.IO.Directory]::Exists($BasePath)) {
        return $found
    }
    $stack = New-Object System.Collections.Stack
    $stack.Push($BasePath)
    while ($stack.Count -gt 0) {
        $dir = [string]$stack.Pop()
        foreach ($file in [System.IO.Directory]::GetFiles($dir)) {
            $ext = [System.IO.Path]::GetExtension($file)
            foreach ($wanted in $Extensions) {
                if ([string]::Equals($ext, $wanted, [System.StringComparison]::OrdinalIgnoreCase)) {
                    [void]$found.Add($file)
                    break
                }
            }
        }
        foreach ($sub in [System.IO.Directory]::GetDirectories($dir)) {
            $name = [System.IO.Path]::GetFileName($sub)
            if (-not $excludedDirNames.Contains($name)) {
                $stack.Push($sub)
            }
        }
    }
    return $found
}

function Get-DirectoriesUnder {
    param([string]$BasePath)
    $found = New-Object System.Collections.ArrayList
    if (-not [System.IO.Directory]::Exists($BasePath)) {
        return $found
    }
    $stack = New-Object System.Collections.Stack
    $stack.Push($BasePath)
    while ($stack.Count -gt 0) {
        $dir = [string]$stack.Pop()
        foreach ($sub in [System.IO.Directory]::GetDirectories($dir)) {
            $name = [System.IO.Path]::GetFileName($sub)
            if ($excludedDirNames.Contains($name)) {
                continue
            }
            [void]$found.Add($sub)
            $stack.Push($sub)
        }
    }
    return $found
}

function Get-RelPath {
    param([string]$RootPath, [string]$FullPath)
    if ($FullPath.Length -gt $RootPath.Length) {
        $rel = $FullPath.Substring($RootPath.Length).TrimStart([char[]]@('\', '/'))
        return $rel.Replace('\', '/')
    }
    return $FullPath.Replace('\', '/')
}

function Sort-Ordinal {
    param($Items)
    $arr = @($Items | Where-Object { $null -ne $_ })
    if ($arr.Count -le 1) {
        return $arr
    }
    [Array]::Sort($arr, [System.StringComparer]::Ordinal)
    return $arr
}

function Get-UniqueSorted {
    param($Items)
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    foreach ($item in $Items) {
        if ($null -ne $item -and [string]$item -ne "") {
            [void]$set.Add([string]$item)
        }
    }
    $arr = @($set)
    if ($arr.Count -gt 1) {
        [Array]::Sort($arr, [System.StringComparer]::Ordinal)
    }
    return $arr
}

$script:Backtick = [string][char]96
function Wrap-Code {
    param([string]$Text)
    return ($script:Backtick + $Text + $script:Backtick)
}

function Split-TopLevel {
    param([string]$Text, [char]$Separator)
    $parts = New-Object System.Collections.ArrayList
    $depth = 0
    $start = 0
    $quote = [char]0
    $escaped = $false
    for ($i = 0; $i -lt $Text.Length; $i++) {
        $c = $Text[$i]
        if ($quote -ne [char]0) {
            if ($escaped) {
                $escaped = $false
                continue
            }
            if ($c -eq '\') {
                $escaped = $true
                continue
            }
            if ($c -eq $quote) {
                $quote = [char]0
            }
            continue
        }
        if ($c -eq '"' -or $c -eq "'") {
            $quote = $c
            continue
        }
        if ($c -eq '<' -or $c -eq '(' -or $c -eq '[' -or $c -eq '{') {
            $depth++
        } elseif ($c -eq '>' -or $c -eq ')' -or $c -eq ']' -or $c -eq '}') {
            if ($depth -gt 0) {
                $depth--
            }
        } elseif ($c -eq $Separator -and $depth -eq 0) {
            [void]$parts.Add($Text.Substring($start, $i - $start))
            $start = $i + 1
        }
    }
    [void]$parts.Add($Text.Substring($start))
    return $parts
}

function Get-MatchingParen {
    param([string]$Text, [int]$OpenIndex)
    $depth = 0
    $quote = [char]0
    $escaped = $false
    for ($i = $OpenIndex; $i -lt $Text.Length; $i++) {
        $c = $Text[$i]
        if ($quote -ne [char]0) {
            if ($escaped) {
                $escaped = $false
                continue
            }
            if ($c -eq '\') {
                $escaped = $true
                continue
            }
            if ($c -eq $quote) {
                $quote = [char]0
            }
            continue
        }
        if ($c -eq '"' -or $c -eq "'") {
            $quote = $c
            continue
        }
        if ($c -eq '(') {
            $depth++
        } elseif ($c -eq ')') {
            $depth--
            if ($depth -eq 0) {
                return $i
            }
        }
    }
    return -1
}

function Get-ParameterType {
    param([string]$Parameter)
    $p = $Parameter.Trim()
    if ($p -eq "") {
        return ""
    }
    while ($p.StartsWith("[")) {
        $close = $p.IndexOf("]")
        if ($close -lt 0) {
            break
        }
        $p = $p.Substring($close + 1).Trim()
    }
    $depth = 0
    $quote = [char]0
    $escaped = $false
    $eq = -1
    for ($i = 0; $i -lt $p.Length; $i++) {
        $c = $p[$i]
        if ($quote -ne [char]0) {
            if ($escaped) {
                $escaped = $false
                continue
            }
            if ($c -eq '\') {
                $escaped = $true
                continue
            }
            if ($c -eq $quote) {
                $quote = [char]0
            }
            continue
        }
        if ($c -eq '"' -or $c -eq "'") {
            $quote = $c
            continue
        }
        if ($c -eq '<' -or $c -eq '(' -or $c -eq '[' -or $c -eq '{') {
            $depth++
        } elseif ($c -eq '>' -or $c -eq ')' -or $c -eq ']' -or $c -eq '}') {
            if ($depth -gt 0) {
                $depth--
            }
        } elseif ($c -eq '=' -and $depth -eq 0) {
            $eq = $i
            break
        }
    }
    if ($eq -ge 0) {
        $p = $p.Substring(0, $eq).Trim()
    }
    $p = [regex]::Replace($p, '^(?:params|this|ref|in|out|scoped)\s+', '')
    $lastSpace = -1
    $depth = 0
    for ($i = 0; $i -lt $p.Length; $i++) {
        $c = $p[$i]
        if ($c -eq '<' -or $c -eq '(' -or $c -eq '[' -or $c -eq '{') {
            $depth++
        } elseif ($c -eq '>' -or $c -eq ')' -or $c -eq ']' -or $c -eq '}') {
            if ($depth -gt 0) {
                $depth--
            }
        } elseif ([char]::IsWhiteSpace($c) -and $depth -eq 0) {
            $lastSpace = $i
        }
    }
    if ($lastSpace -ge 0) {
        $p = $p.Substring(0, $lastSpace).Trim()
    }
    return ([regex]::Replace($p, '\s+', ' '))
}

function Get-PublicConstructorTypes {
    param([string]$Text, [string]$TypeName)
    $pattern = '(?m)^[ \t]*public\s+' + [regex]::Escape($TypeName) + '\s*\('
    $rx = New-Object System.Text.RegularExpressions.Regex($pattern)
    $best = $null
    $bestCount = -1
    foreach ($m in $rx.Matches($Text)) {
        $open = $m.Index + $m.Length - 1
        $close = Get-MatchingParen $Text $open
        if ($close -lt 0) {
            continue
        }
        $inner = $Text.Substring($open + 1, $close - $open - 1)
        $types = New-Object System.Collections.ArrayList
        foreach ($part in (Split-TopLevel $inner ',')) {
            $t = Get-ParameterType $part
            if ($t -ne "") {
                [void]$types.Add($t)
            }
        }
        if ($types.Count -gt $bestCount) {
            $bestCount = $types.Count
            $best = @($types)
        }
    }
    return $best
}

function Get-BaseList {
    param([string]$BalanceText)
    if ([string]::IsNullOrWhiteSpace($BalanceText)) {
        return @()
    }
    $clean = [regex]::Replace($BalanceText, '(?s)\bwhere\b.*$', '')
    $depthAngle = 0
    $depthParen = 0
    $colon = -1
    for ($i = 0; $i -lt $clean.Length; $i++) {
        $c = $clean[$i]
        if ($c -eq '<') {
            $depthAngle++
        } elseif ($c -eq '>') {
            if ($depthAngle -gt 0) {
                $depthAngle--
            }
        } elseif ($c -eq '(') {
            $depthParen++
        } elseif ($c -eq ')') {
            if ($depthParen -gt 0) {
                $depthParen--
            }
        } elseif ($c -eq ':' -and $depthAngle -eq 0 -and $depthParen -eq 0) {
            $colon = $i
            break
        }
    }
    if ($colon -lt 0) {
        return @()
    }
    $names = New-Object System.Collections.ArrayList
    foreach ($part in (Split-TopLevel $clean.Substring($colon + 1) ',')) {
        $b = $part.Trim()
        if ($b -eq "") {
            continue
        }
        while ($b.Contains("<")) {
            $reduced = [regex]::Replace($b, '<[^<>]*>', '')
            if ($reduced -eq $b) {
                break
            }
            $b = $reduced
        }
        $m = [regex]::Match($b, '([A-Za-z_]\w*)\s*$')
        if ($m.Success) {
            [void]$names.Add($m.Groups[1].Value)
        }
    }
    return @($names)
}

function Get-TestBlocks {
    param([string[]]$Lines)
    $starts = New-Object System.Collections.ArrayList
    for ($i = 0; $i -lt $Lines.Length; $i++) {
        if ($Lines[$i] -match '^\s*\[(Fact|Theory)\b') {
            [void]$starts.Add($i)
        }
    }
    $blocks = New-Object System.Collections.ArrayList
    for ($b = 0; $b -lt $starts.Count; $b++) {
        $start = [int]$starts[$b]
        $end = if ($b + 1 -lt $starts.Count) { [int]$starts[$b + 1] - 1 } else { $Lines.Length - 1 }
        $method = ""
        for ($i = $start; $i -le $end; $i++) {
            $mm = [regex]::Match($Lines[$i], '(?:public|internal)\s+(?:async\s+)?(?:void|Task(?:<[^>]+>)?)\s+(\w+)\s*\(')
            if ($mm.Success) {
                $method = $mm.Groups[1].Value
                break
            }
        }
        [void]$blocks.Add([pscustomobject]@{ Start = $start; End = $end; Method = $method })
    }
    return $blocks
}

function Format-LineRanges {
    param([int[]]$Numbers)
    $sorted = @($Numbers | Sort-Object)
    if ($sorted.Count -eq 0) {
        return ""
    }
    $ranges = New-Object System.Collections.ArrayList
    $start = [int]$sorted[0]
    $prev = [int]$sorted[0]
    for ($i = 1; $i -lt $sorted.Count; $i++) {
        $cur = [int]$sorted[$i]
        if ($cur -eq $prev + 1) {
            $prev = $cur
        } else {
            if ($start -eq $prev) {
                [void]$ranges.Add("$start")
            } else {
                [void]$ranges.Add("$start-$prev")
            }
            $start = $cur
            $prev = $cur
        }
    }
    if ($start -eq $prev) {
        [void]$ranges.Add("$start")
    } else {
        [void]$ranges.Add("$start-$prev")
    }
    return ($ranges -join ", ")
}

$lines = New-Object System.Collections.Generic.List[string]
function Add-Line {
    param([string]$Line)
    $lines.Add($Line)
}

# ---------------------------------------------------------------------------
# Collect source files and parse declarations once.
# ---------------------------------------------------------------------------
$srcCsPaths = @(Sort-Ordinal @(Get-FilesUnder $srcRoot @('.cs')))
$srcTexts = @{}
$declPattern = '(?m)^[ \t]*(?<mods>(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|ref|new|file)\s+)*)(?<kind>interface|class|record(?:\s+(?:class|struct))?)\s+(?<name>[A-Za-z_]\w*)(?<generic><[^>{]*>)?(?<bal>[^{;]*)[{;]'
$declRx = New-Object System.Text.RegularExpressions.Regex($declPattern)
$ifaceMap = @{}
$typeDecls = New-Object System.Collections.ArrayList

foreach ($full in $srcCsPaths) {
    $text = [System.IO.File]::ReadAllText($full)
    $relSrc = Get-RelPath $srcRoot $full
    $srcTexts[$relSrc] = $text
    foreach ($m in $declRx.Matches($text)) {
        $kind = $m.Groups['kind'].Value
        $name = $m.Groups['name'].Value
        $mods = $m.Groups['mods'].Value
        $bases = @(Get-BaseList $m.Groups['bal'].Value)
        if ($kind -eq 'interface') {
            $ifaceMap[$name] = @{
                Path = $relSrc
                Bases = $bases
                Public = ($mods -match '\bpublic\b')
            }
        } else {
            [void]$typeDecls.Add([pscustomobject]@{
                Name = $name
                Kind = $kind
                Mods = $mods
                Bases = $bases
                RelSrc = $relSrc
            })
        }
    }
}

$srcRelSorted = @(Sort-Ordinal @($srcTexts.Keys))

function Find-SrcRel {
    param([string]$FileName)
    foreach ($rel in $srcRelSorted) {
        if ([System.IO.Path]::GetFileName($rel) -eq $FileName) {
            return $rel
        }
    }
    return $null
}

function Get-ExpandedInterfaces {
    param([string]$Start)
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($Start)
    $acc = New-Object System.Collections.ArrayList
    while ($queue.Count -gt 0) {
        $cur = $queue.Dequeue()
        if (-not $seen.Add($cur)) {
            continue
        }
        [void]$acc.Add($cur)
        if ($ifaceMap.ContainsKey($cur)) {
            foreach ($b in $ifaceMap[$cur].Bases) {
                if ($ifaceMap.ContainsKey($b)) {
                    $queue.Enqueue($b)
                }
            }
        }
    }
    return @($acc)
}

$implByIface = @{}
foreach ($ifaceName in @($ifaceMap.Keys)) {
    $implByIface[$ifaceName] = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
}
$expandedCache = @{}
foreach ($t in $typeDecls) {
    if ($t.Kind -eq 'interface') {
        continue
    }
    if ($t.Mods -match '\babstract\b' -or $t.Mods -match '\bstatic\b') {
        continue
    }
    foreach ($baseName in $t.Bases) {
        if (-not $ifaceMap.ContainsKey($baseName)) {
            continue
        }
        if (-not $expandedCache.ContainsKey($baseName)) {
            $expandedCache[$baseName] = @(Get-ExpandedInterfaces $baseName)
        }
        foreach ($implIface in $expandedCache[$baseName]) {
            [void]$implByIface[$implIface].Add($t.Name)
        }
    }
}

# ---------------------------------------------------------------------------
# Header and project file counts.
# ---------------------------------------------------------------------------
Add-Line '# Backseat Code Map'
Add-Line ''
Add-Line 'Generated by `scripts/gen-code-map.ps1`; do not edit by hand. Refresh after code or invariant changes with `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gen-code-map.ps1`; check freshness with `-Check`.'
Add-Line ''
Add-Line '## Project file counts'
Add-Line ''
Add-Line '| Project | .cs | .xaml | Total |'
Add-Line '| --- | ---: | ---: | ---: |'

$projectSpecs = New-Object System.Collections.ArrayList
$preferredProjects = @(
    @{ Name = 'Backseat.Core'; Root = $srcRoot },
    @{ Name = 'Backseat.Windows'; Root = $srcRoot },
    @{ Name = 'Backseat.Speech'; Root = $srcRoot },
    @{ Name = 'Backseat.MemCli'; Root = $srcRoot },
    @{ Name = 'Backseat.App'; Root = $srcRoot },
    @{ Name = 'Backseat.Core.Tests'; Root = $testsRoot },
    @{ Name = 'Backseat.Windows.Tests'; Root = $testsRoot },
    @{ Name = 'Backseat.App.Tests'; Root = $testsRoot }
)
$seenProjects = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
foreach ($spec in $preferredProjects) {
    $dir = Join-Path $spec.Root $spec.Name
    if (Test-Path -LiteralPath $dir) {
        [void]$projectSpecs.Add($spec)
        [void]$seenProjects.Add($spec.Name)
    }
}
foreach ($baseRoot in @($srcRoot, $testsRoot)) {
    foreach ($d in (Get-ChildItem -LiteralPath $baseRoot -Directory)) {
        if ($excludedDirNames.Contains($d.Name)) {
            continue
        }
        if (-not $seenProjects.Contains($d.Name)) {
            [void]$projectSpecs.Add(@{ Name = $d.Name; Root = $baseRoot })
            [void]$seenProjects.Add($d.Name)
        }
    }
}
foreach ($spec in $projectSpecs) {
    $dir = Join-Path $spec.Root $spec.Name
    $all = @(Get-FilesUnder $dir @('.cs', '.xaml'))
    $csCount = @($all | Where-Object { [System.IO.Path]::GetExtension($_) -eq '.cs' }).Count
    $xamlCount = @($all | Where-Object { [System.IO.Path]::GetExtension($_) -eq '.xaml' }).Count
    Add-Line ("| {0} | {1} | {2} | {3} |" -f $spec.Name, $csCount, $xamlCount, ($csCount + $xamlCount))
}
Add-Line ''

# ---------------------------------------------------------------------------
# Section 1: Interfaces -> concrete implementations.
# ---------------------------------------------------------------------------
Add-Line '## 1. Interfaces -> Implementations'
Add-Line ''
Add-Line 'Public interfaces in `dotnet/src` with at least one concrete non-abstract implementation (paths relative to `dotnet/src`; transitive interface inheritance included):'

$publicImplIfaces = New-Object System.Collections.ArrayList
$internalIfaces = New-Object System.Collections.ArrayList
$publicNoImpl = New-Object System.Collections.ArrayList
foreach ($ifaceName in @(Get-UniqueSorted @($ifaceMap.Keys))) {
    $info = $ifaceMap[$ifaceName]
    if (-not $info.Public) {
        [void]$internalIfaces.Add($ifaceName)
        continue
    }
    if ($implByIface[$ifaceName].Count -eq 0) {
        [void]$publicNoImpl.Add($ifaceName)
        continue
    }
    [void]$publicImplIfaces.Add($ifaceName)
}
foreach ($ifaceName in $publicImplIfaces) {
    $impls = @(Get-UniqueSorted @($implByIface[$ifaceName]))
    $implText = ($impls | ForEach-Object { Wrap-Code $_ }) -join ', '
    Add-Line ("- {0} ({1}): {2}" -f (Wrap-Code $ifaceName), (Wrap-Code $ifaceMap[$ifaceName].Path), $implText)
}
$skippedNotes = New-Object System.Collections.ArrayList
if ($internalIfaces.Count -gt 0) {
    $names = ($internalIfaces | ForEach-Object { Wrap-Code $_ }) -join ', '
    [void]$skippedNotes.Add("internal-only helper: $names")
}
if ($publicNoImpl.Count -gt 0) {
    $names = ($publicNoImpl | ForEach-Object { Wrap-Code $_ }) -join ', '
    [void]$skippedNotes.Add("no src implementation: $names")
}
if ($skippedNotes.Count -gt 0) {
    Add-Line ("_Skipped: {0}._" -f ($skippedNotes -join '; '))
}
Add-Line ''

# ---------------------------------------------------------------------------
# Section 2: Composition root and ViewModel construction tree.
# ---------------------------------------------------------------------------
$explicitKeyNames = @(
    'AppHost', 'AppHostDependencies', 'CopilotOrchestrator', 'SettingsServiceAdapter',
    'StartupCoordinator', 'ShellViewModel', 'LiveViewModel', 'CompanionViewModel',
    'SettingsViewModel', 'ProfileManagerViewModel', 'CharacterViewModel',
    'GearViewModel', 'QuickAddGameViewModel', 'TrustedResourceLinksViewModel',
    'ControllerRecorderViewModel'
)
$leafPattern = '(Item|Row|Chip|Field|Section|Group|Tab|Bullet|Entry|Card|Pill|Option|Menu|MenuItem|Node|SearchResult|Highlight|Form)ViewModel$|^(Attachment|TurnItem|ToolStep)ViewModel$'

$keyInfoByName = @{}
$keyCandidates = New-Object System.Collections.ArrayList
foreach ($t in $typeDecls) {
    if ($t.Kind -eq 'interface') {
        continue
    }
    if ($t.Mods -match '\babstract\b' -or $t.Mods -match '\bstatic\b') {
        continue
    }
    $isExplicit = $explicitKeyNames -contains $t.Name
    $isAppVm = ($t.RelSrc -like 'Backseat.App/*') -and ($t.Name -match '(ViewModel|Coordinator|Controller)$') -and ($t.Mods -match '\bpublic\b')
    if ($isExplicit -or $isAppVm) {
        [void]$keyCandidates.Add($t)
    }
}
foreach ($t in $keyCandidates) {
    $fileName = [System.IO.Path]::GetFileName($t.RelSrc)
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($t.RelSrc)
    $preferred = ($baseName -eq $t.Name)
    if (-not $keyInfoByName.ContainsKey($t.Name)) {
        $keyInfoByName[$t.Name] = $t
    } elseif ($preferred -and ([System.IO.Path]::GetFileNameWithoutExtension($keyInfoByName[$t.Name].RelSrc) -ne $t.Name)) {
        $keyInfoByName[$t.Name] = $t
    }
}

$mainInfos = New-Object System.Collections.ArrayList
$leafInfos = New-Object System.Collections.ArrayList
$appHostDepsInfo = $null
foreach ($name in @($keyInfoByName.Keys)) {
    $info = $keyInfoByName[$name]
    if ($name -eq 'AppHostDependencies') {
        $appHostDepsInfo = $info
    } elseif ($name -match $leafPattern) {
        [void]$leafInfos.Add($info)
    } else {
        [void]$mainInfos.Add($info)
    }
}
# Sort leaf infos by name (ordinal) without relying on culture-sensitive Sort-Object.
$leafNameKeys = @()
foreach ($info in $leafInfos) {
    $leafNameKeys += ($info.Name + "|" + $info.RelSrc)
}
$leafKeyToInfo = @{}
foreach ($info in $leafInfos) {
    $leafKeyToInfo[$info.Name + "|" + $info.RelSrc] = $info
}
$leafNameKeys = @(Sort-Ordinal $leafNameKeys)
$leafInfosSorted = New-Object System.Collections.ArrayList
foreach ($k in $leafNameKeys) {
    [void]$leafInfosSorted.Add($leafKeyToInfo[$k])
}

$ctorCache = @{}
function Get-CachedCtor {
    param([string]$TypeName, [string]$RelSrc)
    if (-not $ctorCache.ContainsKey($TypeName)) {
        $text = $srcTexts[$RelSrc]
        $ctorCache[$TypeName] = Get-PublicConstructorTypes $text $TypeName
    }
    return $ctorCache[$TypeName]
}

Add-Line '## 2. Composition Root & ViewModel Construction Tree'
Add-Line ''
Add-Line 'Entry: `CompositionRoot.Create*` -> `AppHost`. Constructor signatures list parameter types only (defaults and names omitted). Paths shown only when a type is not in `Backseat.App/ViewModels/<Type>.cs`.'
Add-Line ''
Add-Line '### Constructor dependencies'
Add-Line ''

if ($null -ne $appHostDepsInfo) {
    $ahdText = $srcTexts[$appHostDepsInfo.RelSrc]
    $ahdBody = ""
    if ($null -ne $ahdText) {
        $m = [regex]::Match($ahdText, '(?s)\bclass\s+AppHostDependencies\b[^{]*\{(?<body>.*?)\r?\n\}')
        if ($m.Success) {
            $ahdBody = $m.Groups['body'].Value
        }
    }
    $seamNames = New-Object System.Collections.ArrayList
    foreach ($sm in [regex]::Matches($ahdBody, 'public\s+[^;{]+?\s+(?<name>\w+)\s*\{\s*get;\s*init;\s*\}')) {
        [void]$seamNames.Add($sm.Groups['name'].Value)
    }
    Add-Line ("- {0} seams ({1} init properties, {2}): {3}" -f (Wrap-Code 'AppHostDependencies'), $seamNames.Count, (Wrap-Code $appHostDepsInfo.RelSrc), ($seamNames -join ', '))
}

$mainOrder = @(
    'AppHost', 'CopilotOrchestrator', 'SettingsServiceAdapter', 'StartupCoordinator',
    'ShellViewModel', 'LiveViewModel', 'CompanionViewModel', 'SettingsViewModel',
    'ProfileManagerViewModel', 'CharacterViewModel', 'GearViewModel',
    'QuickAddGameViewModel', 'TrustedResourceLinksViewModel', 'ControllerRecorderViewModel'
)
$mainByName = @{}
foreach ($info in $mainInfos) {
    $mainByName[$info.Name] = $info
}
$orderedMain = New-Object System.Collections.ArrayList
foreach ($n in $mainOrder) {
    if ($mainByName.ContainsKey($n)) {
        [void]$orderedMain.Add($mainByName[$n])
        $mainByName.Remove($n)
    }
}
foreach ($n in @(Get-UniqueSorted @($mainByName.Keys))) {
    [void]$orderedMain.Add($mainByName[$n])
}
foreach ($info in $orderedMain) {
    $ctorTypes = Get-CachedCtor $info.Name $info.RelSrc
    if ($null -eq $ctorTypes) {
        $sig = $info.Name + '()'
    } else {
        $sig = $info.Name + '(' + (@($ctorTypes) -join ', ') + ')'
    }
    $expectedPath = 'Backseat.App/ViewModels/' + $info.Name + '.cs'
    if ($info.RelSrc -eq $expectedPath) {
        Add-Line ("- {0}" -f (Wrap-Code $sig))
    } else {
        Add-Line ("- {0} [{1}]" -f (Wrap-Code $sig), $info.RelSrc)
    }
}

if ($leafInfosSorted.Count -gt 0) {
    Add-Line ''
    Add-Line '### Leaf / row ViewModel constructors'
    Add-Line ''
    $leafByFile = @{}
    $leafFileNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    foreach ($info in $leafInfosSorted) {
        $fname = [System.IO.Path]::GetFileName($info.RelSrc)
        if ($info.RelSrc -notlike 'Backseat.App/ViewModels/*') {
            $fname = $info.RelSrc
        }
        if (-not $leafByFile.ContainsKey($fname)) {
            $leafByFile[$fname] = New-Object System.Collections.ArrayList
            [void]$leafFileNames.Add($fname)
        }
        [void]$leafByFile[$fname].Add($info)
    }
    foreach ($fname in @(Get-UniqueSorted @($leafFileNames))) {
        $entries = New-Object System.Collections.ArrayList
        foreach ($info in $leafByFile[$fname]) {
            $ctorTypes = Get-CachedCtor $info.Name $info.RelSrc
            if ($null -eq $ctorTypes) {
                $sig = $info.Name + '()'
            } else {
                $sig = $info.Name + '(' + (@($ctorTypes) -join ', ') + ')'
            }
            [void]$entries.Add((Wrap-Code $sig))
        }
        Add-Line ("- {0}: {1}" -f (Wrap-Code $fname), ($entries -join ', '))
    }
}

# Direct raw construction edges among main composition types, attributed to the
# nearest preceding top-level class declaration in each source file.
$ownerNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
foreach ($info in $mainInfos) {
    [void]$ownerNames.Add($info.Name)
}
$compositionRootInfo = $null
foreach ($t in $typeDecls) {
    if ($t.Name -eq 'CompositionRoot' -and $t.Kind -ne 'interface') {
        $compositionRootInfo = $t
        break
    }
}
if ($null -ne $compositionRootInfo) {
    [void]$ownerNames.Add('CompositionRoot')
}
$targetNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
foreach ($n in @($ownerNames)) {
    if ($n -ne 'CompositionRoot') {
        [void]$targetNames.Add($n)
    }
}
$ownerFilesSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
foreach ($info in $mainInfos) {
    [void]$ownerFilesSet.Add($info.RelSrc)
}
if ($null -ne $compositionRootInfo) {
    [void]$ownerFilesSet.Add($compositionRootInfo.RelSrc)
}
$escapedTargets = @(Sort-Ordinal @($targetNames | ForEach-Object { [regex]::Escape($_) }))
$newRx = New-Object System.Text.RegularExpressions.Regex('\bnew\s+(?<target>' + ($escapedTargets -join '|') + ')\s*\(')
$edges = @{}
foreach ($relSrc in @(Get-UniqueSorted @($ownerFilesSet))) {
    $text = $srcTexts[$relSrc]
    if ($null -eq $text) {
        continue
    }
    $fileLines = [System.IO.File]::ReadAllLines((Join-Path $srcRoot ($relSrc.Replace('/', '\'))))
    $topDecls = New-Object System.Collections.ArrayList
    for ($i = 0; $i -lt $fileLines.Length; $i++) {
        $dm = [regex]::Match($fileLines[$i], '^(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|new|file)\s+)*(?:class|record(?:\s+(?:class|struct))?)\s+([A-Za-z_]\w*)')
        if ($dm.Success) {
            [void]$topDecls.Add([pscustomobject]@{ Line = ($i + 1); Name = $dm.Groups[1].Value })
        }
    }
    foreach ($m in $newRx.Matches($text)) {
        $before = $text.Substring(0, $m.Index)
        $lineNo = ($before -split "`n").Count
        $lineText = $fileLines[$lineNo - 1]
        $trimmed = $lineText.TrimStart()
        if ($trimmed.StartsWith('//') -or $trimmed.StartsWith('*') -or $trimmed.StartsWith('/*')) {
            continue
        }
        $currentOwner = $null
        foreach ($decl in $topDecls) {
            if ($decl.Line -le $lineNo) {
                $currentOwner = $decl.Name
            } else {
                break
            }
        }
        if ($null -eq $currentOwner -or -not $ownerNames.Contains($currentOwner)) {
            continue
        }
        $target = $m.Groups['target'].Value
        if ($target -eq $currentOwner -or -not $targetNames.Contains($target)) {
            continue
        }
        if (-not $edges.ContainsKey($currentOwner)) {
            $edges[$currentOwner] = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        }
        [void]$edges[$currentOwner].Add($target)
    }
}
$reverseEdges = @{}
foreach ($owner in @($edges.Keys)) {
    foreach ($target in @($edges[$owner])) {
        if (-not $reverseEdges.ContainsKey($target)) {
            $reverseEdges[$target] = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        }
        [void]$reverseEdges[$target].Add($owner)
    }
}
Add-Line ''
Add-Line '### Ownership (`Constructed by:`)'
Add-Line ''
Add-Line 'Each line reads: constructed type <- owner type that calls `new`.'
foreach ($target in @(Get-UniqueSorted @($reverseEdges.Keys))) {
    $owners = @(Get-UniqueSorted @($reverseEdges[$target]))
    $ownerText = ($owners | ForEach-Object { Wrap-Code $_ }) -join ', '
    Add-Line ("- {0} <- {1}" -f (Wrap-Code $target), $ownerText)
}
Add-Line ''

# ---------------------------------------------------------------------------
# Section 3: Config and hot-reload pipeline.
# ---------------------------------------------------------------------------
Add-Line '## 3. Config & Hot-Reload Pipeline'
Add-Line ''

$configModelsRel = Find-SrcRel 'ConfigModels.cs'
$configServiceRel = Find-SrcRel 'ConfigService.cs'
$configModelsText = if ($null -ne $configModelsRel) { $srcTexts[$configModelsRel] } else { "" }
$appConfigProps = New-Object System.Collections.ArrayList
if ($configModelsText -ne "") {
    $appConfigMatch = [regex]::Match($configModelsText, '(?s)\bclass\s+AppConfig\b[^{]*\{(?<body>.*?)\r?\n\}')
    if ($appConfigMatch.Success) {
        foreach ($pm in [regex]::Matches($appConfigMatch.Groups['body'].Value, '(?m)^[ \t]*public\s+(?<type>[^;{}\r\n]+?)\s+(?<name>\w+)\s*\{\s*get;\s*set;\s*\}')) {
            [void]$appConfigProps.Add(@{ Type = $pm.Groups['type'].Value.Trim(); Name = $pm.Groups['name'].Value })
        }
    }
}

$configServiceText = if ($null -ne $configServiceRel) { $srcTexts[$configServiceRel] } else { "" }
$hotReloadCount = 0
$restartCount = 0
if ($configServiceText -ne "") {
    $hm = [regex]::Match($configServiceText, '(?s)\bHotReloadableKeys\s*=\s*new[^{]*\{(?<body>.*?)\}\s*;')
    if ($hm.Success) {
        $hotReloadCount = [regex]::Matches($hm.Groups['body'].Value, '"([^"]+)"').Count
    }
    $rm = [regex]::Match($configServiceText, '(?s)\bRestartCanonicalOrder\s*=\s*\[(?<body>.*?)\]\s*;')
    if ($rm.Success) {
        $restartCount = [regex]::Matches($rm.Groups['body'].Value, '"([^"]+)"').Count
    }
}

$pipelineSpecs = @(
    @{ Label = 'ConfigModels'; File = 'ConfigModels.cs'; Role = 'typed AppConfig sections and model classes' },
    @{ Label = 'ConfigDtos'; File = 'ConfigDtos.cs'; Role = 'view and patch DTOs' },
    @{ Label = 'ConfigLoader'; File = 'ConfigLoader.cs'; Role = 'load TOML and seed from config.example.toml' },
    @{ Label = 'ConfigValidator'; File = 'ConfigValidator.cs'; Role = 'validate values and cross-field rules' },
    @{ Label = 'ConfigService'; File = 'ConfigService.cs'; Role = 'atomic patch, comment preservation, hot reload' },
    @{ Label = 'ConfigDefaultsCatalog'; File = 'ConfigDefaultsCatalog.cs'; Role = 'default reset snapshots' },
    @{ Label = 'SettingsServiceAdapter'; File = 'SettingsServiceAdapter.cs'; Role = 'reload side effects and warmup' },
    @{ Label = 'TomlConfigCodec'; File = 'TomlConfigCodec.cs'; Role = 'format and comment preserving TOML parse/write' }
)
foreach ($spec in $pipelineSpecs) {
    $rel = Find-SrcRel $spec.File
    $display = if ($null -ne $rel) { 'dotnet/src/' + $rel } else { '(not found)' }
    Add-Line ("- {0} ({1}): {2}" -f (Wrap-Code $spec.Label), (Wrap-Code $display), $spec.Role)
}

$exampleFull = Join-Path $root 'config.example.toml'
$exampleText = if (Test-Path -LiteralPath $exampleFull) { [System.IO.File]::ReadAllText($exampleFull) } else { "" }
$exampleLines = if (Test-Path -LiteralPath $exampleFull) { [System.IO.File]::ReadAllLines($exampleFull) } else { @() }
$exampleHashCount = if ($exampleText -eq "") { 0 } else { $exampleText.Split([char]'#').Length - 1 }
$exampleCommentLines = @($exampleLines | Where-Object { $_.IndexOf('#') -ge 0 }).Count
$exampleTotalLines = $exampleLines.Length
Add-Line ("- {0} ({1}): {2} lines, {3} lines containing {4}, {5} {4} characters" -f (Wrap-Code 'config.example.toml'), (Wrap-Code 'config.example.toml'), $exampleTotalLines, $exampleCommentLines, (Wrap-Code '#'), $exampleHashCount)
if ($appConfigProps.Count -gt 0) {
    $propText = ($appConfigProps | ForEach-Object { (Wrap-Code $_.Name) + ' (' + (Wrap-Code $_.Type) + ')' }) -join ', '
    Add-Line ("- {0} top-level properties: {1}" -f (Wrap-Code 'AppConfig'), $propText)
}
Add-Line ("- Hot reload ({0}): {1} hot-reloadable keys, {2} restart-required keys (lists live in source)." -f (Wrap-Code 'ConfigService'), $hotReloadCount, $restartCount)
Add-Line ''

# ---------------------------------------------------------------------------
# Section 4: Auto-scanned fragile test invariants.
# ---------------------------------------------------------------------------
$testCsPaths = @(Sort-Ordinal @(Get-FilesUnder $testsRoot @('.cs')))
$exampleAssertFiles = New-Object System.Collections.ArrayList
$literalExpectations = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)

foreach ($testFull in $testCsPaths) {
    $text = [System.IO.File]::ReadAllText($testFull)
    if ($text.IndexOf("'#'") -lt 0) {
        continue
    }
    if ($text.IndexOf('ExampleConfigPath') -lt 0 -and $text.IndexOf('config.example.toml') -lt 0) {
        continue
    }
    $tLines = [System.IO.File]::ReadAllLines($testFull)
    $blocks = @(Get-TestBlocks $tLines)
    $assertBlocks = New-Object System.Collections.ArrayList
    foreach ($block in $blocks) {
        $blockSlice = if ($block.End -ge $block.Start) { $tLines[$block.Start..$block.End] -join "`n" } else { "" }
        if ($blockSlice.IndexOf('ExampleConfigPath') -lt 0 -and $blockSlice.IndexOf('config.example.toml') -lt 0) {
            continue
        }
        $assertLines = New-Object System.Collections.ArrayList
        for ($i = $block.Start; $i -le $block.End; $i++) {
            $ln = $tLines[$i]
            if ($ln -match '\bAssert\.' -and $ln.IndexOf("'#'") -ge 0 -and $ln -match '\.Count\(') {
                [void]$assertLines.Add($i + 1)
                $lm = [regex]::Match($ln, 'Assert\.Equal\(\s*(\d+)\s*,')
                if ($lm.Success) {
                    [void]$literalExpectations.Add($lm.Groups[1].Value)
                }
            }
        }
        if ($assertLines.Count -gt 0) {
            [void]$assertBlocks.Add(@{ Method = $block.Method; Lines = @($assertLines) })
        }
    }
    if ($assertBlocks.Count -gt 0) {
        $relRepo = Get-RelPath $root $testFull
        [void]$exampleAssertFiles.Add(@{ Rel = $relRepo; Blocks = $assertBlocks })
    }
}

Add-Line '## 4. Fragile Test Invariants (auto-scanned)'
Add-Line ''
$literalText = if ($literalExpectations.Count -gt 0) { (@(Get-UniqueSorted @($literalExpectations))) -join ', ' } else { '(none)' }
$countExpr = Wrap-Code "text.Count(c => c == '#')"
Add-Line ("- {0}: {1} lines containing {2}, {3} {2} characters, {4} total lines. Tests count {5}; literal expectations found: {6}. Files asserting this count:" -f (Wrap-Code 'config.example.toml'), $exampleCommentLines, (Wrap-Code '#'), $exampleHashCount, $exampleTotalLines, $countExpr, $literalText)
foreach ($entry in $exampleAssertFiles) {
    $details = New-Object System.Collections.ArrayList
    foreach ($block in $entry.Blocks) {
        $rangeText = Format-LineRanges @($block.Lines)
        if ($block.Method -ne "") {
            [void]$details.Add(("{0} ({1})" -f $rangeText, $block.Method))
        } else {
            [void]$details.Add($rangeText)
        }
    }
    Add-Line ("  - {0}: {1}" -f (Wrap-Code $entry.Rel), ($details -join '; '))
}

$liveViewFull = $null
$chimeTestFull = $null
foreach ($testFull in $testCsPaths) {
    $base = [System.IO.Path]::GetFileName($testFull)
    if ($base -eq 'LiveViewStaTests.cs') {
        $liveViewFull = $testFull
    } elseif ($base -eq 'ChimeSynthTests.cs') {
        $chimeTestFull = $testFull
    }
}
if ($null -ne $liveViewFull) {
    $liveRel = Get-RelPath $root $liveViewFull
    $lvLines = [System.IO.File]::ReadAllLines($liveViewFull)
    $lvBlocks = @(Get-TestBlocks $lvLines)
    for ($i = 0; $i -lt $lvLines.Length; $i++) {
        $lm = [regex]::Match($lvLines[$i], 'Assert\.Equal\(\s*(?<n>\d+)\s*,\s*CountVisibleInteractiveControls\(view\)\s*\)')
        if (-not $lm.Success) {
            continue
        }
        $block = $null
        foreach ($b in $lvBlocks) {
            if ($i -ge $b.Start -and $i -le $b.End) {
                $block = $b
                break
            }
        }
        $state = 'resting/idle'
        $method = ''
        if ($null -ne $block) {
            $method = $block.Method
            $before = if ($i -gt $block.Start) { $lvLines[$block.Start..($i - 1)] -join "`n" } else { "" }
            if ($before -match 'ConversationActive\s*=\s*true') {
                $state = 'conversation-active'
            }
        }
        $loc = $liveRel + ':' + ($i + 1)
        if ($method -ne "") {
            Add-Line ("- Visible interactive controls ({0}): {1} at {2} ({3})." -f $state, (Wrap-Code $lm.Groups['n'].Value), (Wrap-Code $loc), (Wrap-Code $method))
        } else {
            Add-Line ("- Visible interactive controls ({0}): {1} at {2}." -f $state, (Wrap-Code $lm.Groups['n'].Value), (Wrap-Code $loc))
        }
    }
}
if ($null -ne $chimeTestFull) {
    $chimeRel = Get-RelPath $root $chimeTestFull
    $ctLines = [System.IO.File]::ReadAllLines($chimeTestFull)
    $ctBlocks = @(Get-TestBlocks $ctLines)
    $chimeSrcRel = Find-SrcRel 'ChimeSynth.cs'
    $cueSpecsCount = 0
    if ($null -ne $chimeSrcRel) {
        $chimeSrcText = $srcTexts[$chimeSrcRel]
        $cm = [regex]::Match($chimeSrcText, '(?s)\bCueSpecs\s*=\s*new[^{]*\{(?<body>.*?)\}\s*;')
        if ($cm.Success) {
            $cueSpecsCount = [regex]::Matches($cm.Groups['body'].Value, '\["[^"]+"\]\s*=').Count
        }
    }
    for ($i = 0; $i -lt $ctLines.Length; $i++) {
        $ln = $ctLines[$i]
        if ($ln -notmatch 'ChimeSynth\.CueNames' -or $ln -notmatch '\bAssert\.') {
            continue
        }
        $block = $null
        foreach ($b in $ctBlocks) {
            if ($i -ge $b.Start -and $i -le $b.End) {
                $block = $b
                break
            }
        }
        $method = if ($null -ne $block) { $block.Method } else { '' }
        $expectedCueCount = 0
        if ($null -ne $block) {
            $blockText = $ctLines[$block.Start..$block.End] -join "`n"
            $expectedCueCount = [regex]::Matches($blockText, '\["[^"]+"\]\s*=').Count
        }
        $loc = $chimeRel + ':' + ($i + 1)
        $suffix = ''
        if ($method -ne "") {
            $suffix = ' (' + (Wrap-Code $method) + ')'
        }
        Add-Line ("- {0} parity asserted at {1}{2}: test cue count {3}, {4} cue count {5}." -f (Wrap-Code 'ChimeSynth.CueNames'), (Wrap-Code $loc), $suffix, $expectedCueCount, (Wrap-Code 'ChimeSynth.CueSpecs'), $cueSpecsCount)
    }
}
Add-Line ''

# ---------------------------------------------------------------------------
# Section 5: Compact source folder map.
# ---------------------------------------------------------------------------
Add-Line '## 5. Source Folder Map'
Add-Line ''
Add-Line 'Folders under `dotnet/src` (paths relative to `dotnet/src`), direct `.cs`/`.xaml` file counts, and up to 4 key files; remaining file count in parentheses.'
Add-Line ''

$keyFilePriority = @(
    'App', 'AppHost', 'CompositionRoot', 'Interfaces', 'ConfigModels', 'ConfigDtos',
    'ConfigLoader', 'ConfigValidator', 'ConfigService', 'ConfigDefaultsCatalog',
    'TomlConfigCodec', 'SettingsServiceAdapter', 'StartupCoordinator',
    'CopilotOrchestrator', 'ChimeSynth', 'ShellViewModel', 'LiveViewModel',
    'CompanionViewModel', 'SettingsViewModel', 'ProfileManagerViewModel',
    'CharacterViewModel', 'GearViewModel', 'MainWindow', 'LiveView', 'GuidesView',
    'CharacterView', 'SettingsView'
)
$priorityMap = @{}
for ($i = 0; $i -lt $keyFilePriority.Count; $i++) {
    $priorityMap[$keyFilePriority[$i]] = $i
}

$dirs = @(Get-DirectoriesUnder $srcRoot)
$dirKeys = New-Object System.Collections.ArrayList
$dirByKey = @{}
foreach ($dirPath in $dirs) {
    $dirPath = [string]$dirPath
    $relDir = Get-RelPath $srcRoot $dirPath
    $directFiles = @(Get-ChildItem -LiteralPath $dirPath -File | Where-Object { $_.Extension -eq '.cs' -or $_.Extension -eq '.xaml' })
    [void]$dirKeys.Add($relDir)
    $dirByKey[$relDir] = @{ Full = $dirPath; Files = $directFiles }
}
foreach ($relDir in @(Sort-Ordinal $dirKeys)) {
    $entry = $dirByKey[$relDir]
    $files = @($entry.Files)
    if ($files.Count -eq 0) {
        continue
    }
    $csCount = @($files | Where-Object { $_.Extension -eq '.cs' }).Count
    $xamlCount = @($files | Where-Object { $_.Extension -eq '.xaml' }).Count
    $total = $csCount + $xamlCount
    $keyed = New-Object System.Collections.ArrayList
    $fileByKey = @{}
    foreach ($f in $files) {
        $stem = $f.Name
        if ($stem.EndsWith('.xaml.cs', [System.StringComparison]::OrdinalIgnoreCase)) {
            $stem = $stem.Substring(0, $stem.Length - 8)
        } elseif ($stem.EndsWith('.xaml', [System.StringComparison]::OrdinalIgnoreCase)) {
            $stem = $stem.Substring(0, $stem.Length - 5)
        } elseif ($stem.EndsWith('.cs', [System.StringComparison]::OrdinalIgnoreCase)) {
            $stem = $stem.Substring(0, $stem.Length - 3)
        }
        $rank = 999
        if ($priorityMap.ContainsKey($stem)) {
            $rank = [int]$priorityMap[$stem]
        }
        $sortKey = $rank.ToString('D4') + '|' + $f.Name
        [void]$keyed.Add($sortKey)
        $fileByKey[$sortKey] = $f.Name
    }
    $sortedKeys = @(Sort-Ordinal $keyed)
    $keyNames = New-Object System.Collections.ArrayList
    $cap = 4
    for ($i = 0; $i -lt $sortedKeys.Count -and $i -lt $cap; $i++) {
        [void]$keyNames.Add($fileByKey[$sortedKeys[$i]])
    }
    $remaining = $files.Count - $keyNames.Count
    $fileWord = if ($total -eq 1) { 'file' } else { 'files' }
    $countText = if ($xamlCount -gt 0) { "$total $fileWord`: $csCount .cs, $xamlCount .xaml" } else { "$total $fileWord" }
    $line = "- " + (Wrap-Code $relDir) + " (" + $countText + "): " + ($keyNames -join ', ')
    if ($remaining -gt 0) {
        $line += " (+$remaining)"
    }
    Add-Line $line
}

$markdown = ($lines.ToArray() -join "`n") + "`n"
$byteCount = ([System.Text.UTF8Encoding]::new($false)).GetByteCount($markdown)
$outDir = Join-Path $root 'docs'
$outPath = Join-Path $outDir 'CODE_MAP.md'
$swElapsed = $Stopwatch.Elapsed.TotalSeconds.ToString('0.00', [System.Globalization.CultureInfo]::InvariantCulture)

if ($Check) {
    if (-not (Test-Path -LiteralPath $outPath)) {
        Write-Host ("STALE: docs/CODE_MAP.md is missing; expected {0} lines ({1} bytes). Run scripts/gen-code-map.ps1." -f $lines.Count, $byteCount)
        exit 1
    }
    $actual = [System.IO.File]::ReadAllText($outPath)
    $actualNormalized = $actual.Replace("`r`n", "`n").Replace("`r", "`n")
    if ([string]::Equals($actualNormalized, $markdown, [System.StringComparison]::Ordinal)) {
        Write-Host ("OK: docs/CODE_MAP.md is up to date ({0} lines, {1} bytes, {2}s)." -f $lines.Count, $byteCount, $swElapsed)
        exit 0
    }
    Write-Host ("STALE: docs/CODE_MAP.md does not match generated output ({0} lines, {1} bytes expected). Run scripts/gen-code-map.ps1." -f $lines.Count, $byteCount)
    exit 1
}

if (-not (Test-Path -LiteralPath $outDir)) {
    [void][System.IO.Directory]::CreateDirectory($outDir)
}
$utf8NoBom = New-Object System.Text.UTF8Encoding -ArgumentList $false
[System.IO.File]::WriteAllText($outPath, $markdown, $utf8NoBom)
Write-Host ("Wrote docs/CODE_MAP.md ({0} lines, {1} bytes) in {2}s." -f $lines.Count, $byteCount, $swElapsed)
exit 0
