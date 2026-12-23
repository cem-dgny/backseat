using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Interop;

/// <summary>
/// Native NOTIFYICONDATAW layout. Declared at namespace level so unit test
/// seams can implement ITrayIconApi without referencing System.Windows.Forms.
/// </summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct TrayNotifyIconData
{
    public int CbSize;
    public IntPtr HWnd;
    public uint UId;
    public uint UFlags;
    public uint UCallbackMessage;
    public IntPtr HIcon;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string SzTip;

    public uint DwState;
    public uint DwStateMask;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string SzInfo;

    public uint UVersionOrTimeout;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    public string SzInfoTitle;

    public uint DwInfoFlags;
    public Guid GuidItem;
    public IntPtr HBalloonIcon;
}

public interface ITrayIconApi
{
    bool ShellNotifyIcon(uint message, ref TrayNotifyIconData data);

    uint RegisterWindowMessage(string name);
}

/// <summary>
/// Pure Win32 system tray icon built on Shell_NotifyIconW. The owner window
/// forwards WndProc messages to <see cref="HandleMessage"/>.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    public const uint IconId = 1;
    public const int TrayCallbackMessage = NativeMethods.WmApp + 0x101;
    public const int MaxTooltipLength = 127;
    public const string DefaultTooltip = "Backseat";

    private readonly object _gate = new();
    private readonly IntPtr _ownerHwnd;
    private readonly Icon _icon;
    private readonly ITrayIconApi _api;
    private readonly ILogger _logger;
    private readonly int _taskbarCreatedMessage;
    private readonly int _callbackMessage;

    private string _tooltip = DefaultTooltip;
    private bool _iconWanted;
    private bool _visible;
    private bool _disposed;

    public TrayIconService(IntPtr ownerHwnd, Icon icon, ITrayIconApi? api = null)
        : this(ownerHwnd, icon, api ?? new Win32TrayIconApi(), 0)
    {
    }

    public TrayIconService(
        IntPtr ownerHwnd,
        Icon icon,
        ITrayIconApi api,
        int taskbarCreatedMessage,
        int callbackMessage = TrayCallbackMessage)
        : this(ownerHwnd, icon, api, taskbarCreatedMessage, callbackMessage, null)
    {
    }

    internal TrayIconService(
        IntPtr ownerHwnd,
        Icon icon,
        ITrayIconApi api,
        int taskbarCreatedMessage,
        int callbackMessage,
        ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(icon);
        ArgumentNullException.ThrowIfNull(api);
        _ownerHwnd = ownerHwnd;
        _icon = icon;
        _api = api;
        _logger = logger ?? NullLogger.Instance;
        _callbackMessage = callbackMessage;
        _taskbarCreatedMessage = taskbarCreatedMessage != 0
            ? taskbarCreatedMessage
            : unchecked((int)api.RegisterWindowMessage("TaskbarCreated"));
    }

    public event Action? LeftClick;

    public event Action? RightClick;

    public bool IsVisible
    {
        get
        {
            lock (_gate)
            {
                return _visible;
            }
        }
    }

    public void Show()
    {
        lock (_gate)
        {
            if (_disposed || _visible)
            {
                return;
            }

            _iconWanted = true;
            if (TryAddLocked())
            {
                _visible = true;
            }
        }
    }

    public void UpdateTooltip(string toolTip)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            string text = NormalizeTooltip(toolTip);
            if (_visible && !TryModifyTooltipLocked(text))
            {
                return;
            }

            _tooltip = text;
        }
    }

    public void Hide()
    {
        lock (_gate)
        {
            _iconWanted = false;
            if (!_visible)
            {
                return;
            }

            TrayNotifyIconData data = BuildDataLocked(_tooltip, NativeMethods.NifTip);
            if (!_api.ShellNotifyIcon(NativeMethods.NimDelete, ref data))
            {
                _logger.LogWarning("Failed to remove system tray icon");
            }

            _visible = false;
        }
    }

    public bool HandleMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        Action? callback = null;
        lock (_gate)
        {
            if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
            {
                if (_iconWanted && !_disposed)
                {
                    _visible = TryAddLocked();
                }

                return true;
            }

            if (msg != _callbackMessage)
            {
                return false;
            }

            if (_disposed)
            {
                return false;
            }

            uint notifyMessage = (uint)(lParam.ToInt64() & 0xFFFF);
            if (notifyMessage == NativeMethods.WmLButtonUp || notifyMessage == NativeMethods.WmLButtonDblClk)
            {
                callback = LeftClick;
            }
            else if (notifyMessage == NativeMethods.WmRButtonUp)
            {
                callback = RightClick;
            }
        }

        if (callback is null)
        {
            return true;
        }

        foreach (Action handler in callback.GetInvocationList())
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "System tray click callback failed");
            }
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_visible)
            {
                TrayNotifyIconData data = BuildDataLocked(_tooltip, NativeMethods.NifTip);
                if (!_api.ShellNotifyIcon(NativeMethods.NimDelete, ref data))
                {
                    _logger.LogWarning("Failed to remove system tray icon");
                }

                _visible = false;
            }

            _iconWanted = false;
            _disposed = true;
        }
    }

    public static Icon LoadIcon(Stream icoStream, int sizePixels = 0)
    {
        ArgumentNullException.ThrowIfNull(icoStream);
        if (sizePixels <= 0)
        {
            sizePixels = NativeMethods.GetSystemMetrics(NativeMethods.SmCxSmIcon);
            if (sizePixels <= 0)
            {
                sizePixels = 32;
            }
        }

        return new Icon(icoStream, new Size(sizePixels, sizePixels));
    }

    private bool TryAddLocked()
    {
        TrayNotifyIconData data = BuildDataLocked(
            _tooltip,
            NativeMethods.NifMessage | NativeMethods.NifIcon | NativeMethods.NifTip);
        if (_api.ShellNotifyIcon(NativeMethods.NimAdd, ref data))
        {
            return true;
        }

        _logger.LogWarning("Failed to add system tray icon");
        return false;
    }

    private bool TryModifyTooltipLocked(string text)
    {
        TrayNotifyIconData data = BuildDataLocked(text, NativeMethods.NifTip);
        if (_api.ShellNotifyIcon(NativeMethods.NimModify, ref data))
        {
            return true;
        }

        _logger.LogWarning("Failed to update system tray tooltip");
        return false;
    }

    private TrayNotifyIconData BuildDataLocked(string toolTip, uint flags) => new()
    {
        CbSize = Marshal.SizeOf<TrayNotifyIconData>(),
        HWnd = _ownerHwnd,
        UId = IconId,
        UFlags = flags,
        UCallbackMessage = unchecked((uint)_callbackMessage),
        HIcon = _icon.Handle,
        SzTip = toolTip,
        SzInfo = string.Empty,
        SzInfoTitle = string.Empty,
        GuidItem = Guid.Empty,
    };

    private static string NormalizeTooltip(string? toolTip)
    {
        string text = toolTip ?? string.Empty;
        if (text.Length == 0)
        {
            return DefaultTooltip;
        }

        return text.Length > MaxTooltipLength ? text[..MaxTooltipLength] : text;
    }

    private sealed class Win32TrayIconApi : ITrayIconApi
    {
        public bool ShellNotifyIcon(uint message, ref TrayNotifyIconData data) =>
            NativeMethods.ShellNotifyIcon(message, ref data);

        public uint RegisterWindowMessage(string name) =>
            NativeMethods.RegisterWindowMessageW(name);
    }
}
