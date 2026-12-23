using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Poe2;

/// <summary>Derived live state from the Path of Exile 2 Client.txt log.</summary>
public sealed record Poe2LiveState
{
    public string Zone { get; set; } = "";

    public int? AreaLevel { get; set; }

    public string Character { get; set; } = "";

    public string CharacterClass { get; set; } = "";

    public int? Level { get; set; }

    public int Deaths { get; set; }

    public Poe2LiveState Copy()
    {
        return new Poe2LiveState
        {
            Zone = Zone,
            AreaLevel = AreaLevel,
            Character = Character,
            CharacterClass = CharacterClass,
            Level = Level,
            Deaths = Deaths,
        };
    }
}

/// <summary>
/// Incrementally tails Path of Exile 2 Client.txt and derives live game state.
/// Mirrors Python game_copilot.poe2.client_log.ClientLogTracker.
/// </summary>
public sealed partial class ClientLogTracker
{
    public const int DefaultTailBytes = 262_144;

    public const int HeaderPrefixBytes = 256;

    public const int MaxPartialLineBytes = 64 * 1024;

    private readonly object _lock = new();
    private readonly string _explicitPath;
    private readonly int _tailBytes;
    private readonly Func<string, string?> _discoveryFn;
    private readonly ILogger _logger;
    private readonly byte[] _lineBuffer = new byte[MaxPartialLineBytes + 1];

    private string? _path;
    private long _offset;
    private bool _initialized;
    private long _identity;
    private byte[] _header = [];
    private bool _missingWarned;
    private bool _discardingLine;
    private Poe2LiveState _state = new();

