$ErrorActionPreference = 'Stop'

$LogPath = ''
$Mode = ''
$OpFile = ''

for ($i = 0; $i -lt $args.Count; $i++) {
    switch ($args[$i]) {
        '-LogPath' { $i++; $LogPath = [string]$args[$i] }
        '-Mode' { $i++; $Mode = [string]$args[$i] }
        '-OpFile' { $i++; $OpFile = [string]$args[$i] }
    }
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
$entry = [ordered]@{
    mode = $Mode
    op_file = $OpFile
    mem_url = [string]$env:BACKSEAT_MEM_URL
    mem_token = [string]$env:BACKSEAT_MEM_TOKEN
    session_id = [string]$env:BACKSEAT_SESSION_ID
    profile = [string]$env:BACKSEAT_PROFILE
    inbox = [string]$env:BACKSEAT_INBOX
}
if ($OpFile -and (Test-Path -LiteralPath $OpFile)) {
    $entry['payload'] = [System.IO.File]::ReadAllText($OpFile, $utf8)
}

if ($LogPath) {
    [System.IO.File]::AppendAllText(
        $LogPath,
        (($entry | ConvertTo-Json -Compress -Depth 10) + "`n"),
        $utf8)
}

[Console]::OutputEncoding = $utf8
[Console]::Out.WriteLine('{"ok":true,"rev":5,"summary":"Updated Weapon -> Brimstone Weaver"}')
[Console]::Out.Flush()
