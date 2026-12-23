using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Backseat.Core.Llm;

/// <summary>
/// Bounded capture result for a short-lived, non-interactive CLI probe.
/// </summary>
public sealed record CliProcessCaptureResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Canceled,
    bool StandardOutputTruncated,
    bool StandardErrorTruncated);

/// <summary>
/// Shared process-launch, stdio-drain, and process-tree-kill helpers used by the
/// subscription CLI backends. Never sets API key variables and always hides the
/// console window.
/// </summary>
internal static class CliProcessHost
{
    public const int DefaultStreamLimit = 8 * 1024 * 1024;
    public const int DefaultCaptureOutputBytes = 1024 * 1024;
    public const int DefaultCaptureErrorBytes = 128 * 1024;
    public const int StderrTailLines = 40;
    public const int StderrLineMax = 500;
    public const int StderrTailInErrors = 5;

    public static ProcessStartInfo CreateStartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
        {
            throw new ArgumentException("Command must contain at least a file name.", nameof(command));
        }

        string fileName = command[0];
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        Dictionary<string, string>? cmdArgumentEnvironment = null;
        if (OperatingSystem.IsWindows() && IsCmdScript(fileName))
        {
            string? existing = ResolveExistingScript(fileName, workingDirectory);
            if (existing is not null
                && TryCreateDirectShimStartInfo(psi, existing, command))
            {
                AddEnvironment(psi, environment);
                return psi;
            }

            string? comspec = Environment.GetEnvironmentVariable("COMSPEC");
            psi.FileName = string.IsNullOrWhiteSpace(comspec) ? "cmd.exe" : comspec;
            cmdArgumentEnvironment = new Dictionary<string, string>(StringComparer.Ordinal);
            int envIndex = 0;
            // cmd.exe /s /c strips the outer quotes of the command string. Each
            // token is quoted so cmd.exe does not interpret metacharacters or
            // expand variables; arguments containing '%' are routed through an
            // environment variable so cmd.exe cannot expand their contents.
            var arguments = new StringBuilder();
            arguments.Append("/d /s /v:off /c \"");
            AppendCmdToken(arguments, fileName, ref envIndex, cmdArgumentEnvironment);
            for (int i = 1; i < command.Count; i++)
            {
                arguments.Append(' ');
                AppendCmdToken(arguments, command[i], ref envIndex, cmdArgumentEnvironment);
            }

            arguments.Append('"');
            psi.Arguments = arguments.ToString();
        }
        else
        {
            psi.FileName = fileName;
            for (int i = 1; i < command.Count; i++)
            {
                psi.ArgumentList.Add(command[i]);
            }
        }

        AddEnvironment(psi, environment);
        if (cmdArgumentEnvironment is not null)
        {
            foreach (KeyValuePair<string, string> entry in cmdArgumentEnvironment)
            {
                psi.Environment[entry.Key] = entry.Value;
            }
        }

