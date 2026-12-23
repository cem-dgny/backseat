using System.Diagnostics;
using System.Globalization;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Input;

public sealed record HotkeyDiagnosticKey(int VirtualKey, string Labels)
{
    public string VirtualKeyHex => "0x" + VirtualKey.ToString("X2", CultureInfo.InvariantCulture);
}

public sealed record HotkeyDiagnosticReading(HotkeyDiagnosticKey Key, short RawValue)
{
    public bool IsDown => (RawValue & 0x8000) != 0;

    public string RawValueHex => "0x" + ((ushort)RawValue).ToString("X4", CultureInfo.InvariantCulture);
}

public sealed record HotkeyDiagnosticEvent(
    HotkeyDiagnosticKey Key,
    short PreviousValue,
    short RawValue,
    bool Pressed,
    bool Released,
    string Line);

/// <summary>
/// Pure mapping and formatting logic for --test-hotkeys live VK diagnostics.
/// </summary>
public sealed class HotkeyDiagnostics
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private readonly INativeKeyState _keyState;
    private readonly ILogger _logger;
    private readonly Dictionary<int, short> _last = new();

    private bool _initialized;

    public HotkeyDiagnostics(INativeKeyState? keyState = null, ILogger? logger = null)
    {
        _keyState = keyState ?? new Win32KeyState();
        _logger = logger ?? NullLogger.Instance;
    }

    public static IReadOnlyList<HotkeyDiagnosticKey> Keys { get; } = BuildKeys();

    public static string FormatBindings(HotkeysConfig cfg)
    {
        return HotkeyValidation.FormatHotkeys(cfg);
    }

    public static string FormatHeader(TimeSpan duration)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Listening for hotkey keys for {Math.Max(0.0, duration.TotalSeconds):0}s. Press keys now...");
    }

    public static string FormatSummary(int detectedKeyCount)
    {
        return detectedKeyCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Detected {detectedKeyCount} mapped key(s).")
            : "No mapped key state changes detected.";
    }

    public static string FormatEventLine(HotkeyDiagnosticKey key, short previousValue, short rawValue)
    {
        ArgumentNullException.ThrowIfNull(key);

        bool wasDown = (previousValue & 0x8000) != 0;
        bool isDown = (rawValue & 0x8000) != 0;
        string state = isDown && !wasDown
            ? "pressed"
            : !isDown && wasDown
                ? "released"
                : "changed";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"  {key.Labels} (vk={key.VirtualKey}, 0x{key.VirtualKey:X2}) {state} GetAsyncKeyState=0x{(ushort)rawValue:X4}");
    }

    public void Reset()
    {
        _initialized = false;
        _last.Clear();
    }

    public IReadOnlyList<HotkeyDiagnosticReading> ReadAll()
    {
        var readings = new HotkeyDiagnosticReading[Keys.Count];
        for (int i = 0; i < Keys.Count; i++)
        {
            HotkeyDiagnosticKey key = Keys[i];
            readings[i] = new HotkeyDiagnosticReading(key, _keyState.GetAsyncKeyState(key.VirtualKey));
        }

        return readings;
    }

    /// <summary>
    /// Samples every mapped VK and returns lines for readings that changed
    /// since the previous poll. The first poll captures the baseline and emits
    /// nothing, matching the Python diagnostic loop.
    /// </summary>
    public IReadOnlyList<HotkeyDiagnosticEvent> Poll()
    {
        if (!_initialized)
        {
            foreach (HotkeyDiagnosticKey key in Keys)
            {
                _last[key.VirtualKey] = _keyState.GetAsyncKeyState(key.VirtualKey);
            }

            _initialized = true;
            return Array.Empty<HotkeyDiagnosticEvent>();
        }

        List<HotkeyDiagnosticEvent>? events = null;
        foreach (HotkeyDiagnosticKey key in Keys)
        {
            short raw = _keyState.GetAsyncKeyState(key.VirtualKey);
            short previous = _last[key.VirtualKey];
            if (raw == previous)
            {
                continue;
            }

            _last[key.VirtualKey] = raw;
            bool wasDown = (previous & 0x8000) != 0;
            bool isDown = (raw & 0x8000) != 0;
            events ??= new List<HotkeyDiagnosticEvent>();
            events.Add(new HotkeyDiagnosticEvent(
                key,
                previous,
                raw,
                isDown && !wasDown,
                !isDown && wasDown,
                FormatEventLine(key, previous, raw)));
        }

        return events is null ? Array.Empty<HotkeyDiagnosticEvent>() : events;
    }

    public int Run(
        TimeSpan duration,
        Action<HotkeyDiagnosticEvent>? onEvent = null,
        Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        Reset();

        string header = FormatHeader(duration);
        _logger.LogInformation("{Line}", header);
        onLine?.Invoke(header);

        // Capture baseline before the sampling loop.
        Poll();

        var hits = new HashSet<int>();
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested && stopwatch.Elapsed < duration)
        {
            foreach (HotkeyDiagnosticEvent evt in Poll())
            {
                _logger.LogInformation("{Line}", evt.Line);
                onLine?.Invoke(evt.Line);
                onEvent?.Invoke(evt);
                if (evt.RawValue != 0)
                {
                    hits.Add(evt.Key.VirtualKey);
                }
            }

            TimeSpan remaining = duration - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            TimeSpan wait = remaining < PollInterval ? remaining : PollInterval;
            if (ct.WaitHandle.WaitOne(wait))
            {
                break;
            }
        }

        string summary = FormatSummary(hits.Count);
        _logger.LogInformation("{Line}", summary);
        onLine?.Invoke(summary);
        return 0;
    }

    private static IReadOnlyList<HotkeyDiagnosticKey> BuildKeys()
    {
        var labelsByVk = new Dictionary<int, List<string>>();
        foreach (KeyValuePair<string, int> pair in VkMap.Map)
        {
            if (!labelsByVk.TryGetValue(pair.Value, out List<string>? names))
            {
                names = new List<string>();
                labelsByVk[pair.Value] = names;
            }

            names.Add(pair.Key);
        }

        return [.. labelsByVk
            .OrderBy(pair => pair.Key)
            .Select(pair => new HotkeyDiagnosticKey(pair.Key, string.Join("/", pair.Value)))];
    }
}
