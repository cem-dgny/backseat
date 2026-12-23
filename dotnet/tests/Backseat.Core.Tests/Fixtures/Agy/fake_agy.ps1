$ErrorActionPreference = 'Stop'

$Mode = 'normal'
$LogPath = ''
$SettingsArg = ''

for ($i = 0; $i -lt $args.Count; $i++) {
    switch ($args[$i]) {
        '-Mode' { $i++; $Mode = [string]$args[$i] }
        '-LogPath' { $i++; $LogPath = [string]$args[$i] }
        '--settings' { $i++; $SettingsArg = [string]$args[$i] }
    }
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8

$CompactReply = '{"current_goal":["Finish Act 3"],"recent_decisions":["Dropped Volcano"],"open_questions":[],"active_warnings":[]}'

function Emit($obj) {
    $json = $obj | ConvertTo-Json -Compress -Depth 20
    [Console]::Out.WriteLine($json)
    [Console]::Out.Flush()
}

function LogEntry($entry) {
    if ($LogPath) {
        $line = $entry | ConvertTo-Json -Compress -Depth 20
        [System.IO.File]::AppendAllText($LogPath, $line + "`n", $utf8)
    }
}

function EmitAgentDelta([string]$text) {
    Emit ([ordered]@{
        event = 'step_update'
        step_update = [ordered]@{
            step_type = 'agent_response'
            state = 'ACTIVE'
            text_delta = $text
        }
    })
}

function EmitTool([string]$stateValue, [string]$toolName) {
    Emit ([ordered]@{
        event = 'step_update'
        step_update = [ordered]@{
            step_type = 'tool'
            state = $stateValue
            tool_name = $toolName
        }
    })
}

function EmitResult($status, $err, $resp, $usage) {
    $res = [ordered]@{ status = $status }
    if ($null -ne $err) { $res['error'] = $err }
    if ($null -ne $resp) { $res['response'] = $resp }
    if ($null -ne $usage) { $res['usage'] = $usage }
    Emit ([ordered]@{
        event = 'result'
        result = $res
    })
}

if ($Mode -eq 'reject_input') {
    [Console]::Error.WriteLine('error: invalid model selection: --model conflicts with --effort=low')
    [Console]::Error.Flush()
    try {
        [Console]::OpenStandardInput().Close()
    } catch {
    }
    Start-Sleep -Milliseconds 500
    exit 1
}

Emit ([ordered]@{ event = 'init'; conversation_id = ('conv-' + $PID) })

$turn = 0
$compactAttempts = 0
while ($true) {
    $raw = [Console]::In.ReadLine()
    if ($null -eq $raw) { break }
    if ($raw.Trim().Length -eq 0) { continue }

    $data = $raw | ConvertFrom-Json
    $content = [string]$data.message.content
    $cmdLine = [Environment]::GetCommandLineArgs()
    LogEntry ([ordered]@{
        pid = $PID
        event = $data.event
        content = $content
        request = $data
        argv = @($cmdLine)
        cmdline = ($cmdLine -join "`n")
        env_probe = [string]$env:BACKSEAT_TEST_ENV
    })

    if ($content.Contains('[BACKSEAT COMPACTION REQUEST]')) {
        if ($Mode -eq 'compact_error') {
            EmitResult 'ERROR' 'compact boom' $null $null
            continue
        }
        if ($Mode -eq 'compact_timeout') {
            continue
        }
        if ($Mode -eq 'compact_cancel') {
            EmitAgentDelta 'partial '
            Start-Sleep -Seconds 30
            continue
        }
        if ($Mode -eq 'compact_late') {
            Start-Sleep -Milliseconds 350
            EmitAgentDelta $CompactReply.Substring(0, 12)
            EmitAgentDelta $CompactReply.Substring(12)
            EmitResult 'OK' $null $null $null
            continue
        }
        if ($Mode -eq 'compact_partial_hang') {
            EmitAgentDelta 'partial '
            Start-Sleep -Seconds 30
            continue
        }
        if ($Mode -eq 'compact_slow') {
            Start-Sleep -Milliseconds 400
            EmitAgentDelta $CompactReply.Substring(0, 12)
            EmitAgentDelta $CompactReply.Substring(12)
            EmitResult 'OK' $null $null $null
            continue
        }
        if ($Mode -eq 'compact_partial_late') {
            $compactAttempts = $compactAttempts + 1
            if ($compactAttempts -eq 1) {
                EmitAgentDelta 'partial '
                Start-Sleep -Milliseconds 350
            }
            EmitAgentDelta $CompactReply.Substring(0, 12)
            EmitAgentDelta $CompactReply.Substring(12)
            EmitResult 'OK' $null $null $null
            continue
        }
        if ($Mode -eq 'no_deltas') {
            EmitResult 'OK' $null $CompactReply $null
            continue
        }
        EmitAgentDelta $CompactReply.Substring(0, 12)
        EmitAgentDelta $CompactReply.Substring(12)
        EmitResult 'OK' $null $null $null
        continue
    }

    if ($content.Contains('[BACKSEAT SESSION SEED]')) {
        if ($Mode -eq 'prewarm_cancel') {
            Start-Sleep -Seconds 30
            continue
        }
        if ($Mode -eq 'prewarm_error') {
            EmitResult 'ERROR' 'seed boom' $null $null
            continue
        }
        EmitAgentDelta 'OK'
        EmitResult 'OK' $null $null $null
        continue
    }

    $turn = $turn + 1

    if ($Mode -eq 'context_matrix') {
        $res = [ordered]@{ status = 'OK' }
        if ($content.Contains('CASE_SNAKE_ALL')) {
            $res['model'] = '  gemini-4-neon-low  '
            $res['usage'] = [ordered]@{
                input_tokens = 100
                output_tokens = 20
                thinking_tokens = 7
                cache_read_tokens = 30
                cache_creation_tokens = 5
                total_tokens = 125
            }
        } elseif ($content.Contains('CASE_ALIASES_NO_TOTAL')) {
            $res['model'] = 'claude-sonnet-4'
            $res['usage'] = [ordered]@{
                inputTokens = 1000
                outputTokens = 200
                cache_read_input_tokens = 300
                cache_creation_input_tokens = 40
                thinkingTokens = 9
            }
        } elseif ($content.Contains('CASE_CAMEL_EXACT_WINDOW')) {
            $res['model'] = 'custom-model'
            $res['contextWindow'] = 500000
            $res['usage'] = [ordered]@{
                inputTokens = 11.9
                outputTokens = 4.2
                cacheReadTokens = 1
                cacheCreationTokens = 2
                thinkingTokens = 3
                totalTokens = 30.9
            }
        } elseif ($content.Contains('CASE_CONTEXT_WINDOW_SNAKE')) {
            $res['context_window'] = 123456
            $res['usage'] = [ordered]@{
                input_tokens = 5
                output_tokens = 1
            }
        } elseif ($content.Contains('CASE_USAGE_WINDOW_VARIANTS')) {
            $res['model'] = 'unknown-model-x'
            $res['usage'] = [ordered]@{
                input_tokens = 5
                output_tokens = 1
                context_window_tokens = 222222
            }
        } elseif ($content.Contains('CASE_USAGE_CAMEL_WINDOW')) {
            $res['usage'] = [ordered]@{
                inputTokens = 5
                outputTokens = 1
                contextWindowTokens = 333333
            }
        } elseif ($content.Contains('CASE_MODEL_USAGE_SUM')) {
            $res['modelUsage'] = [ordered]@{
                'claude-sonnet-4' = [ordered]@{
                    inputTokens = 100
                    outputTokens = 10
                    cacheReadTokens = 20
                    totalTokens = 130
                    contextWindow = 200000
                }
                'gemini-4-neon-low' = [ordered]@{
                    inputTokens = 50
                    outputTokens = 5
                    thinkingTokens = 2
                    cacheCreationTokens = 4
                    totalTokens = 59
                    contextWindow = 1048576
                }
            }
        } elseif ($content.Contains('CASE_MODEL_USAGE_FIRST_WINDOW')) {
            $res['modelUsage'] = [ordered]@{
                'claude-opus-4' = [ordered]@{
                    inputTokens = 10
                    outputTokens = 5
                    totalTokens = 15
                    contextWindow = 400000
                }
                'gpt-4o' = [ordered]@{
                    inputTokens = 1
                    outputTokens = 1
                    totalTokens = 2
                    contextWindow = 128000
                }
            }
        } elseif ($content.Contains('CASE_MODEL_USAGE_EXACT_WINDOW_LABEL')) {
            $res['modelUsage'] = [ordered]@{
                'helper-model' = [ordered]@{
                    inputTokens = 5
                }
                'primary-model' = [ordered]@{
                    contextWindow = 1048576
                }
            }
        } elseif ($content.Contains('CASE_USAGE_ONLY_TOTAL')) {
            $res['usage'] = [ordered]@{ total_tokens = 42 }
        } elseif ($content.Contains('CASE_NEGATIVE_AND_ZERO')) {
            $res['usage'] = [ordered]@{
                input_tokens = -5
                output_tokens = 0
                cache_read_tokens = 10.9
            }
        } elseif ($content.Contains('CASE_WINDOW_ONLY')) {
            $res['model'] = 'custom-z'
            $res['contextWindow'] = 64000
        } elseif ($content.Contains('CASE_UNKNOWN_MODEL')) {
            $res['model'] = '  mystery-model  '
            $res['usage'] = [ordered]@{ input_tokens = 10 }
        } elseif ($content.Contains('CASE_ERROR_USAGE')) {
            $res['status'] = 'ERROR'
            $res['error'] = 'boom'
            $res['contextWindow'] = 55555
            $res['usage'] = [ordered]@{ input_tokens = 10; total_tokens = 10 }
        } elseif ($content.Contains('CASE_NON_OBJECT')) {
            Emit ([ordered]@{ event = 'result'; result = 'not-an-object' })
            continue
        } elseif ($content.Contains('CASE_NO_USAGE')) {
            $res['model'] = 'gemini-4-neon-low'
        } elseif ($content.Contains('CASE_SLOW_HANG')) {
            EmitAgentDelta 'partial '
            Start-Sleep -Seconds 30
            continue
        } elseif ($content.Contains('CASE_EXIT_AFTER')) {
            $res['model'] = 'gemini-4-neon-low'
            $res['usage'] = [ordered]@{
                input_tokens = 7
                output_tokens = 1
                total_tokens = 8
            }
            Emit ([ordered]@{ event = 'result'; result = $res })
            break
        }

        Emit ([ordered]@{ event = 'result'; result = $res })
        continue
    }

    if ($Mode -eq 'error') {
        EmitResult 'ERROR' 'boom' $null $null
        continue
    }

    if ($Mode -eq 'check_images') {
        $paths = @()
        foreach ($line in $content -split "`n") {
            if ($line.StartsWith('- ')) {
                $paths += $line.Substring(2).Trim()
            }
        }
        $results = @()
        foreach ($path in $paths) {
            try {
                $len = [System.IO.File]::ReadAllBytes($path).Length
                $results += ('exists:' + $len)
            } catch {
                $results += 'missing'
            }
        }
        EmitAgentDelta ($results -join ',')
        EmitResult 'OK' $null $null $null
        continue
    }

    if ($Mode -eq 'tools') {
        if ($content.Contains('TWO')) {
            EmitTool 'ACTIVE' 'write_file'
            EmitTool 'DONE' 'write_file'
            EmitTool 'ACTIVE' 'write_file'
            EmitTool 'DONE' 'write_file'
        }
        EmitAgentDelta 'Saved '
        $usage = [ordered]@{ input_tokens = 5; output_tokens = 4; total_tokens = 9 }
        if ($content.Contains('TWO')) {
            $usage = [ordered]@{ input_tokens = 20; output_tokens = 4; total_tokens = 24 }
        }
        EmitResult 'OK' $null $null $usage
        continue
    }

    if ($Mode -eq 'stderr_flood') {
        $block = (('w' * 1023) + "`n") * 64
        for ($n = 0; $n -lt 4; $n++) {
            [Console]::Error.Write($block)
        }
        [Console]::Error.Flush()
    }

    if ($Mode -eq 'big_line') {
        Emit ([ordered]@{
            event = 'step_update'
            step_update = [ordered]@{
                step_type = 'tool_result'
                text_delta = ('x' * 100000)
            }
        })
    }

    if ($Mode -eq 'hang') {
        [Console]::Error.WriteLine('fatal: model quota exceeded')
        [Console]::Error.Flush()
        Start-Sleep -Seconds 30
        continue
    }

    if ($Mode -eq 'slow') {
        if (-not $content.Contains('AFTER_CANCEL')) {
            EmitAgentDelta 'first '
            Start-Sleep -Seconds 5
            EmitAgentDelta 'second'
            EmitResult 'OK' $null $null $null
            continue
        }
    }

    if ($Mode -eq 'integration') {
        $leaf = Split-Path -Leaf $SettingsArg
        $sid = $leaf.Substring('agy-settings-'.Length)
        $sid = $sid.Substring(0, $sid.Length - '.json'.Length)
        $backseatDir = Split-Path -Parent $SettingsArg
        $workdir = Split-Path -Parent $backseatDir
        $shim = Join-Path $backseatDir ('bin\backseat-mem-' + $sid + '.cmd')
        $inbox = Join-Path $backseatDir 'inbox'
        $opPath = Join-Path $inbox 'op-1.json'
        $opJson = '{"ops":[{"op":"gear.set","slot":"Weapon","item":{"item_class":"Wands","rarity":"Rare","name":"Brimstone Weaver","base":"Withered Wand","implicits":[],"mods":["98% increased Chaos Damage"]}}]}'
        [System.IO.File]::WriteAllText($opPath, $opJson, $utf8)
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $env:COMSPEC
        if (-not $psi.FileName) { $psi.FileName = 'cmd.exe' }
        $psi.Arguments = '/d /s /c ""' + $shim + '" apply "' + $opPath + '""'
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.CreateNoWindow = $true
        $proc = [System.Diagnostics.Process]::Start($psi)
        $out = $proc.StandardOutput.ReadToEnd()
        $err = $proc.StandardError.ReadToEnd()
        $proc.WaitForExit()
        $rc = $proc.ExitCode
        EmitTool 'ACTIVE' 'run_command'
        EmitTool 'DONE' 'run_command'
        EmitAgentDelta ('RC=' + $rc + ' OUT=' + $out.Trim() + ' ERR=' + $err.Trim())
        $usage = [ordered]@{ input_tokens = 11; output_tokens = 7; total_tokens = 18 }
        EmitResult 'OK' $null $null $usage
        continue
    }

    if ($content.Contains('NO_DELTAS')) {
        EmitResult 'OK' $null ('fallback-' + $turn) $null
        continue
    }

    [Console]::Out.WriteLine('not json at all')
    [Console]::Out.WriteLine('')
    Emit ([ordered]@{ event = 'nonsense'; foo = 'bar' })
    Emit ([ordered]@{
        event = 'step_update'
        step_update = [ordered]@{
            step_type = 'thinking'
            text_delta = 'ignored'
        }
    })
    EmitAgentDelta ('Hello ' + $turn + ' ')
    EmitAgentDelta 'world'
    EmitResult 'OK' $null $null $null
}