        return psi;
    }

    /// <summary>
    /// Runs a short-lived CLI probe with hidden, redirected UTF-8 stdio, bounded
    /// stdout/stderr capture, and a hard timeout. The entire process tree is
    /// killed on timeout or caller cancellation. Caller cancellation returns a
    /// result with <see cref="CliProcessCaptureResult.Canceled"/> set rather than
    /// throwing.
    /// </summary>
    public static async Task<CliProcessCaptureResult> RunCaptureAsync(
        IReadOnlyList<string> command,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken ct = default,
        int maxOutputBytes = DefaultCaptureOutputBytes,
        int maxErrorBytes = DefaultCaptureErrorBytes)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (timeout <= TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        if (maxOutputBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxOutputBytes));
        }

        if (maxErrorBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxErrorBytes));
        }

        if (ct.IsCancellationRequested)
        {
            return new CliProcessCaptureResult(
                ExitCode: -1,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                TimedOut: false,
                Canceled: true,
                StandardOutputTruncated: false,
                StandardErrorTruncated: false);
        }

        ProcessStartInfo psi = CreateStartInfo(command, workingDirectory);
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException("Process.Start returned false");
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }

        var stdoutBuffer = new CaptureBuffer(maxOutputBytes);
        var stderrBuffer = new CaptureBuffer(maxErrorBytes);
        Task stdoutTask = DrainCaptureAsync(process.StandardOutput.BaseStream, stdoutBuffer);
        Task stderrTask = DrainCaptureAsync(process.StandardError.BaseStream, stderrBuffer);

        bool canceled = false;
        bool timedOut = false;
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            if (timeout != Timeout.InfiniteTimeSpan)
            {
                timeoutCts.CancelAfter(timeout);
            }

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                canceled = ct.IsCancellationRequested;
                timedOut = !canceled;
                KillTree(process);
                try
                {
                    await process.WaitForExitAsync(CancellationToken.None)
                        .WaitAsync(TimeSpan.FromSeconds(2))
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or InvalidOperationException)
                {
                }
            }
        }

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask)
                .WaitAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        int exitCode = -1;
        try
        {
            if (process.HasExited)
            {
                exitCode = process.ExitCode;
            }
        }
        catch (InvalidOperationException)
        {
        }

        return new CliProcessCaptureResult(
            ExitCode: exitCode,
            StandardOutput: stdoutBuffer.Decode(),
            StandardError: stderrBuffer.Decode(),
            TimedOut: timedOut,
            Canceled: canceled,
            StandardOutputTruncated: stdoutBuffer.Truncated,
            StandardErrorTruncated: stderrBuffer.Truncated);
    }

    private static async Task DrainCaptureAsync(Stream stream, CaptureBuffer buffer)
    {
        byte[] chunk = new byte[8192];
        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length)).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                buffer.Append(chunk.AsSpan(0, read));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException)
        {
        }
    }

    private sealed class CaptureBuffer
    {
        private readonly object _gate = new();
        private readonly MemoryStream _stream = new();
        private readonly int _limit;
        private long _total;

        public CaptureBuffer(int limit)
        {
            _limit = limit;
        }

        public bool Truncated { get; private set; }

        public void Append(ReadOnlySpan<byte> chunk)
        {
            lock (_gate)
            {
                _total += chunk.Length;
                if (_limit <= 0)
                {
                    if (_total > 0)
                    {
                        Truncated = true;
                    }

                    return;
                }

                if (_stream.Length < _limit)
                {
                    int take = (int)Math.Min(chunk.Length, _limit - _stream.Length);
                    _stream.Write(chunk[..take]);
                }

                if (_total > _limit)
                {
                    Truncated = true;
                }
            }
        }

        public string Decode()
        {
            lock (_gate)
            {
                return Encoding.UTF8.GetString(_stream.ToArray()).TrimStart('\uFEFF');
            }
        }
    }

    public static void AddEnvironment(
        ProcessStartInfo psi,
        IReadOnlyDictionary<string, string>? environment)
    {
        ArgumentNullException.ThrowIfNull(psi);
        if (environment is null || environment.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<string, string> entry in environment)
        {
            psi.Environment[entry.Key] = entry.Value;
        }
    }

    public static async Task DrainStderrAsync(
        StreamReader reader,
        Queue<string> tail,
        object gate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(tail);
        ArgumentNullException.ThrowIfNull(gate);
        try
        {
            while (true)
            {
                string? line = await ReadLineCoreAsync(
                    reader,
                    StderrLineMax,
                    throwOnOverflow: false,
                    ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                string text = line.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (text.Length > StderrLineMax)
                {
                    text = text[..StderrLineMax];
                }

                lock (gate)
                {
                    tail.Enqueue(text);
                    while (tail.Count > StderrTailLines)
                    {
                        tail.Dequeue();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public static async Task<string?> ReadLineAsync(
        StreamReader reader,
        int maxLength,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int limit = maxLength <= 0 ? DefaultStreamLimit : maxLength;
        return await ReadLineCoreAsync(
            reader,
            limit,
            throwOnOverflow: true,
            ct).ConfigureAwait(false);
    }

    private sealed class PendingInput
    {
        public int Pending { get; set; } = -1;
    }

    private static readonly ConditionalWeakTable<StreamReader, PendingInput> PendingReads = new();

    private static async Task<string?> ReadLineCoreAsync(
        StreamReader reader,
        int maxLength,
        bool throwOnOverflow,
        CancellationToken ct)
    {
        PendingInput pending = PendingReads.GetOrCreateValue(reader);
        char[] single = new char[1];
        var buffer = new StringBuilder(Math.Min(maxLength, 256));
        bool sawAny = false;
        while (true)
        {
            int next = await ReadNextCharAsync(reader, pending, single, ct).ConfigureAwait(false);
            if (next < 0)
            {
                return sawAny ? buffer.ToString() : null;
            }

            sawAny = true;
            char c = (char)next;
            if (c == '\n')
            {
                return buffer.ToString();
            }

            if (c == '\r')
            {
                int after = await ReadNextCharAsync(reader, pending, single, ct).ConfigureAwait(false);
                if (after >= 0 && after != '\n')
                {
                    pending.Pending = after;
                }

                return buffer.ToString();
            }

            if (buffer.Length >= maxLength)
            {
                if (throwOnOverflow)
                {
                    throw new InvalidDataException(
                        $"CLI stdout line exceeded {maxLength} characters");
                }

                continue;
            }

            buffer.Append(c);
        }
    }

    private static async ValueTask<int> ReadNextCharAsync(
        StreamReader reader,
        PendingInput pending,
        char[] single,
        CancellationToken ct)
    {
        if (pending.Pending >= 0)
        {
            int pushed = pending.Pending;
            pending.Pending = -1;
            return pushed;
        }

        int read = await reader.ReadAsync(single.AsMemory(0, 1), ct).ConfigureAwait(false);
        return read == 0 ? -1 : single[0];
    }

    private static string? ResolveExistingScript(string fileName, string workingDirectory)
    {
        try
        {
            if (File.Exists(fileName))
            {
                return Path.GetFullPath(fileName);
            }

            if (!Path.IsPathRooted(fileName) && !string.IsNullOrEmpty(workingDirectory))
            {
                string combined = Path.Combine(workingDirectory, fileName);
                if (File.Exists(combined))
                {
                    return Path.GetFullPath(combined);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static bool TryCreateDirectShimStartInfo(
        ProcessStartInfo psi,
        string scriptPath,
        IReadOnlyList<string> command)
    {
        string? scriptDir = Path.GetDirectoryName(scriptPath);
        if (string.IsNullOrEmpty(scriptDir))
        {
            return false;
        }

        string text;
        try
        {
            FileInfo info = new(scriptPath);
            if (info.Length == 0 || info.Length > 256 * 1024)
            {
                return false;
            }

            text = File.ReadAllText(scriptPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }

        string[] lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        foreach (string line in lines)
        {
            List<string>? tokens = ParseShimInvocation(line);
            if (tokens is null || tokens.Count is 0 or > 2)
            {
                continue;
            }

            if (tokens.Count == 1)
            {
                string? exe = ExpandDp0Token(tokens[0], scriptDir);
                if (exe is null
                    || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(exe))
                {
                    continue;
                }

                psi.FileName = exe;
                for (int i = 1; i < command.Count; i++)
                {
                    psi.ArgumentList.Add(command[i]);
                }

                return true;
            }

            string? executable = ResolveShimExecutable(tokens[0], scriptDir);
            if (executable is null)
            {
                continue;
            }

            string? entry = ExpandDp0Token(tokens[1], scriptDir);
            if (entry is null || !File.Exists(entry))
            {
                continue;
            }

            psi.FileName = executable;
            psi.ArgumentList.Add(entry);
            for (int i = 1; i < command.Count; i++)
            {
                psi.ArgumentList.Add(command[i]);
            }

            return true;
        }

        return false;
    }

    private static List<string>? ParseShimInvocation(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith(':'))
        {
            return null;
        }

        int start = 0;
        bool inQuotes = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && (c == '&' || c == '|'))
            {
                start = i + 1;
            }
        }

        string segment = trimmed[start..].Trim();
        if (segment.StartsWith('@'))
        {
            segment = segment[1..].TrimStart();
        }

        if (!segment.EndsWith("%*", StringComparison.Ordinal))
        {
            return null;
        }

        segment = segment[..^2].TrimEnd();
        if (segment.Length == 0)
        {
            return null;
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool hasToken = false;
        foreach (char c in segment)
        {
            if (c == '"')
            {
                quoted = !quoted;
                hasToken = true;
                continue;
            }

            if (!quoted && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (quoted)
        {
            return null;
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static string? ResolveShimExecutable(string token, string scriptDir)
    {
        string trimmed = token.Trim();
        if (trimmed.Equals("%_prog%", StringComparison.OrdinalIgnoreCase))
        {
            string localNode = Path.Combine(scriptDir, "node.exe");
            return File.Exists(localNode) ? localNode : FindOnPath("node.exe");
        }

        string? expanded = ExpandDp0Token(trimmed, scriptDir);
        if (expanded is not null
            && expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(expanded))
        {
            return expanded;
        }

        if (trimmed.Equals("node", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("node.exe", StringComparison.OrdinalIgnoreCase))
        {
            return FindOnPath("node.exe");
        }

        if (trimmed.Equals("bun", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("bun.exe", StringComparison.OrdinalIgnoreCase))
        {
            return FindOnPath("bun.exe");
        }

        if (trimmed.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return FindOnPath("dotnet.exe");
        }

        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }

        return null;
    }

    private static string? ExpandDp0Token(string token, string scriptDir)
    {
        string trimmed = token.Trim();
        string? rest = null;
        if (trimmed.StartsWith("%~dp0", StringComparison.OrdinalIgnoreCase))
        {
            rest = trimmed[5..];
        }
        else if (trimmed.StartsWith("%dp0%", StringComparison.OrdinalIgnoreCase))
        {
            rest = trimmed[5..];
        }

        if (rest is null)
        {
            return null;
        }

        rest = rest.TrimStart('\\', '/');
        if (rest.Length == 0)
        {
            return Path.GetFullPath(scriptDir);
        }

        try
        {
            string relative = rest
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(scriptDir, relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? FindOnPath(string fileName)
    {
        if (Path.IsPathRooted(fileName))
        {
            return File.Exists(fileName) ? fileName : null;
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = entry.Trim().Trim('"');
            if (dir.Length == 0)
            {
                continue;
            }

            try
            {
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return null;
    }

    private static void AppendCmdToken(
        StringBuilder builder,
        string value,
        ref int envIndex,
        Dictionary<string, string> env)
    {
        if (value.Contains('"'))
        {
            if (value.Contains('%') || !HasEvenQuoteCount(value))
            {
                AppendCaretEscapedToken(builder, value);
                return;
            }

            AppendQuotedToken(builder, value, escapeEmbeddedQuotes: true);
            return;
        }

        if (value.Contains('%'))
        {
            string name = "BACKSEAT_CLI_ARG_" + envIndex;
            envIndex++;
            env[name] = value;
            builder.Append("\"%").Append(name).Append("%\"");
            return;
        }

        AppendQuotedToken(builder, value, escapeEmbeddedQuotes: false);
    }

    private static bool HasEvenQuoteCount(string value)
    {
        int quotes = 0;
        foreach (char c in value)
        {
            if (c == '"')
            {
                quotes++;
            }
        }

        return (quotes & 1) == 0;
    }

    private static void AppendQuotedToken(
        StringBuilder builder,
        string value,
        bool escapeEmbeddedQuotes)
    {
        builder.Append('"');
        bool inQuotes = true;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r')
            {
                if (i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }

                builder.Append(' ');
                continue;
            }

            if (c == '\n')
            {
                builder.Append(' ');
                continue;
            }

            if (c == '"' && escapeEmbeddedQuotes)
            {
                builder.Append("\\\"");
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && NeedsCmdEscape(c))
            {
                builder.Append('^');
            }

            builder.Append(c);
        }

        if (inQuotes)
        {
            builder.Append('"');
        }
    }

    private static void AppendCaretEscapedToken(StringBuilder builder, string value)
    {
        builder.Append("^\"");
        foreach (char c in value)
        {
            if (NeedsCmdEscape(c))
            {
                builder.Append('^');
            }

            builder.Append(c);
        }

        builder.Append("^\"");
    }

    private static bool NeedsCmdEscape(char c)
    {
        if (char.IsWhiteSpace(c))
        {
            return true;
        }

        return c is '(' or ')' or '[' or ']' or '%' or '!' or '^' or '"' or '`'
            or '<' or '>' or '&' or '|' or ';' or ',' or '*' or '?';
    }

    public static void KillTree(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        {
        }
    }

    public static string FormatStderrTail(Queue<string> tail, object gate)
    {
        ArgumentNullException.ThrowIfNull(tail);
        ArgumentNullException.ThrowIfNull(gate);
        lock (gate)
        {
            if (tail.Count == 0)
            {
                return string.Empty;
            }

            int skip = Math.Max(0, tail.Count - StderrTailInErrors);
            return string.Join(" | ", tail.Skip(skip));
        }
    }

    public static string WithStderr(string message, Queue<string> tail, object gate)
    {
        string stderr = FormatStderrTail(tail, gate);
        return stderr.Length == 0 ? message : $"{message}; stderr: {stderr}";
    }

    private static bool IsCmdScript(string fileName)
    {
        string trimmed = (fileName ?? string.Empty).Trim();
        return trimmed.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
    }
}
