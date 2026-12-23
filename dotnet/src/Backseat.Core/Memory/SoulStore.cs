using System.Reflection;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

public sealed record SoulDocument(
    string Path,
    string Content,
    long LastWriteTicks,
    long SizeBytes,
    bool Exists,
    bool IsDefault);

/// <summary>
/// Owner-controlled global SOUL.md storage. Seeds from the embedded canonical
/// template exactly once and never overwrites an existing file on seed.
/// </summary>
public sealed class SoulStore
{
    public const string FileName = "SOUL.md";
    public const int MaxBytes = 16 * 1024;

    private const string ResourceName = "Backseat.Core.Resources.Soul.SOUL.md";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lock = new();
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private SoulDocument? _lastDocument;
    private (long MtimeTicks, long Size)? _lastStat;

    public SoulStore(
        string soulPath,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(soulPath))
        {
            throw new ArgumentException("Soul path is required.", nameof(soulPath));
        }

        SoulPath = Path.GetFullPath(soulPath);
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public string SoulPath { get; }

    public event Action<SoulDocument>? SoulChanged;

    public static string LoadDefaultTemplate()
    {
        Assembly assembly = typeof(SoulStore).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(ResourceName)
            ?? FindResource(assembly);
        if (stream is null)
        {
            throw new InvalidOperationException(
                $"Embedded resource '{ResourceName}' was not found.");
        }

        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        string raw = reader.ReadToEnd();
        if (raw.Length > 0 && raw[0] == '\uFEFF')
        {
            raw = raw[1..];
        }

        return raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
    }

    public bool EnsureSeeded()
    {
        lock (_lock)
        {
            if (File.Exists(SoulPath))
            {
                return false;
            }

            string template = LoadDefaultTemplate();
            try
            {
                _fileStore.WriteText(SoulPath, template);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not seed {FileName}: {ex.Message}");
            }

            _lastDocument = BuildDocument(template, exists: true);
            _lastStat = FileStat();
            return true;
        }
    }

    public SoulDocument Read()
    {
        lock (_lock)
        {
            return ReadCore();
        }
    }

    public SoulDocument Save(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        SoulDocument document;
        bool changed;
        lock (_lock)
        {
            ValidateContent(content);
            bool previousExists = TryReadExistingContent(out string previousContent);
            changed = !previousExists
                || !string.Equals(previousContent, content, StringComparison.Ordinal);
            try
            {
                _fileStore.WriteText(SoulPath, content);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write {FileName}: {ex.Message}");
            }

            document = BuildDocument(content, exists: true);
            _lastDocument = document;
            _lastStat = (document.LastWriteTicks, document.SizeBytes);
        }

        if (changed)
        {
            SoulChanged?.Invoke(document);
        }

        return document;
    }

    public SoulDocument ResetToDefault()
    {
        return Save(LoadDefaultTemplate());
    }

    public SoulDocument? RefreshIfChanged()
    {
        SoulDocument? changedDocument;
        lock (_lock)
        {
            if (_lastDocument is null)
            {
                ReadCore();
                return null;
            }

            (long MtimeTicks, long Size)? currentStat = FileStat();
            if (currentStat == _lastStat)
            {
                return null;
            }

            SoulDocument previous = _lastDocument;
            SoulDocument document = ReadCore();
            bool changed = previous.Exists != document.Exists
                || !string.Equals(previous.Content, document.Content, StringComparison.Ordinal);
            if (!changed)
            {
                return null;
            }

            changedDocument = document;
        }

        SoulChanged?.Invoke(changedDocument);
        return changedDocument;
    }

    private bool TryReadExistingContent(out string content)
    {
        content = "";
        if (!File.Exists(SoulPath))
        {
            return false;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SoulPath);
            content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }

            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            return false;
        }
    }

    private SoulDocument ReadCore()
    {
        if (!File.Exists(SoulPath))
        {
            string fallback = LoadDefaultTemplate();
            SoulDocument missing = BuildDocument(fallback, exists: false);
            _lastDocument = missing;
            _lastStat = null;
            return missing;
        }

        string content;
        try
        {
            byte[] bytes = File.ReadAllBytes(SoulPath);
            content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            _logger.LogWarning("Could not read {FileName}: {Reason}", FileName, ex.Message);
            string fallback = LoadDefaultTemplate();
            SoulDocument unreadable = BuildDocument(fallback, exists: false);
            _lastDocument = unreadable;
            _lastStat = null;
            return unreadable;
        }

        SoulDocument document = BuildDocument(content, exists: true);
        _lastDocument = document;
        _lastStat = (document.LastWriteTicks, document.SizeBytes);
        return document;
    }

    private SoulDocument BuildDocument(string content, bool exists)
    {
        string template = LoadDefaultTemplate();
        (long MtimeTicks, long Size) stat = exists ? FileStat() ?? (0, 0) : (0, 0);
        long ticks = stat.MtimeTicks;
        long size = exists ? stat.Size : Encoding.UTF8.GetByteCount(content);
        return new SoulDocument(
            SoulPath,
            content,
            ticks,
            size,
            exists,
            string.Equals(content, template, StringComparison.Ordinal));
    }

    private (long MtimeTicks, long Size)? FileStat()
    {
        try
        {
            var info = new FileInfo(SoulPath);
            if (!info.Exists)
            {
                return null;
            }

            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return null;
        }
    }

    private static void ValidateContent(string content)
    {
        if (content.Contains('\0', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain null bytes");
        }

        if (content.Contains('\u2014', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain em dashes");
        }

        int bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > MaxBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must be at most {MaxBytes} bytes");
        }
    }

    private static Stream? FindResource(Assembly assembly)
    {
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(".SOUL.md", StringComparison.OrdinalIgnoreCase)
                && name.Contains(".Resources.Soul.", StringComparison.OrdinalIgnoreCase))
            {
                return assembly.GetManifestResourceStream(name);
            }
        }

        return null;
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
