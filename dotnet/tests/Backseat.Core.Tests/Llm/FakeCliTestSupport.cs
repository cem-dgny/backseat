using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;

namespace Backseat.Core.Tests.Llm;

internal sealed class FakeCliScript
{
    public required string CmdPath { get; init; }

    public required string ScriptPath { get; init; }

    public required string LogPath { get; init; }

    public List<JsonElement> ReadLog() => FakeCliTestSupport.ReadLog(LogPath);

    public Task<JsonElement> WaitForLogAsync(
        Func<JsonElement, bool> predicate,
        int timeoutMs = 15000)
        => FakeCliTestSupport.WaitForLogAsync(LogPath, predicate, timeoutMs);
}

internal static class FakeCliTestSupport
{
    public static FakeCliScript Create(
        TempDirectory temp,
        string name,
        string cli,
        string mode,
        bool rawParentCommand = false,
        string subdir = "")
    {
        string dir = temp.Root;
        if (subdir.Length > 0)
        {
            dir = temp.CreateDirectory(subdir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));
        }

        string scriptPath = Path.Combine(dir, name + ".ps1");
        string cmdPath = Path.Combine(dir, name + ".cmd");
        string logPath = Path.Combine(dir, name + ".log");

        File.WriteAllText(scriptPath, ScriptText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        string invocation =
            $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" "
            + $"-Cli {cli} -Mode {mode} -LogPath \"{logPath}\"";
        if (rawParentCommand)
        {
            invocation += " -Raw";
        }
        else
        {
            invocation += " %*";
        }

        string cmdText = "@echo off\r\n" + invocation + "\r\n";
        File.WriteAllText(cmdPath, cmdText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return new FakeCliScript
        {
            CmdPath = cmdPath,
            ScriptPath = scriptPath,
            LogPath = logPath,
        };
    }

    public static List<JsonElement> ReadLog(string logPath)
    {
        var entries = new List<JsonElement>();
        if (!File.Exists(logPath))
        {
            return entries;
        }

        using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                entries.Add(doc.RootElement.Clone());
            }
            catch (JsonException)
            {
                // Ignore torn lines from a killed fake process.
            }
        }

