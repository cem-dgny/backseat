using System.Text.Json;
using System.Text.Json.Serialization;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.State;

public sealed class UiWindowStateStore
{
    public const string FileName = ".backseat-ui-state.json";
    public const int CurrentVersion = 1;

    private const int MaxBound = 100000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;

    public UiWindowStateStore(
        string configDirectory,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        StatePath = Path.Combine(configDirectory, FileName);
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public string StatePath { get; }

    public UiWindowStateLoadResult Load()
    {
        try
        {
            string json = File.ReadAllText(StatePath);
            UiWindowState? state = JsonSerializer.Deserialize<UiWindowState>(json, JsonOptions);
            if (state is null)
            {
                _logger.LogWarning(
                    "UI window state at {Path} is empty or invalid; using defaults",
                    StatePath);
                return RecoveredDefault();
            }

            if (state.Version != CurrentVersion)
            {
                _logger.LogWarning(
                    "UI window state at {Path} has unsupported version {Version}; using defaults",
                    StatePath,
                    state.Version);
                return RecoveredDefault();
            }

            if (HasInvalidBounds(state))
            {
                _logger.LogWarning(
                    "UI window state at {Path} has invalid bounds; using defaults",
                    StatePath);
                return RecoveredDefault();
            }

            UiWindowState normalized = state with
            {
                WindowState = NormalizeWindowState(state.WindowState),
                CompanionWidth = NormalizeCompanionWidth(state.CompanionWidth),
            };
            return new UiWindowStateLoadResult(normalized, false);
        }
        catch (FileNotFoundException)
        {
            return new UiWindowStateLoadResult(new UiWindowState(), false);
        }
        catch (DirectoryNotFoundException)
        {
            return new UiWindowStateLoadResult(new UiWindowState(), false);
        }
        catch (Exception ex) when (
            ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(
                ex,
                "Could not read UI window state at {Path}; using defaults",
                StatePath);
            return RecoveredDefault();
        }
    }

    public bool Save(UiWindowState state)
    {
        if (state is null)
        {
            _logger.LogWarning("Cannot save null UI window state");
            return false;
        }

        lock (_gate)
        {
            try
            {
                UiWindowState normalized = state with
                {
                    Version = CurrentVersion,
                    WindowState = NormalizeWindowState(state.WindowState),
                    CompanionWidth = NormalizeCompanionWidth(state.CompanionWidth),
                };
                string json = JsonSerializer.Serialize(normalized, JsonOptions);
                _fileStore.WriteText(StatePath, json);
                return true;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not save UI window state to {Path}",
                    StatePath);
                return false;
            }
        }
    }

    private static bool HasInvalidBounds(UiWindowState state)
    {
        return state.Width is int width && (width <= 0 || width > MaxBound)
            || state.Height is int height && (height <= 0 || height > MaxBound);
    }

    private static int? NormalizeCompanionWidth(int? width) =>
        width is int value ? UiWindowState.ClampCompanionWidth(value) : null;

    private static UiWindowStateLoadResult RecoveredDefault() =>
        new(new UiWindowState(), true);

    private static string NormalizeWindowState(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "normal";
        }

        return string.Equals(value.Trim(), "maximized", StringComparison.OrdinalIgnoreCase)
            ? "maximized"
            : "normal";
    }
}
