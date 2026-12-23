using System.Buffers.Binary;
using System.Drawing;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Imaging;
using Backseat.Windows.Interop;

namespace Backseat.Windows.Capture;

/// <summary>Thrown when the Windows clipboard cannot be opened or written.</summary>
public sealed class ClipboardUnavailableException : Exception
{
    public ClipboardUnavailableException(string message)
        : base(message)
    {
    }

    public ClipboardUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Low-level Win32 clipboard seam so unit tests never mutate the developer's
/// live clipboard and can simulate busy locks, non-text data, and failures.
/// </summary>
public interface IClipboardWin32Api
{
    bool OpenClipboard(IntPtr hwndNewOwner);

    bool CloseClipboard();

    bool EmptyClipboard();

    bool IsClipboardFormatAvailable(uint format);

    IntPtr GetClipboardData(uint format);

    IntPtr SetClipboardData(uint format, IntPtr hMem);

    IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    IntPtr GlobalLock(IntPtr hMem);

    bool GlobalUnlock(IntPtr hMem);

    UIntPtr GlobalSize(IntPtr hMem);

    IntPtr GlobalFree(IntPtr hMem);

    /// <summary>Read up to maxChars UTF-16 code units from the locked block.</summary>
    string? ReadUnicode(IntPtr pointer, int maxChars);

    /// <summary>Write text plus a NUL terminator to the locked block.</summary>
    void WriteUnicode(IntPtr destination, string text);

    uint RegisterClipboardFormat(string formatName);

    /// <summary>Lock the global block, copy up to maxBytes, unlock; null on zero handle or lock failure.</summary>
    byte[]? ReadBytes(IntPtr hMem, int maxBytes);

    /// <summary>Win32 clipboard sequence number used to suppress self-copies.</summary>
    uint GetClipboardSequenceNumber() => 0;
}

/// <summary>
/// Direct Win32 CF_UNICODETEXT clipboard reader/writer. Safe to call from a
/// worker thread; never touches System.Windows.Clipboard.
/// </summary>
public sealed class ClipboardWin32 : IClipboard, IClipboardWriteNotifier
{
    public const uint CfUnicodeText = NativeMethods.CfUnicodeText;
    public const uint CfDib = 8;
    public const uint CfDibV5 = 17;
    public const uint GmemMoveable = NativeMethods.GmemMoveable;
    public const string PngFormatName = "PNG";
    public const int MaxClipboardImageBytes = 32 * 1024 * 1024;

    public const int DefaultRetries = 10;
    public const int DefaultRetryDelayMs = 15;

    private readonly IClipboardWin32Api _api;
    private readonly int _retries;
    private readonly int _retryDelayMs;
    private readonly Action<int> _sleep;
    private readonly IClock _clock;

    public event Action<ClipboardWriteRecord>? TextWritten;

    public ClipboardWin32()
        : this(
            new Win32ClipboardApi(),
            retries: DefaultRetries,
            retryDelayMs: DefaultRetryDelayMs,
            sleep: null,
            clock: null)
    {
    }

    public ClipboardWin32(
        IClipboardWin32Api api,
        int retries = DefaultRetries,
        int retryDelayMs = DefaultRetryDelayMs,
        Action<int>? sleep = null,
        IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _retries = Math.Max(0, retries);
        _retryDelayMs = Math.Max(0, retryDelayMs);
        _sleep = sleep ?? Thread.Sleep;
        _clock = clock ?? new SystemClock();
    }

