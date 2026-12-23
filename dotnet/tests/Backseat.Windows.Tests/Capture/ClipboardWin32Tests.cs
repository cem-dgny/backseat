using System.Drawing;
using System.Drawing.Imaging;
using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Backseat.Windows.Imaging;
using Xunit;

namespace Backseat.Windows.Tests.Capture;

public sealed class ClipboardWin32Tests
{
    [Fact]
    public void ReadText_normalizes_newlines_trims_and_closes_clipboard()
    {
        var api = new FakeClipboardApi
        {
            StoredText = "Item Class: Boots\r\nRarity: Rare\r\nName: Storm\r",
        };
        var clipboard = Create(api);

        string? text = clipboard.ReadText();

        Assert.Equal("Item Class: Boots\nRarity: Rare\nName: Storm", text);
        Assert.Equal(1, api.OpenCalls);
        Assert.Equal(1, api.CloseCalls);
        Assert.Equal(1, api.UnlockCalls);
        Assert.Equal(ClipboardWin32.CfUnicodeText, api.LastFormat);
    }

    [Fact]
    public void ReadText_truncates_to_max_chars_after_normalization()
    {
        var api = new FakeClipboardApi { StoredText = "  abcdefghijklmnop  " };
        var clipboard = Create(api);

        Assert.Equal("abcdef", clipboard.ReadText(maxChars: 6));
    }

    [Fact]
    public void ReadText_stops_at_nul_terminator()
    {
        var api = new FakeClipboardApi { StoredText = "Visible\0Hidden" };
        var clipboard = Create(api);

        Assert.Equal("Visible", clipboard.ReadText());
    }

    [Fact]
    public void ReadText_bounds_read_by_global_size_and_caps_huge_blocks()
    {
        var small = new FakeClipboardApi
        {
            StoredText = "ABCDEFGHIJ",
            StoredSizeBytes = 4 * sizeof(char),
        };
        Assert.Equal("ABCD", Create(small).ReadText(maxChars: 5));

        var huge = new FakeClipboardApi
        {
            StoredText = new string('Z', 10000),
            StoredSizeBytes = 100000 * sizeof(char),
        };
        string? result = Create(huge).ReadText(maxChars: 5);
        Assert.Equal("ZZZZZ", result);
        Assert.Equal(4096, huge.LastReadMaxChars);
    }

    [Fact]
    public void ReadText_retries_busy_open_with_backoff_then_succeeds()
    {
        var delays = new List<int>();
        var api = new FakeClipboardApi
        {
            OpenFailuresRemaining = 2,
            StoredText = "recovered",
        };
        var clipboard = new ClipboardWin32(api, retries: 3, retryDelayMs: 15, sleep: delays.Add);

        string? text = clipboard.ReadText();

        Assert.Equal("recovered", text);
        Assert.Equal(3, api.OpenCalls);
        Assert.Equal(new[] { 15, 15 }, delays);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void ReadText_returns_null_and_never_closes_when_open_keeps_failing()
    {
        var delays = new List<int>();
        var api = new FakeClipboardApi { OpenFailuresRemaining = 10 };
        var clipboard = new ClipboardWin32(api, retries: 3, retryDelayMs: 15, sleep: delays.Add);

        Assert.Null(clipboard.ReadText());
        Assert.Equal(3, api.OpenCalls);
        Assert.Equal(2, delays.Count);
        Assert.Equal(0, api.CloseCalls);
    }

    [Fact]
    public void ReadText_returns_null_for_empty_whitespace_or_non_text_clipboard()
    {
        Assert.Null(Create(new FakeClipboardApi { Available = false }).ReadText());
        Assert.Null(Create(new FakeClipboardApi { StoredText = string.Empty }).ReadText());
        Assert.Null(Create(new FakeClipboardApi { StoredText = " \r\n\t " }).ReadText());
        Assert.Null(Create(new FakeClipboardApi { StoredText = "\0trailing" }).ReadText());
        Assert.Null(Create(new FakeClipboardApi { Handle = IntPtr.Zero }).ReadText());

        var unavailable = new FakeClipboardApi { Available = false };
        Assert.Null(Create(unavailable).ReadText());
        Assert.Equal(1, unavailable.CloseCalls);
        Assert.Equal(0, unavailable.UnlockCalls);
    }

    [Fact]
    public void ReadText_returns_null_when_global_lock_fails_and_still_closes()
    {
        var api = new FakeClipboardApi { StoredText = "x", LockResult = IntPtr.Zero };
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadText());
        Assert.Equal(1, api.CloseCalls);
        Assert.Equal(0, api.UnlockCalls);
    }

