using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.Core.Storage;

/// <summary>
/// Atomic UTF-8 (no BOM) text writer: sibling temp file, flush to disk, then
/// replace the target with Windows sharing-violation retries.
/// </summary>
public sealed class AtomicFileStore : IAtomicFileStore
{
    private static readonly int[] ReplaceBackoffMs = [50, 100, 200];
    private readonly Action<int, Exception>? _onReplaceRetry;
    private readonly Action<int>? _sleep;

    public AtomicFileStore()
        : this(null, null)
    {
    }

    internal AtomicFileStore(Action<int, Exception>? onReplaceRetry = null, Action<int>? sleep = null)
    {
        _onReplaceRetry = onReplaceRetry;
        _sleep = sleep;
    }

    public void WriteText(string path, string content)
    {
        WriteText(path, content, verifyTempPath: null);
    }

    internal void WriteText(
        string path,
        string content,
        Action<string>? verifyTempPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(content);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        Directory.CreateDirectory(directory);
        string fileName = Path.GetFileName(fullPath);
        string tempPath = Path.Combine(
            directory,
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $".{fileName}.{Guid.NewGuid():N}.tmp"));

        bool moved = false;
        try
        {
            verifyTempPath?.Invoke(tempPath);
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.None))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 4096, leaveOpen: true))
                {
                    writer.Write(content);
                    writer.Flush();
                }

                stream.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                verifyTempPath?.Invoke(tempPath);
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    moved = true;
                    break;
                }
                catch (Exception ex) when (attempt < ReplaceBackoffMs.Length && ex is IOException or UnauthorizedAccessException)
                {
                    _onReplaceRetry?.Invoke(attempt, ex);
                    (_sleep ?? Thread.Sleep)(ReplaceBackoffMs[attempt]);
                }
            }
        }
        finally
        {
            if (!moved)
            {
                TryDelete(tempPath);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temp file.
        }
    }
}