    public string? ReadText(int maxChars = 12000)
    {
        if (maxChars <= 0)
        {
            return null;
        }

        if (!TryOpenClipboard())
        {
            return null;
        }

        try
        {
            if (!_api.IsClipboardFormatAvailable(CfUnicodeText))
            {
                return null;
            }

            IntPtr handle = _api.GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            IntPtr pointer = _api.GlobalLock(handle);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            string? raw;
            try
            {
                ulong blockBytes = _api.GlobalSize(handle).ToUInt64();
                ulong sizeChars = blockBytes / sizeof(char);
                ulong cap = (ulong)Math.Max(4L * maxChars, 4096L);
                int maxWchars = (int)Math.Min(sizeChars, Math.Min(cap, int.MaxValue));
                raw = maxWchars > 0 ? _api.ReadUnicode(pointer, maxWchars) : null;
            }
            finally
            {
                _api.GlobalUnlock(handle);
            }

            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            int nulIndex = raw.IndexOf('\0');
            if (nulIndex >= 0)
            {
                raw = raw[..nulIndex];
            }

            if (raw.Length == 0)
            {
                return null;
            }

            string normalized = raw
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Trim();
            if (normalized.Length == 0)
            {
                return null;
            }

            return normalized.Length > maxChars ? normalized[..maxChars] : normalized;
        }
        finally
        {
            _api.CloseClipboard();
        }
    }

    public void WriteText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryOpenClipboard())
        {
            throw new ClipboardUnavailableException("Could not open the Windows clipboard.");
        }