    [Fact]
    public void ReadText_non_positive_max_chars_returns_null_without_opening()
    {
        var api = new FakeClipboardApi { StoredText = "text" };

        Assert.Null(Create(api).ReadText(maxChars: 0));
        Assert.Equal(0, api.OpenCalls);
    }

    [Fact]
    public void WriteText_preserves_text_exactly_and_transfers_handle()
    {
        const string text = "Line one\r\nLine two \u00e9 \ud83d\ude00";
        var api = new FakeClipboardApi();
        var clipboard = Create(api);

        clipboard.WriteText(text);

        Assert.Equal(text, api.WrittenText);
        Assert.Equal(1, api.EmptyCalls);
        Assert.Equal(1, api.UnlockCalls);
        Assert.Equal(1, api.CloseCalls);
        Assert.Equal(0, api.FreeCalls);
        Assert.Equal(ClipboardWin32.CfUnicodeText, api.SetFormat);
        Assert.Equal(((ulong)text.Length + 1UL) * sizeof(char), api.AllocBytes);
    }

    [Fact]
    public void WriteText_throws_and_never_closes_when_clipboard_busy()
    {
        var delays = new List<int>();
        var api = new FakeClipboardApi { OpenFailuresRemaining = 10 };
        var clipboard = new ClipboardWin32(api, retries: 3, retryDelayMs: 15, sleep: delays.Add);

        Assert.Throws<ClipboardUnavailableException>(() => clipboard.WriteText("hello"));
        Assert.Equal(3, api.OpenCalls);
        Assert.Equal(2, delays.Count);
        Assert.Equal(0, api.CloseCalls);
    }