    public ClientLogTracker(
        string explicitPath = "",
        int tailBytes = DefaultTailBytes,
        Func<string, string?>? discoveryFn = null,
        ILogger? logger = null)
    {
        _explicitPath = explicitPath ?? "";
        _tailBytes = tailBytes;
        _discoveryFn = discoveryFn ?? (path => ClientLogDiscovery.DiscoverClientLog(path));
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Resolved Client.txt path, or empty when discovery has not found one.</summary>
    public string Path
    {
        get
        {
            lock (_lock)
            {
                return _path ?? "";
            }
        }
    }

    /// <summary>Current byte offset into Client.txt (diagnostics and tests).</summary>
    public long Offset
    {
        get
        {
            lock (_lock)
            {
                return _offset;
            }
        }
    }

    [GeneratedRegex(@"\] : You have entered ([^.\r\n]+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex ZoneRegex();

    [GeneratedRegex(@"\[LOADING SCREEN\] \(([^)\r\n]+)\) Duration =", RegexOptions.CultureInvariant)]
    private static partial Regex LoadingZoneRegex();

    [GeneratedRegex(@"Generating level (\d+) area ""([^""\r\n]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex GeneratingAreaRegex();

    [GeneratedRegex(@"\] : ([^\s]+) \(([^)]+)\) is now level (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LevelRegex();

    [GeneratedRegex(@"\] : ([^\s]+) has been slain\.", RegexOptions.CultureInvariant)]
    private static partial Regex DeathRegex();

    public Poe2LiveState Poll()
    {
        lock (_lock)
        {
            try
            {
                PollOnce();
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                _logger.LogDebug(ex, "PoE2 Client.txt poll failed: {Message}", ex.Message);
                WarnUnreadableOnce();
            }

            return _state.Copy();
        }
    }

    public string FormatContext()
    {
        Poe2LiveState state = Poll();
        if (state.Zone.Length == 0 && state.Level is null)
        {
            return "";
        }

        var parts = new List<string>();
        if (state.Zone.Length > 0)
        {
            if (state.AreaLevel.HasValue)
            {
                parts.Add($"Zone: {state.Zone} (Area Level {state.AreaLevel.Value.ToString(CultureInfo.InvariantCulture)})");
            }
            else
            {
                parts.Add($"Zone: {state.Zone}");
            }
        }

        if (state.Level.HasValue)
        {
            var details = new List<string>();
            if (state.CharacterClass.Length > 0)
            {
                details.Add(state.CharacterClass);
            }

            details.Add($"Level {state.Level.Value.ToString(CultureInfo.InvariantCulture)}");
            string character = state.Character.Length > 0 ? state.Character : "Unknown";
            parts.Add($"Character: {character} ({string.Join(", ", details)})");
        }

        return $"[LIVE POE2 STATE] {string.Join(" | ", parts)}";
    }

    private void WarnUnreadableOnce()
    {
        string explicitPath = _explicitPath.Trim();
        if (explicitPath.Length == 0 || _missingWarned)
        {
            return;
        }

        _missingWarned = true;
        _logger.LogWarning(
            "PoE2 Client.txt path does not exist or cannot be read: {Path}",
            explicitPath);
    }

    private string? ResolvePath()
    {
        if (_path is not null)
        {
            return _path;
        }

        string? discovered = _discoveryFn(_explicitPath);
        if (string.IsNullOrEmpty(discovered))
        {
            WarnUnreadableOnce();
            return null;
        }

        _path = discovered;
        return _path;
    }

    private static byte[] ReadHeader(FileStream handle, long size)
    {
        if (size <= 0)
        {
            return [];
        }

        int count = (int)Math.Min(HeaderPrefixBytes, size);
        var header = new byte[count];
        handle.Seek(0, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int read = handle.Read(header, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total == count ? header : header[..total];
    }

    private void SeekToTail(FileStream handle, long size)
    {
        long start = Math.Max(0, size - _tailBytes);
        handle.Seek(start, SeekOrigin.Begin);
        if (start > 0)
        {
            // Drop the first partial line.
            while (handle.Position < size)
            {
                int next = handle.ReadByte();
                if (next < 0 || next == (byte)'\n')
                {
                    break;
                }
            }
        }

        _offset = handle.Position;
    }

    private void ResetForNewContent(FileStream handle, long size, long identity)
    {
        _state = new Poe2LiveState();
        _identity = identity;
        _header = ReadHeader(handle, size);
        _discardingLine = false;
        SeekToTail(handle, size);
    }

    private void ReadNewLines(FileStream handle, long size)
    {
        while (_offset < size)
        {
            handle.Seek(_offset, SeekOrigin.Begin);
            int lineLength = ReadLineBounded(handle, size - _offset);
            if (lineLength <= 0)
            {
                break;
            }

            bool complete = _lineBuffer[lineLength - 1] == (byte)'\n';
            if (lineLength > MaxPartialLineBytes)
            {
                // Bound pathological unterminated lines: drop them in chunks
                // instead of re-reading the same bytes on every poll.
                _offset += lineLength;
                _discardingLine = !complete;
                continue;
            }

            if (!complete)
            {
                // Keep any small trailing partial line for the next poll.
                break;
            }

            _offset += lineLength;
            if (_discardingLine)
            {
                _discardingLine = false;
                continue;
            }

            string chunk = Encoding.UTF8.GetString(_lineBuffer, 0, lineLength);
            ParseChunk(chunk);
        }
    }

    private int ReadLineBounded(FileStream handle, long remaining)
    {
        int limit = (int)Math.Min(_lineBuffer.Length, remaining);
        if (limit <= 0)
        {
            return 0;
        }

        long start = handle.Position;
        int total = 0;
        while (total < limit)
        {
            int read = handle.Read(_lineBuffer, total, limit - total);
            if (read <= 0)
            {
                break;
            }

            int searchFrom = total;
            total += read;
            int newline = Array.IndexOf(_lineBuffer, (byte)'\n', searchFrom, read);
            if (newline >= 0)
            {
                total = newline + 1;
                handle.Position = start + total;
                break;
            }
        }

        return total;
    }

    private void PollOnce()
    {
        string? path = ResolvePath();
        if (path is null)
        {
            return;
        }

        using var handle = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.SequentialScan);

        long identity = GetIdentity(path);
        long size = handle.Seek(0, SeekOrigin.End);

        if (!_initialized)
        {
            _initialized = true;
            _identity = identity;
            _header = ReadHeader(handle, size);
            SeekToTail(handle, size);
        }
        else
        {
            bool replaced = !identity.Equals(_identity);
            if (!replaced && _header.Length > 0)
            {
                byte[] prefix = ReadHeader(handle, size);
                int compareLength = Math.Min(prefix.Length, _header.Length);
                replaced = prefix.Length < _header.Length
                    || !prefix.AsSpan(0, compareLength).SequenceEqual(_header.AsSpan(0, compareLength));
            }

            if (!replaced && _header.Length == 0 && size > 0)
            {
                _header = ReadHeader(handle, size);
            }

            if (replaced || size < _offset)
            {
                ResetForNewContent(handle, size, identity);
            }
            else if (size == _offset)
            {
                return;
            }
        }

        ReadNewLines(handle, size);
    }

    private static long GetIdentity(string path)
    {
        try
        {
            return File.GetCreationTimeUtc(path).Ticks;
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            return 0;
        }
    }

    private void ParseChunk(string chunk)
    {
        using var reader = new StringReader(chunk);
        while (reader.ReadLine() is { } line)
        {
            Match zoneMatch = ZoneRegex().Match(line);
            if (zoneMatch.Success)
            {
                _state.Zone = zoneMatch.Groups[1].Value.Trim();
                continue;
            }

            Match loadingMatch = LoadingZoneRegex().Match(line);
            if (loadingMatch.Success)
            {
                string zoneName = loadingMatch.Groups[1].Value.Trim();
                if (zoneName.Length > 0 && !string.Equals(zoneName, "null", StringComparison.OrdinalIgnoreCase))
                {
                    _state.Zone = zoneName;
                }

                continue;
            }

            Match genMatch = GeneratingAreaRegex().Match(line);
            if (genMatch.Success)
            {
                if (int.TryParse(
                        genMatch.Groups[1].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int areaLevel))
                {
                    _state.AreaLevel = areaLevel;
                }

                if (_state.Zone.Length == 0)
                {
                    _state.Zone = genMatch.Groups[2].Value.Trim();
                }

                continue;
            }

            Match levelMatch = LevelRegex().Match(line);
            if (levelMatch.Success)
            {
                _state.Character = levelMatch.Groups[1].Value;
                _state.CharacterClass = levelMatch.Groups[2].Value;
                if (int.TryParse(
                        levelMatch.Groups[3].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int level))
                {
                    _state.Level = level;
                }

                continue;
            }

            Match deathMatch = DeathRegex().Match(line);
            if (deathMatch.Success)
            {
                if (_state.Character.Length == 0)
                {
                    _state.Character = deathMatch.Groups[1].Value;
                }

                _state.Deaths++;
            }
        }
    }

    private static bool IsIoException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