        return entries;
    }

    public static async Task<JsonElement> WaitForLogAsync(
        string logPath,
        Func<JsonElement, bool> predicate,
        int timeoutMs = 15000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            foreach (JsonElement entry in ReadLog(logPath))
            {
                if (predicate(entry))
                {
                    return entry;
                }
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Timed out waiting for fake CLI log entry");
    }

    public static async Task<string> AskAsync(
        ILlmBackend backend,
        CopilotRequest request,
        CancellationToken ct = default)
    {
        var builder = new StringBuilder();
        await foreach (string token in backend.AskStreamAsync(request, ct).ConfigureAwait(false))
        {
            builder.Append(token);
        }

        return builder.ToString();
    }

    public static CopilotRequest Voice(string transcript)
        => new(transcript, PttMode.Voice, [], [], string.Empty);

    public static CopilotRequest Vision(string transcript, params CapturedImage[] images)
        => new(transcript, PttMode.Vision, images, [], string.Empty);

    private const string ScriptText = """
$ErrorActionPreference = 'Stop'

$Cli = ''
$Mode = ''
$LogPath = ''
$Raw = $false
$rest = New-Object System.Collections.Generic.List[string]
for ($i = 0; $i -lt $args.Count; $i++) {
    $a = [string]$args[$i]
    if ($a -ceq '-Cli' -and ($i + 1) -lt $args.Count) { $i++; $Cli = [string]$args[$i] }
    elseif ($a -ceq '-Mode' -and ($i + 1) -lt $args.Count) { $i++; $Mode = [string]$args[$i] }
    elseif ($a -ceq '-LogPath' -and ($i + 1) -lt $args.Count) { $i++; $LogPath = [string]$args[$i] }
    elseif ($a -ceq '-Raw') { $Raw = $true }
    else { $rest.Add($a) }
}
$Argv = @($rest | ForEach-Object { [string]$_ })

$ParentCmd = ''
if ($Raw) {
    try {
        $me = Get-CimInstance Win32_Process -Filter "ProcessId=$PID"
        $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($me.ParentProcessId)"
        $ParentCmd = [string]$parent.CommandLine
    }
    catch {
        $ParentCmd = ''
    }
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8

function Emit($obj) {
    $json = $obj | ConvertTo-Json -Compress -Depth 20
    [Console]::Out.WriteLine($json)
    [Console]::Out.Flush()
}

function LogEntry($obj) {
    if ($LogPath) {
        $line = $obj | ConvertTo-Json -Compress -Depth 20
        [System.IO.File]::AppendAllText($LogPath, $line + "`n", $utf8)
    }
}

function GetEnvValue($name) {
    return [Environment]::GetEnvironmentVariable($name)
}

function EnvSnapshot {
    return [ordered]@{
        BACKSEAT_PROFILE = (GetEnvValue 'BACKSEAT_PROFILE')
        BACKSEAT_SESSION_ID = (GetEnvValue 'BACKSEAT_SESSION_ID')
        BACKSEAT_MEM_URL = (GetEnvValue 'BACKSEAT_MEM_URL')
        BACKSEAT_MEM_TOKEN = (GetEnvValue 'BACKSEAT_MEM_TOKEN')
        BACKSEAT_INBOX = (GetEnvValue 'BACKSEAT_INBOX')
        BACKSEAT_MEM_SHIM = (GetEnvValue 'BACKSEAT_MEM_SHIM')
        BACKSEAT_MEM_SHELL_HINT = (GetEnvValue 'BACKSEAT_MEM_SHELL_HINT')
        BACKSEAT_TEST_ENV = (GetEnvValue 'BACKSEAT_TEST_ENV')
        CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = (GetEnvValue 'CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC')
        CODEX_HOME = (GetEnvValue 'CODEX_HOME')
    }
}

if ($Cli -ceq 'claude') {
    $sessionId = "sess-$PID"
    $usageObj = [ordered]@{
        input_tokens = 100
        output_tokens = 20
        cache_read_input_tokens = 30
        cache_creation_input_tokens = 5
        output_tokens_details = [ordered]@{ thinking_tokens = 7 }
    }
    $modelUsage = [ordered]@{
        'claude-sonnet-5-5' = [ordered]@{
            inputTokens = 100
            outputTokens = 20
            cacheReadInputTokens = 30
            cacheCreationInputTokens = 5
            contextWindow = 200000
        }
    }
    Emit ([ordered]@{
        type = 'system'
        subtype = 'init'
        session_id = $sessionId
        model = 'claude-sonnet-5-5'
        cwd = (Get-Location).Path
    })

    $turn = 0
    while ($true) {
        $raw = [Console]::In.ReadLine()
        if ($null -eq $raw) { break }
        if ($raw.Trim().Length -eq 0) { continue }
        $turn++
        $content = ''
        try {
            $req = $raw | ConvertFrom-Json
            $parts = @($req.message.content)
            if ($parts.Count -gt 0) { $content = [string]$parts[0].text }
        }
        catch {
            $content = $raw
        }

        LogEntry ([ordered]@{
            pid = $PID
            cli = 'claude'
            mode = $Mode
            turn = $turn
            content = $content
            argv = $Argv
            raw = $ParentCmd
            env = EnvSnapshot
        })

        if ($Mode -ceq 'assistant_only') {
            Emit ([ordered]@{
                type = 'assistant'
                message = [ordered]@{
                    role = 'assistant'
                    model = 'claude-sonnet-5-5'
                    content = @([ordered]@{ type = 'text'; text = 'Assistant fallback text' })
                }
            })
            Emit ([ordered]@{
                type = 'result'
                subtype = 'success'
                is_error = $false
                session_id = $sessionId
                result = 'Assistant fallback text'
                usage = $usageObj
                modelUsage = $modelUsage
            })
            continue
        }

        if ($Mode -ceq 'no_window') {
            Emit ([ordered]@{
                type = 'stream_event'
                event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'text_delta'; text = 'no window' } }
            })
            Emit ([ordered]@{
                type = 'result'
                subtype = 'success'
                is_error = $false
                session_id = $sessionId
                result = 'no window'
                usage = $usageObj
                modelUsage = [ordered]@{ 'claude-sonnet-5-5' = [ordered]@{ inputTokens = 100; outputTokens = 20 } }
            })
            continue
        }

        if ($Mode -ceq 'error_result' -or ($Mode -ceq 'error_once' -and -not (Test-Path -LiteralPath ($LogPath + '.errdone')))) {
            if ($Mode -ceq 'error_once') {
                [System.IO.File]::WriteAllText($LogPath + '.errdone', '1')
            }
            Emit ([ordered]@{
                type = 'result'
                subtype = 'success'
                is_error = $true
                session_id = $sessionId
                result = "Claude Code can't use your Claude subscription"
                api_error_status = 403
                api_error_code = 'oauth_not_allowed_for_organization'
                usage = [ordered]@{ input_tokens = 0; output_tokens = 0; cache_read_input_tokens = 0; cache_creation_input_tokens = 0 }
                modelUsage = [ordered]@{}
            })
            continue
        }

        if ($Mode -ceq 'error_after_first' -and $turn -gt 1) {
            Emit ([ordered]@{
                type = 'result'
                subtype = 'success'
                is_error = $true
                session_id = $sessionId
                result = 'second turn failed'
                api_error_status = 500
                usage = [ordered]@{ input_tokens = 0; output_tokens = 0 }
                modelUsage = [ordered]@{}
            })
            continue
        }

        if ($Mode -ceq 'exit_early') {
            break
        }

        if ($Mode -ceq 'hang' -or ($Mode -ceq 'hang_after_first' -and $turn -gt 1)) {
            [Console]::Error.WriteLine('claude hang stderr')
            Start-Sleep -Seconds 30
            continue
        }

        if ($Mode -ceq 'stderr_exit' -and $turn -eq 1) {
            for ($s = 1; $s -le 45; $s++) {
                [Console]::Error.WriteLine("stderr line $s")
            }
            break
        }

        if ($Mode -ceq 'slow' -or ($Mode -ceq 'slow_once' -and -not (Test-Path -LiteralPath ($LogPath + '.slowdone')))) {
            if ($Mode -ceq 'slow_once') {
                [System.IO.File]::WriteAllText($LogPath + '.slowdone', '1')
            }
            Emit ([ordered]@{
                type = 'stream_event'
                event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'text_delta'; text = 'first ' } }
            })
            Start-Sleep -Seconds 30
            continue
        }

        if ($Mode -ceq 'tools') {
            Emit ([ordered]@{
                type = 'stream_event'
                event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'text_delta'; text = 'tool answer' } }
            })
            Emit ([ordered]@{
                type = 'assistant'
                message = [ordered]@{
                    role = 'assistant'
                    content = @(
                        [ordered]@{ type = 'tool_use'; id = 't1'; name = 'Read'; input = [ordered]@{} },
                        [ordered]@{ type = 'tool_use'; id = 't2'; name = 'Bash'; input = [ordered]@{} },
                        [ordered]@{ type = 'text'; text = 'tool answer' }
                    )
                }
            })
            Emit ([ordered]@{
                type = 'result'
                subtype = 'success'
                is_error = $false
                session_id = $sessionId
                result = 'tool answer'
                usage = $usageObj
                modelUsage = $modelUsage
            })
            continue
        }

        $reply = "Hello $turn world"
        Emit ([ordered]@{
            type = 'stream_event'
            event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'thinking_delta'; thinking = 'ignored' } }
        })
        Emit ([ordered]@{
            type = 'stream_event'
            event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'text_delta'; text = "Hello $turn " } }
        })
        Emit ([ordered]@{
            type = 'stream_event'
            event = [ordered]@{ type = 'content_block_delta'; index = 0; delta = [ordered]@{ type = 'text_delta'; text = 'world' } }
        })
        Emit ([ordered]@{
            type = 'assistant'
            message = [ordered]@{
                role = 'assistant'
                model = 'claude-sonnet-5-5'
                content = @([ordered]@{ type = 'text'; text = $reply })
            }
        })
        Emit ([ordered]@{
            type = 'result'
            subtype = 'success'
            is_error = $false
            session_id = $sessionId
            result = $reply
            usage = $usageObj
            modelUsage = $modelUsage
        })
    }
    exit 0
}

if ($Cli -ceq 'pi') {
    $sessionId = ''
    for ($i = 0; $i -lt $Argv.Count - 1; $i++) {
        if ($Argv[$i] -ceq '--session-id' -or $Argv[$i] -ceq '-r') {
            $sessionId = [string]$Argv[$i + 1]
        }
    }
    if (-not $sessionId) {
        $sessionId = '01a2895b-098b-732b-9072-39018328110b'
    }
    if ($Mode -ceq 'malicious_session_id') {
        $sessionId = '../escape'
    }

    $imageProbe = @()
    foreach ($a in $Argv) {
        $s = [string]$a
        if ($s.StartsWith('@')) {
            $p = $s.Substring(1)
            $imageProbe += [ordered]@{ arg = $s; exists = (Test-Path -LiteralPath $p) }
        }
    }

    LogEntry ([ordered]@{
        pid = $PID
        cli = 'pi'
        mode = $Mode
        argv = $Argv
        raw = $ParentCmd
        images = $imageProbe
        env = EnvSnapshot
    })

    $usageData = [ordered]@{
        input = 100
        output = 20
        cacheRead = 10
        cacheWrite = 5
        totalTokens = 150
        reasoningTokens = 7
    }
    if ($Mode -ceq 'no_total') {
        $usageData = [ordered]@{
            input = 100
            output = 20
            cacheRead = 10
            cacheWrite = 5
            totalTokens = 0
            reasoningTokens = 7
        }
    }

    if ($Mode -ceq 'nonzero_exit') {
        Emit ([ordered]@{ type = 'session'; version = 3; id = $sessionId; cwd = (Get-Location).Path })
        Emit ([ordered]@{ type = 'agent_start' })
        [Console]::Error.WriteLine('pi fatal failure')
        exit 3
    }

    Emit ([ordered]@{ type = 'session'; version = 3; id = $sessionId; cwd = (Get-Location).Path })
    Emit ([ordered]@{ type = 'agent_start' })
    Emit ([ordered]@{ type = 'turn_start' })
    $userMsg = [ordered]@{
        role = 'user'
        content = @([ordered]@{ type = 'text'; text = 'question' })
    }
    Emit ([ordered]@{ type = 'message_start'; message = $userMsg })
    Emit ([ordered]@{ type = 'message_end'; message = $userMsg })

    $assistant = [ordered]@{
        role = 'assistant'
        model = 'deepseek-v4.1-flash'
        provider = 'opencode-go'
        content = @([ordered]@{ type = 'text'; text = 'Hello world' })
        usage = $usageData
        stopReason = 'stop'
    }

    if ($Mode -ceq 'compact_error') {
        $joinedArgs = ($Argv -join ' ')
        if ($joinedArgs.Contains('COMPACT REQUEST')) {
            Emit ([ordered]@{ type = 'error'; error = [ordered]@{ message = 'compaction failed' } })
            Emit ([ordered]@{ type = 'agent_end'; messages = @(); isTerminal = $true })
            Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
            exit 0
        }
    }

    if ($Mode -ceq 'error_event') {
        Emit ([ordered]@{ type = 'error'; error = [ordered]@{ message = 'pi exploded' } })
        Emit ([ordered]@{ type = 'agent_end'; messages = @(); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'turn_end_error') {
        Emit ([ordered]@{
            type = 'turn_end'
            message = [ordered]@{ role = 'assistant'; stopReason = 'error'; errorMessage = 'quota exceeded'; content = @() }
            toolResults = @()
        })
        Emit ([ordered]@{ type = 'agent_end'; messages = @(); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'no_terminal') {
        exit 0
    }

    if ($Mode -ceq 'hang') {
        Start-Sleep -Seconds 30
        exit 0
    }

    if ($Mode -ceq 'slow') {
        Emit ([ordered]@{ type = 'message_start'; message = [ordered]@{ role = 'assistant'; content = @() } })
        Emit ([ordered]@{
            type = 'message_update'
            assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 0; delta = 'first ' }
        })
        Start-Sleep -Seconds 30
        exit 0
    }

    if ($Mode -ceq 'retry_then_success') {
        Emit ([ordered]@{
            type = 'agent_end'
            messages = @($userMsg, [ordered]@{ role = 'assistant'; content = @([ordered]@{ type = 'text'; text = 'Failed attempt' }) })
            willRetry = $true
        })
        Emit ([ordered]@{ type = 'auto_retry_start'; attempt = 1; maxAttempts = 3 })
        Emit ([ordered]@{ type = 'auto_retry_end'; success = $true; attempt = 1 })
        Emit ([ordered]@{ type = 'turn_start' })
        Emit ([ordered]@{
            type = 'message_update'
            assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 0; delta = 'Recovered' }
        })
        $recovered = [ordered]@{
            role = 'assistant'
            model = 'deepseek-v4.1-flash'
            provider = 'opencode-go'
            content = @([ordered]@{ type = 'text'; text = 'Recovered' })
            usage = $usageData
            stopReason = 'stop'
        }
        Emit ([ordered]@{ type = 'message_end'; message = $recovered })
        Emit ([ordered]@{ type = 'turn_end'; message = $recovered; toolResults = @() })
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $recovered); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'retry_failed') {
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg); willRetry = $true })
        Emit ([ordered]@{ type = 'auto_retry_end'; success = $false; errorMessage = 'retry boom' })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'retry_failed_final_error') {
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg); willRetry = $true })
        Emit ([ordered]@{ type = 'auto_retry_end'; success = $false; finalError = 'retry boom final' })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'retry_real_success') {
        $failedAssistant = [ordered]@{
            role = 'assistant'
            content = @()
            usage = $usageData
            stopReason = 'error'
            errorMessage = 'temporary failure'
        }
        Emit ([ordered]@{ type = 'message_start'; message = $failedAssistant })
        Emit ([ordered]@{ type = 'message_end'; message = $failedAssistant })
        Emit ([ordered]@{ type = 'turn_end'; message = $failedAssistant; toolResults = @() })
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $failedAssistant); willRetry = $true })
        Emit ([ordered]@{ type = 'auto_retry_start'; attempt = 1; maxAttempts = 3 })
        Emit ([ordered]@{ type = 'auto_retry_end'; success = $true; attempt = 1 })
        Emit ([ordered]@{ type = 'turn_start' })
        Emit ([ordered]@{
            type = 'message_update'
            assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 0; delta = 'Recovered after retry' }
        })
        $recovered = [ordered]@{
            role = 'assistant'
            model = 'deepseek-v4.1-flash'
            provider = 'opencode-go'
            content = @([ordered]@{ type = 'text'; text = 'Recovered after retry' })
            usage = $usageData
            stopReason = 'stop'
        }
        Emit ([ordered]@{ type = 'message_end'; message = $recovered })
        Emit ([ordered]@{ type = 'turn_end'; message = $recovered; toolResults = @() })
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $recovered); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'aborted') {
        Emit ([ordered]@{ type = 'message_end'; message = $assistant })
        Emit ([ordered]@{ type = 'turn_end'; message = $assistant; toolResults = @() })
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $assistant); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $true })
        exit 0
    }

    if ($Mode -ceq 'fallback') {
        $fallbackAssistant = [ordered]@{
            role = 'assistant'
            model = 'deepseek-v4.1-flash'
            provider = 'opencode-go'
            content = @([ordered]@{ type = 'text'; text = 'Fallback pi' })
            usage = $usageData
        }
        Emit ([ordered]@{ type = 'message_end'; message = $fallbackAssistant })
        Emit ([ordered]@{ type = 'turn_end'; message = $fallbackAssistant; toolResults = @() })
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $fallbackAssistant); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    if ($Mode -ceq 'agent_end_only') {
        $fallbackAssistant = [ordered]@{
            role = 'assistant'
            content = @([ordered]@{ type = 'text'; text = 'Agent end fallback' })
        }
        Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $fallbackAssistant); isTerminal = $true })
        Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
        exit 0
    }

    $assistantStart = [ordered]@{
        role = 'assistant'
        model = 'deepseek-v4.1-flash'
        provider = 'opencode-go'
        content = @([ordered]@{ type = 'thinking'; thinking = 'The' })
    }
    Emit ([ordered]@{ type = 'message_start'; message = $assistantStart })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'thinking_start'; contentIndex = 0 } })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'thinking_delta'; contentIndex = 0; delta = 'The' } })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'text_start'; contentIndex = 1 } })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 1; delta = 'Hello ' } })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 1; delta = 'world' } })
    Emit ([ordered]@{ type = 'message_update'; assistantMessageEvent = [ordered]@{ type = 'text_end'; contentIndex = 1; content = 'Hello world' } })
    $assistant = [ordered]@{
        role = 'assistant'
        model = 'deepseek-v4.1-flash'
        provider = 'opencode-go'
        content = @(
            [ordered]@{ type = 'thinking'; thinking = 'The' },
            [ordered]@{ type = 'text'; text = 'Hello world' }
        )
        usage = $usageData
        stopReason = 'stop'
    }
    Emit ([ordered]@{ type = 'message_end'; message = $assistant })
    Emit ([ordered]@{ type = 'turn_end'; message = $assistant; toolResults = @() })
    Emit ([ordered]@{ type = 'agent_end'; messages = @($userMsg, $assistant); isTerminal = $true; yielded = $true })
    Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
    exit 0
}
if ($Cli -ceq 'codex') {
    $threadId = ''
    for ($i = 0; $i -lt $Argv.Count - 1; $i++) {
        if ($Argv[$i] -ceq 'resume') {
            $threadId = [string]$Argv[$i + 1]
        }
    }
    if (-not $threadId) {
        $threadId = [string](GetEnvValue 'BACKSEAT_TEST_CODEX_THREAD_ID')
    }
    if (-not $threadId) {
        $threadId = "thread-$PID"
    }

    $stdinText = ''
    try {
        $stdinText = [Console]::In.ReadToEnd()
    }
    catch {
        $stdinText = ''
    }

    $imageProbe = @()
    for ($i = 0; $i -lt $Argv.Count - 1; $i++) {
        if ($Argv[$i] -ceq '-i') {
            $p = [string]$Argv[$i + 1]
            $imageProbe += [ordered]@{ arg = $p; exists = (Test-Path -LiteralPath $p) }
        }
    }

    LogEntry ([ordered]@{
        pid = $PID
        cli = 'codex'
        mode = $Mode
        argv = $Argv
        raw = $ParentCmd
        stdin = $stdinText
        images = $imageProbe
        env = EnvSnapshot
    })

    $codexUsage = [ordered]@{
        input_tokens = 100
        cached_input_tokens = 10
        output_tokens = 20
        reasoning_output_tokens = 7
    }

    if ($Mode -ceq 'nonzero_exit') {
        Emit ([ordered]@{ type = 'thread.started'; thread_id = $threadId })
        Emit ([ordered]@{ type = 'turn.started' })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = 'partial' } })
        [Console]::Error.WriteLine('codex fatal failure')
        exit 3
    }

    Emit ([ordered]@{ type = 'thread.started'; thread_id = $threadId })
    Emit ([ordered]@{ type = 'turn.started' })

    $isResume = ($Argv -contains 'resume')
    if ($Mode -ceq 'model_unsupported_error_event' -and ($Argv -contains '-m')) {
        Emit ([ordered]@{ type = 'error'; message = "The configured model is not supported when using Codex with a ChatGPT account." })
        exit 0
    }

    if ($Mode -ceq 'model_unsupported_always' -or ($Mode -ceq 'model_unsupported_retry' -and ($Argv -contains '-m')) -or ($Mode -ceq 'model_unsupported_on_resume' -and $isResume -and ($Argv -contains '-m'))) {
        Emit ([ordered]@{
            type = 'turn.failed'
            error = [ordered]@{ message = "The configured model is not supported when using Codex with a ChatGPT account." }
        })
        exit 0
    }

    if ($Mode -ceq 'compact_error') {
        $joinedCodexArgs = ($Argv -join ' ')
        if ($joinedCodexArgs.Contains('COMPACT REQUEST') -or $stdinText.Contains('COMPACT REQUEST')) {
            Emit ([ordered]@{ type = 'turn.failed'; error = [ordered]@{ message = 'compaction failed' } })
            exit 0
        }
    }

    if ($Mode -ceq 'turn_failed' -or ($Mode -ceq 'turn_failed_once' -and -not (Test-Path -LiteralPath ($LogPath + '.faildone')))) {
        if ($Mode -ceq 'turn_failed_once') {
            [System.IO.File]::WriteAllText($LogPath + '.faildone', '1')
        }
        Emit ([ordered]@{ type = 'turn.failed'; error = [ordered]@{ message = 'codex failed hard' } })
        exit 0
    }

    if ($Mode -ceq 'error_then_success') {
        Emit ([ordered]@{ type = 'error'; message = 'transient warning' })
    }

    if ($Mode -ceq 'hang') {
        Start-Sleep -Seconds 30
        exit 0
    }

    if ($Mode -ceq 'slow') {
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; delta = 'first ' } })
        Start-Sleep -Seconds 30
        exit 0
    }

    if ($Mode -ceq 'unicode_apostrophe') {
        $apostrophe = [char]0x2019
        $unicodeText = "I don$($apostrophe)t have any record of that."
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = $unicodeText } })
    }
    elseif ($Mode -ceq 'text_only_completed') {
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = 'Codex answer' } })
    }
    elseif ($Mode -ceq 'delta_mode') {
        Emit ([ordered]@{ type = 'item.started'; item = [ordered]@{ id = 'i1'; type = 'agent_message' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; delta = 'Hello ' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; delta = 'world' } })
    }
    elseif ($Mode -ceq 'commentary_final') {
        Emit ([ordered]@{ type = 'item.started'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; phase = 'commentary' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; delta = "I'll check that." } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'c1'; type = 'custom_tool_call'; name = 'exec' } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i2'; type = 'agent_message'; phase = 'partial_answer'; text = 'Partial draft.' } })
        Emit ([ordered]@{ type = 'item.started'; item = [ordered]@{ id = 'i3'; type = 'agent_message'; phase = 'final_answer' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i3'; type = 'agent_message'; phase = 'final_answer'; delta = 'Final ' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i3'; type = 'agent_message'; phase = 'final_answer'; delta = 'answer.' } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i3'; type = 'agent_message'; phase = 'final_answer'; text = 'Final answer.' } })
    }
    elseif ($Mode -ceq 'commentary_suppressed_update') {
        Emit ([ordered]@{ type = 'item.started'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; phase = 'commentary' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; delta = "I'll check that." } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = "I'll check that." } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i2'; type = 'agent_message'; phase = 'final_answer'; text = 'Final answer.' } })
    }
    elseif ($Mode -ceq 'two_final_items') {
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; phase = 'final_answer'; text = 'First message.' } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i2'; type = 'agent_message'; phase = 'final_answer'; text = 'Second message.' } })
    }
    else {
        Emit ([ordered]@{ type = 'item.started'; item = [ordered]@{ id = 'i1'; type = 'agent_message' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = 'Hello ' } })
        Emit ([ordered]@{ type = 'item.updated'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = 'Hello world' } })
        Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'i1'; type = 'agent_message'; text = 'Hello world' } })
        if ($Mode -ceq 'tools') {
            Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'c1'; type = 'command_execution'; command = 'echo hi' } })
            Emit ([ordered]@{ type = 'item.completed'; item = [ordered]@{ id = 'c2'; type = 'file_change' } })
        }
    }

    Emit ([ordered]@{ type = 'turn.completed'; usage = $codexUsage })
    exit 0
}

exit 1
""";
}