    [Fact]
    public void WriteText_throws_and_frees_handle_when_set_clipboard_data_fails()
    {
        var api = new FakeClipboardApi { SetDataSucceeds = false };

        Assert.Throws<ClipboardUnavailableException>(() => Create(api).WriteText("hello"));
        Assert.Equal(1, api.FreeCalls);
        Assert.Equal(1, api.UnlockCalls);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void WriteText_throws_and_frees_handle_when_lock_fails()
    {
        var api = new FakeClipboardApi { LockResult = IntPtr.Zero };

        Assert.Throws<ClipboardUnavailableException>(() => Create(api).WriteText("hello"));
        Assert.Equal(1, api.FreeCalls);
        Assert.Equal(0, api.UnlockCalls);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void WriteText_throws_when_empty_clipboard_fails()
    {
        var api = new FakeClipboardApi { EmptySucceeds = false };

        Assert.Throws<ClipboardUnavailableException>(() => Create(api).WriteText("hello"));
        Assert.Equal(0, api.FreeCalls);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void WriteText_null_throws_argument_null()
    {
        Assert.Throws<ArgumentNullException>(() => Create(new FakeClipboardApi()).WriteText(null!));
    }

    [Fact]
    public void Default_retry_window_recovers_from_brief_clipboard_lock()
    {
        var delays = new List<int>();
        var api = new FakeClipboardApi
        {
            OpenFailuresRemaining = ClipboardWin32.DefaultRetries - 1,
            StoredText = "recovered after lock",
        };
        var clipboard = new ClipboardWin32(api, retryDelayMs: ClipboardWin32.DefaultRetryDelayMs, sleep: delays.Add);

        string? text = clipboard.ReadText();

        Assert.Equal("recovered after lock", text);
        Assert.Equal(ClipboardWin32.DefaultRetries, api.OpenCalls);
        Assert.Equal(ClipboardWin32.DefaultRetries - 1, delays.Count);
        Assert.All(delays, delay => Assert.Equal(ClipboardWin32.DefaultRetryDelayMs, delay));
    }

    [Fact]
    public void ReadImage_null_config_throws_argument_null()
    {
        var clipboard = Create(new FakeClipboardApi());

        Assert.Throws<ArgumentNullException>(() => clipboard.ReadImage(null!));
    }

    [Fact]
    public void ReadImage_reads_png_prefers_it_over_dib_and_encodes_with_config_and_clock()
    {
        using Bitmap source = GradientBitmap(64, 32);
        byte[] png = EncodePng(source);
        var api = new FakeClipboardApi { BytesToRead = png };
        api.AvailableImageFormats.Add(api.PngFormat);
        api.AvailableImageFormats.Add(ClipboardWin32.CfDib);
        var clock = new FixedClock { MonotonicSeconds = 12.5 };
        var clipboard = new ClipboardWin32(api, retries: 3, retryDelayMs: 15, sleep: _ => { }, clock: clock);
        var config = new ScreenConfig { MaxWidth = 32, Format = "png", Quality = 85 };

        CapturedImage? result = clipboard.ReadImage(config);

        Assert.NotNull(result);
        Assert.Equal("image/png", result!.Mime);
        Assert.Equal(32, result.Width);
        Assert.Equal(16, result.Height);
        Assert.Equal(12.5, result.CapturedAt);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, result.Data[..4]);
        Assert.Equal(ClipboardWin32.MaxClipboardImageBytes, api.LastReadMaxBytes);
        Assert.Equal(ClipboardWin32.PngFormatName, api.LastRegisteredFormat);
        Assert.DoesNotContain(ClipboardWin32.CfDib, api.GetDataFormats);
        Assert.Equal(0, api.EmptyCalls);
        Assert.Equal(0u, api.SetFormat);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void ReadImage_reads_dib_by_prepending_bmp_file_header()
    {
        using Bitmap source = GradientBitmap(40, 20);
        byte[] dib = EncodeDib(source);
        var api = new FakeClipboardApi { BytesToRead = dib };
        api.AvailableImageFormats.Add(ClipboardWin32.CfDib);
        var clipboard = Create(api, new FixedClock { MonotonicSeconds = 3.0 });
        var config = new ScreenConfig { MaxWidth = 20, Format = "jpeg", Quality = 80 };

        CapturedImage? result = clipboard.ReadImage(config);

        Assert.NotNull(result);
        Assert.Equal("image/jpeg", result!.Mime);
        Assert.Equal(20, result.Width);
        Assert.Equal(10, result.Height);
        Assert.Equal(3.0, result.CapturedAt);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, result.Data[..2]);
        Assert.Contains(ClipboardWin32.CfDib, api.GetDataFormats);
        Assert.DoesNotContain(ClipboardWin32.CfDibV5, api.GetDataFormats);
        Assert.Equal(1, api.CloseCalls);
        Assert.Equal(0, api.EmptyCalls);
        Assert.Equal(0u, api.SetFormat);
    }

    [Fact]
    public void ReadImage_prefers_dibv5_when_both_dib_formats_are_available()
    {
        using Bitmap source = GradientBitmap(16, 16);
        byte[] dib = EncodeDib(source);
        var api = new FakeClipboardApi { BytesToRead = dib };
        api.AvailableImageFormats.Add(ClipboardWin32.CfDib);
        api.AvailableImageFormats.Add(ClipboardWin32.CfDibV5);
        var clipboard = Create(api);

        CapturedImage? result = clipboard.ReadImage(new ScreenConfig { MaxWidth = 16, Format = "png" });

        Assert.NotNull(result);
        Assert.Contains(ClipboardWin32.CfDibV5, api.GetDataFormats);
        Assert.DoesNotContain(ClipboardWin32.CfDib, api.GetDataFormats);
    }

    [Fact]
    public void ReadImage_returns_null_when_no_image_format_is_available()
    {
        var api = new FakeClipboardApi();
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Empty(api.GetDataFormats);
        Assert.Equal(1, api.CloseCalls);
        Assert.Equal(0, api.EmptyCalls);
    }

    [Fact]
    public void ReadImage_returns_null_when_png_bytes_fail_to_decode_and_still_closes()
    {
        var api = new FakeClipboardApi { BytesToRead = [1, 2, 3, 4] };
        api.AvailableImageFormats.Add(api.PngFormat);
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void ReadImage_returns_null_for_empty_or_truncated_dib()
    {
        var api = new FakeClipboardApi { BytesToRead = [1, 2] };
        api.AvailableImageFormats.Add(ClipboardWin32.CfDib);
        var clipboard = Create(api);
        Assert.Null(clipboard.ReadImage(new ScreenConfig()));

        api.BytesToRead = [0x28, 0x00, 0x00, 0x00, 0x01];
        Assert.Null(clipboard.ReadImage(new ScreenConfig()));

        api.BytesToRead = null;
        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
    }

    [Fact]
    public void ReadImage_returns_null_when_png_format_registration_returns_zero()
    {
        var api = new FakeClipboardApi { PngFormat = 0, BytesToRead = [1, 2, 3] };
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Equal(0, api.LastReadMaxBytes);
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void ReadImage_swallows_read_errors_and_closes_clipboard()
    {
        var api = new FakeClipboardApi { ReadBytesError = new IOException("clipboard read failed") };
        api.AvailableImageFormats.Add(api.PngFormat);
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Equal(1, api.CloseCalls);
    }

    [Fact]
    public void ReadImage_returns_null_without_closing_when_clipboard_busy()
    {
        var api = new FakeClipboardApi { OpenFailuresRemaining = 10 };
        api.AvailableImageFormats.Add(api.PngFormat);
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Equal(0, api.CloseCalls);
    }

    [Fact]
    public void ReadImage_returns_null_when_clipboard_handle_is_zero()
    {
        var api = new FakeClipboardApi { BytesToRead = [1, 2, 3], ImageHandle = IntPtr.Zero };
        api.AvailableImageFormats.Add(api.PngFormat);
        var clipboard = Create(api);

        Assert.Null(clipboard.ReadImage(new ScreenConfig()));
        Assert.Equal(ClipboardWin32.MaxClipboardImageBytes, api.LastReadMaxBytes);
        Assert.Equal(1, api.CloseCalls);
    }

    private static ClipboardWin32 Create(FakeClipboardApi api, IClock? clock = null)
    {
        return new ClipboardWin32(api, retries: 3, retryDelayMs: 15, sleep: _ => { }, clock: clock);
    }

    private static byte[] EncodePng(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static byte[] EncodeDib(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        return stream.ToArray()[14..];
    }

    private static Bitmap GradientBitmap(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int value = Math.Min(255, 10 + (x * 240 / Math.Max(1, width - 1)));
                bitmap.SetPixel(x, y, Color.FromArgb(value, value / 2, 255 - value));
            }
        }

        return bitmap;
    }

    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds { get; set; }

        public double UnixSeconds => MonotonicSeconds;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }

    private sealed class FakeClipboardApi : IClipboardWin32Api
    {
        public int OpenFailuresRemaining { get; set; }

        public bool Available { get; set; } = true;

        public IntPtr Handle { get; set; } = new(0x1234);

        public IntPtr ImageHandle { get; set; } = new(0x2234);

        public IntPtr LockResult { get; set; } = new(0x5678);

        public string StoredText { get; set; } = string.Empty;

        public int? StoredSizeBytes { get; set; }

        public int LastReadMaxChars { get; private set; } = -1;

        public uint LastFormat { get; private set; }

        public uint SetFormat { get; private set; }

        public ulong AllocBytes { get; private set; }

        public bool SetDataSucceeds { get; set; } = true;

        public bool EmptySucceeds { get; set; } = true;

        public string? WrittenText { get; private set; }

        public int OpenCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public int EmptyCalls { get; private set; }

        public int UnlockCalls { get; private set; }

        public int FreeCalls { get; private set; }

        public uint PngFormat { get; set; } = 0xC123;

        public HashSet<uint> AvailableImageFormats { get; } = [];

        public List<uint> GetDataFormats { get; } = [];

        public byte[]? BytesToRead { get; set; }

        public int LastReadMaxBytes { get; private set; }

        public string? LastRegisteredFormat { get; private set; }

        public Exception? ReadBytesError { get; set; }

        public uint RegisterClipboardFormat(string formatName)
        {
            LastRegisteredFormat = formatName;
            return formatName == ClipboardWin32.PngFormatName ? PngFormat : 0;
        }

        public byte[]? ReadBytes(IntPtr hMem, int maxBytes)
        {
            LastReadMaxBytes = maxBytes;
            if (ReadBytesError is not null)
            {
                throw ReadBytesError;
            }

            if (hMem == IntPtr.Zero || BytesToRead is null || maxBytes <= 0)
            {
                return null;
            }

            int count = Math.Min(BytesToRead.Length, maxBytes);
            return BytesToRead[..count];
        }

        public bool OpenClipboard(IntPtr hwndNewOwner)
        {
            OpenCalls++;
            if (OpenFailuresRemaining > 0)
            {
                OpenFailuresRemaining--;
                return false;
            }

            return true;
        }

        public bool CloseClipboard()
        {
            CloseCalls++;
            return true;
        }

        public bool EmptyClipboard()
        {
            EmptyCalls++;
            return EmptySucceeds;
        }

        public bool IsClipboardFormatAvailable(uint format)
        {
            LastFormat = format;
            if (format == ClipboardWin32.CfUnicodeText)
            {
                return Available;
            }

            return AvailableImageFormats.Contains(format);
        }

        public IntPtr GetClipboardData(uint format)
        {
            LastFormat = format;
            GetDataFormats.Add(format);
            return format == ClipboardWin32.CfUnicodeText ? Handle : ImageHandle;
        }

        public IntPtr SetClipboardData(uint format, IntPtr hMem)
        {
            SetFormat = format;
            return SetDataSucceeds ? hMem : IntPtr.Zero;
        }

        public IntPtr GlobalAlloc(uint flags, UIntPtr bytes)
        {
            AllocBytes = bytes.ToUInt64();
            return new IntPtr(0x9999);
        }

        public IntPtr GlobalLock(IntPtr hMem) => LockResult;

        public bool GlobalUnlock(IntPtr hMem)
        {
            UnlockCalls++;
            return true;
        }

        public UIntPtr GlobalSize(IntPtr hMem)
        {
            ulong size = StoredSizeBytes.HasValue
                ? (ulong)StoredSizeBytes.Value
                : ((ulong)StoredText.Length + 1UL) * sizeof(char);
            return new UIntPtr(size);
        }

        public IntPtr GlobalFree(IntPtr hMem)
        {
            FreeCalls++;
            return IntPtr.Zero;
        }

        public string? ReadUnicode(IntPtr pointer, int maxChars)
        {
            LastReadMaxChars = maxChars;
            return maxChars >= StoredText.Length ? StoredText : StoredText[..maxChars];
        }

        public void WriteUnicode(IntPtr destination, string text)
        {
            WrittenText = text;
        }
    }
}
