using System.Text;

namespace Backseat.Core.Memory;

/// <summary>
/// Fallback atomic UTF-8 text writer used when no IAtomicFileStore is supplied.
/// Mirrors Python memory/store.py::atomic_write_text.
/// </summary>
public static class MemoryAtomicFile
{
    private static readonly TimeSpan[] ReplaceBackoff =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
    ];

    public static void WriteText(string path, string content)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        string? parent = System.IO.Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string fileName = System.IO.Path.GetFileName(fullPath);
        string directory = parent ?? "";
        string tempPath = System.IO.Path.Combine(
            directory,
            $".{fileName}.{Guid.NewGuid():N}.tmp");
        bool moved = false;
        try
        {
            using (var stream = new FileStream(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    moved = true;
                    return;
                }
                catch (Exception ex) when (
                    (ex is IOException or UnauthorizedAccessException)
                    && attempt < ReplaceBackoff.Length)
                {
                    Thread.Sleep(ReplaceBackoff[attempt]);
                }
            }
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }
}