        try
        {
            if (!_api.EmptyClipboard())
            {
                throw new ClipboardUnavailableException("Could not empty the Windows clipboard.");
            }

            ulong byteCount = ((ulong)text.Length + 1UL) * sizeof(char);
            IntPtr handle = _api.GlobalAlloc(GmemMoveable, new UIntPtr(byteCount));
            if (handle == IntPtr.Zero)
            {
                throw new ClipboardUnavailableException("Could not allocate clipboard memory.");
            }

            bool transferred = false;
            try
            {
                IntPtr pointer = _api.GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    throw new ClipboardUnavailableException("Could not lock clipboard memory.");
                }

                try
                {
                    _api.WriteUnicode(pointer, text);
                }
                finally
                {
                    _api.GlobalUnlock(handle);
                }

                IntPtr result = _api.SetClipboardData(CfUnicodeText, handle);
                if (result == IntPtr.Zero)
                {
                    throw new ClipboardUnavailableException("Could not set Windows clipboard text.");
                }

                transferred = true;
            }
            finally
            {
                if (!transferred)
                {
                    _api.GlobalFree(handle);
                }
            }
        }
        finally
        {
            _api.CloseClipboard();
        }

        NotifyTextWritten(text);
    }

    private void NotifyTextWritten(string text)
    {
        Action<ClipboardWriteRecord>? handler = TextWritten;
        try
        {
            uint sequenceNumber = _api.GetClipboardSequenceNumber();
            if (handler is null)
            {
                return;
            }

            string normalized = text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Trim();
            var record = new ClipboardWriteRecord(
                sequenceNumber,
                normalized,
                _clock.MonotonicSeconds);
            foreach (Action<ClipboardWriteRecord> subscriber in handler.GetInvocationList().Cast<Action<ClipboardWriteRecord>>())
            {
                try
                {
                    subscriber(record);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Subscriber errors must never break user-facing copy actions.
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Notification failures must never break user-facing copy actions.
        }
    }

    public CapturedImage? ReadImage(ScreenConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!TryOpenClipboard())
        {
            return null;
        }

        try
        {
            Bitmap? bitmap = TryReadBitmap();
            if (bitmap is null)
            {
                return null;
            }

            try
            {
                return ImageCodec.EncodeCaptured(bitmap, config, _clock.MonotonicSeconds);
            }
            finally
            {
                bitmap.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            _api.CloseClipboard();
        }
    }

    private Bitmap? TryReadBitmap()
    {
        try
        {
            uint pngFormat = _api.RegisterClipboardFormat(PngFormatName);
            if (pngFormat != 0 && _api.IsClipboardFormatAvailable(pngFormat))
            {
                IntPtr handle = _api.GetClipboardData(pngFormat);
                byte[]? bytes = _api.ReadBytes(handle, MaxClipboardImageBytes);
                return bytes is { Length: > 0 } ? ImageCodec.Decode(bytes) : null;
            }

            uint dibFormat;
            if (_api.IsClipboardFormatAvailable(CfDibV5))
            {
                dibFormat = CfDibV5;
            }
            else if (_api.IsClipboardFormatAvailable(CfDib))
            {
                dibFormat = CfDib;
            }
            else
            {
                return null;
            }

            IntPtr dibHandle = _api.GetClipboardData(dibFormat);
            byte[]? dibBytes = _api.ReadBytes(dibHandle, MaxClipboardImageBytes);
            if (dibBytes is not { Length: > 0 })
            {
                return null;
            }

            byte[]? bmpBytes = ConvertDibToBmp(dibBytes);
            return bmpBytes is null ? null : ImageCodec.Decode(bmpBytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static byte[]? ConvertDibToBmp(byte[] dib)
    {
        if (dib.Length < 4)
        {
            return null;
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        if (headerSize == 0 || headerSize > (uint)dib.Length)
        {
            return null;
        }

        ulong fileSize = (ulong)dib.Length + 14UL;
        if (fileSize > uint.MaxValue)
        {
            return null;
        }

        ulong pixelOffset = 14UL + headerSize;
        if (pixelOffset > uint.MaxValue)
        {
            return null;
        }

        byte[] bmp = new byte[dib.Length + 14];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), (uint)fileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(6, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), (uint)pixelOffset);
        dib.CopyTo(bmp, 14);
        return bmp;
    }

    private bool TryOpenClipboard()
    {
        for (int attempt = 0; attempt < _retries; attempt++)
        {
            if (_api.OpenClipboard(IntPtr.Zero))
            {
                return true;
            }

            if (attempt < _retries - 1)
            {
                _sleep(_retryDelayMs);
            }
        }

        return false;
    }

    private sealed class Win32ClipboardApi : IClipboardWin32Api
    {
        public bool OpenClipboard(IntPtr hwndNewOwner) => NativeMethods.OpenClipboard(hwndNewOwner);

        public bool CloseClipboard() => NativeMethods.CloseClipboard();

        public bool EmptyClipboard() => NativeMethods.EmptyClipboard();

        public bool IsClipboardFormatAvailable(uint format) => NativeMethods.IsClipboardFormatAvailable(format);

        public IntPtr GetClipboardData(uint format) => NativeMethods.GetClipboardData(format);

        public IntPtr SetClipboardData(uint format, IntPtr hMem) => NativeMethods.SetClipboardData(format, hMem);

        public IntPtr GlobalAlloc(uint flags, UIntPtr bytes) => NativeMethods.GlobalAlloc(flags, bytes);

        public IntPtr GlobalLock(IntPtr hMem) => NativeMethods.GlobalLock(hMem);

        public bool GlobalUnlock(IntPtr hMem) => NativeMethods.GlobalUnlock(hMem);

        public UIntPtr GlobalSize(IntPtr hMem) => NativeMethods.GlobalSize(hMem);

        public IntPtr GlobalFree(IntPtr hMem) => NativeMethods.GlobalFree(hMem);

        public string? ReadUnicode(IntPtr pointer, int maxChars)
        {
            return maxChars > 0 ? Marshal.PtrToStringUni(pointer, maxChars) : string.Empty;
        }

        public void WriteUnicode(IntPtr destination, string text)
        {
            char[] buffer = new char[text.Length + 1];
            text.CopyTo(0, buffer, 0, text.Length);
            buffer[text.Length] = '\0';
            Marshal.Copy(buffer, 0, destination, buffer.Length);
        }

        public uint RegisterClipboardFormat(string formatName) =>
            NativeMethods.RegisterClipboardFormatW(formatName);

        public uint GetClipboardSequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

        public byte[]? ReadBytes(IntPtr hMem, int maxBytes)
        {
            if (hMem == IntPtr.Zero || maxBytes <= 0)
            {
                return null;
            }

            IntPtr pointer = NativeMethods.GlobalLock(hMem);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                ulong size = NativeMethods.GlobalSize(hMem).ToUInt64();
                int count = (int)Math.Min(size, (ulong)maxBytes);
                if (count <= 0)
                {
                    return [];
                }

                var buffer = new byte[count];
                Marshal.Copy(pointer, buffer, 0, count);
                return buffer;
            }
            finally
            {
                NativeMethods.GlobalUnlock(hMem);
            }
        }
    }
}
