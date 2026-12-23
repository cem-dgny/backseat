using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Extensions.Logging;

namespace Backseat.App.Services;

/// <summary>
/// Size-rotating UTF-8 (no BOM) line logger with crash log support and secret
/// redaction. Format: <c>YYYY-MM-DD HH:mm:ss.fff [LEVEL] [component] message</c>.
/// </summary>
public sealed class RotatingFileLogger : ILogger, ILoggerProvider, IDisposable
{
    public const long DefaultMaxBytes = 10L * 1024 * 1024;
    public const int DefaultMaxFiles = 5;
    public const string DefaultComponent = "app";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex EnvTokenRegex = new(
        @"BACKSEAT_MEM_TOKEN\s*=\s*[^\s""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HeaderTokenRegex = new(
        @"(X-Backseat-Mem-Token\s*:\s*)[^\s""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QueryTokenRegex = new(
        @"([?&](?:mem_)?token=)[^&\s]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly object _writeLock = new();
    private readonly object _secretLock = new();
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly string _defaultComponent;
    private readonly Func<DateTimeOffset> _now;
    private readonly List<Action> _detach = [];
    private TraceListener? _bindingListener;
    private bool _disposed;
    private bool _handlersAttached;

    public RotatingFileLogger(
        string? logDirectory = null,
        long maxBytes = DefaultMaxBytes,
        int maxFiles = DefaultMaxFiles,
        string? component = null,
        Func<DateTimeOffset>? now = null)
    {
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        if (maxFiles < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFiles));
        }

        LogDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? AppPaths.LogsDirectory
            : Path.GetFullPath(logDirectory);
        _maxBytes = maxBytes;
        _maxFiles = maxFiles;
        _defaultComponent = string.IsNullOrWhiteSpace(component) ? DefaultComponent : component;
        _now = now ?? (() => DateTimeOffset.Now);
        Directory.CreateDirectory(LogDirectory);
#if DEBUG
        AttachBindingTraceListener();
#endif
    }

    public static RotatingFileLogger? TryCreate(string? logDirectory, out Exception? error)
    {
        try
        {
            error = null;
            return new RotatingFileLogger(logDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex;
            return null;
        }
    }

    public string LogDirectory { get; }

    public string LogFilePath => Path.Combine(LogDirectory, "backseat.log");

    public string CrashLogPath => Path.Combine(LogDirectory, "crash.log");

    public long MaxBytes => _maxBytes;

    public int MaxFiles => _maxFiles;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public IDisposable BeginScope<TState>(TState state)
        where TState : notnull
    {
        return NullScope.Instance;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new CategoryLogger(this, ShortCategory(categoryName));
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        if (!IsEnabled(logLevel))
        {
            return;
        }

        string message = formatter(state, exception);
        Write(logLevel, _defaultComponent, message, exception);
    }

    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length < 4)
        {
            return;
        }

        lock (_secretLock)
        {
            _secrets.Add(secret);
        }
    }

    public void Debug(string component, string message) => Write(LogLevel.Debug, component, message, null);

    public void Info(string component, string message) => Write(LogLevel.Information, component, message, null);

    public void Warn(string component, string message, Exception? exception = null) =>
        Write(LogLevel.Warning, component, message, exception);

    public void Error(string component, string message, Exception? exception = null) =>
        Write(LogLevel.Error, component, message, exception);

    public void Log(string level, string component, string message, Exception? exception = null) =>
        Write(ParseLevel(level), component, message, exception);

    public void Write(string level, string component, string message, Exception? exception = null) =>
        Write(ParseLevel(level), component, message, exception);

    public void WriteCrash(Exception exception, string? source = null) =>
        RecordUnhandledException(exception, source);

    public void Write(LogLevel level, string? component, string message, Exception? exception = null)
    {
        if (_disposed || !IsEnabled(level))
        {
            return;
        }

        string resolvedComponent = string.IsNullOrWhiteSpace(component) ? _defaultComponent : component.Trim();
        string sanitized = Redact(message ?? string.Empty);
        string header = FormatLine(_now(), level, resolvedComponent, sanitized);

        var builder = new StringBuilder(header);
        builder.Append('\n');
        if (exception is not null)
        {
            string exceptionText = Redact(exception.ToString());
            builder.Append(exceptionText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            if (builder.Length == 0 || builder[^1] != '\n')
            {
                builder.Append('\n');
            }
        }

        byte[] bytes = Utf8NoBom.GetBytes(builder.ToString());
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded(bytes.Length);
                AppendAllBytes(LogFilePath, bytes);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Writes an unhandled exception to both crash.log and the main log.
    /// </summary>
    public void RecordUnhandledException(Exception exception, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string context = string.IsNullOrWhiteSpace(source) ? "unhandled" : source.Trim();
        string timestamp = FormatTimestamp(_now());
        string body = Redact(exception.ToString())
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var crash = new StringBuilder();
        crash.Append(timestamp)
            .Append(" [CRASH] [")
            .Append(context)
            .Append("] ")
            .Append(exception.GetType().FullName ?? "Exception")
            .Append(": ")
            .Append(Redact(exception.Message))
            .Append('\n')
            .Append(body)
            .Append('\n');
        byte[] crashBytes = Utf8NoBom.GetBytes(crash.ToString());

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(LogDirectory);
                AppendAllBytes(CrashLogPath, crashBytes);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        Write(LogLevel.Error, "crash", $"Unhandled exception in {context}: {exception.Message}", exception);
    }

    /// <summary>
    /// Attaches handlers for AppDomain, Dispatcher (when an Application is
    /// supplied), and TaskScheduler unhandled exceptions. Idempotent per logger.
    /// </summary>
    public void AttachGlobalHandlers(Application? application = null)
    {
        if (_handlersAttached)
        {
            return;
        }

        _handlersAttached = true;

        UnhandledExceptionEventHandler appDomainHandler = (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                RecordUnhandledException(ex, "AppDomain.UnhandledException");
            }
            else if (e.ExceptionObject is not null)
            {
                RecordUnhandledException(new InvalidOperationException(e.ExceptionObject.ToString()), "AppDomain.UnhandledException");
            }
        };
        AppDomain.CurrentDomain.UnhandledException += appDomainHandler;
        _detach.Add(() => AppDomain.CurrentDomain.UnhandledException -= appDomainHandler);

        EventHandler<UnobservedTaskExceptionEventArgs> taskHandler = (_, e) =>
        {
            if (e.Exception is not null)
            {
                RecordUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException");
            }

            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += taskHandler;
        _detach.Add(() => TaskScheduler.UnobservedTaskException -= taskHandler);

        if (application is not null)
        {
            System.Windows.Threading.DispatcherUnhandledExceptionEventHandler dispatcherHandler = (_, e) =>
            {
                RecordUnhandledException(e.Exception, "DispatcherUnhandledException");
            };
            application.DispatcherUnhandledException += dispatcherHandler;
            _detach.Add(() => application.DispatcherUnhandledException -= dispatcherHandler);
        }

        AttachBindingTraceListener();
    }

    /// <summary>
    /// Attaches a WPF data-binding trace listener that forwards binding warnings
    /// and errors to the log (used in Debug builds; safe to call repeatedly).
    /// </summary>
    public void AttachBindingTraceListener()
    {
        if (_bindingListener is not null)
        {
            return;
        }

#if DEBUG
        try
        {
            PresentationTraceSources.Refresh();
            var listener = new BindingTraceListener(this);
            TraceSource source = PresentationTraceSources.DataBindingSource;
            if (source.Switch.Level == SourceLevels.Off)
            {
                source.Switch.Level = SourceLevels.Warning;
            }

            source.Listeners.Add(listener);
            _bindingListener = listener;
            _detach.Add(() => source.Listeners.Remove(listener));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _ = ex;
        }
#endif
    }

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string[] secrets;
        lock (_secretLock)
        {
            secrets = [.. _secrets];
        }

        string result = text;
        foreach (string secret in secrets)
        {
            result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }

        result = EnvTokenRegex.Replace(result, "BACKSEAT_MEM_TOKEN=[REDACTED]");
        result = HeaderTokenRegex.Replace(result, "$1[REDACTED]");
        result = QueryTokenRegex.Replace(result, "$1[REDACTED]");
        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        foreach (Action detach in _detach)
        {
            try
            {
                detach();
            }
            catch (Exception)
            {
            }
        }

        _detach.Clear();
        _bindingListener = null;
        _handlersAttached = false;
    }

    private void RotateIfNeeded(int incomingBytes)
    {
        if (_maxFiles == 0)
        {
            if (File.Exists(LogFilePath))
            {
                File.Delete(LogFilePath);
            }

            return;
        }

        if (!File.Exists(LogFilePath))
        {
            return;
        }

        long existing;
        try
        {
            existing = new FileInfo(LogFilePath).Length;
        }
        catch (IOException)
        {
            return;
        }

        if (existing + incomingBytes <= _maxBytes)
        {
            return;
        }

        string oldest = RotatedPath(_maxFiles);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (int index = _maxFiles - 1; index >= 1; index--)
        {
            string from = RotatedPath(index);
            if (!File.Exists(from))
            {
                continue;
            }

            File.Move(from, RotatedPath(index + 1), overwrite: true);
        }

        File.Move(LogFilePath, RotatedPath(1), overwrite: true);
    }

    private string RotatedPath(int index)
    {
        return Path.Combine(LogDirectory, $"backseat.{index}.log");
    }

    private static void AppendAllBytes(string path, byte[] bytes)
    {
        using var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite,
            bufferSize: 4096,
            FileOptions.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: false);
    }

    private static string FormatLine(DateTimeOffset timestamp, LogLevel level, string component, string message)
    {
        string cleanMessage = (message ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        return $"{FormatTimestamp(timestamp)} [{LevelText(level)}] [{component}] {cleanMessage}";
    }

    private static string FormatTimestamp(DateTimeOffset timestamp)
    {
        return timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
    }

    private static LogLevel ParseLevel(string? level)
    {
        return (level ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "TRACE" => LogLevel.Trace,
            "DEBUG" => LogLevel.Debug,
            "INFO" or "INFORMATION" => LogLevel.Information,
            "WARN" or "WARNING" => LogLevel.Warning,
            "ERROR" or "ERR" => LogLevel.Error,
            "CRITICAL" or "FATAL" => LogLevel.Critical,
            _ => LogLevel.Information,
        };
    }

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARNING",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRITICAL",
        _ => "INFO",
    };

    private static string ShortCategory(string categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return DefaultComponent;
        }

        int lastDot = categoryName.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < categoryName.Length
            ? categoryName[(lastDot + 1)..]
            : categoryName;
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class CategoryLogger : ILogger
    {
        private readonly RotatingFileLogger _parent;
        private readonly string _component;

        public CategoryLogger(RotatingFileLogger parent, string component)
        {
            _parent = parent;
            _component = component;
        }

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => _parent.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _parent.Write(logLevel, _component, formatter(state, exception), exception);
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly RotatingFileLogger _logger;

        public BindingTraceListener(RotatingFileLogger logger)
        {
            _logger = logger;
        }

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                _logger.Write(LogLevel.Warning, "wpf-binding", message, null);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                _logger.Write(LogLevel.Warning, "wpf-binding", message, null);
            }
        }

        public override void TraceEvent(
            TraceEventCache? eventCache,
            string? source,
            TraceEventType eventType,
            int id,
            string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            LogLevel level = eventType is TraceEventType.Error or TraceEventType.Critical
                ? LogLevel.Error
                : LogLevel.Warning;
            _logger.Write(level, "wpf-binding", message, null);
        }
    }
}
