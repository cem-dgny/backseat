using System.Drawing;
using System.Runtime.InteropServices;
using Backseat.Windows.Interop;
using Backseat.Windows.Tests.Infrastructure;
using Xunit;

namespace Backseat.Windows.Tests.Interop;

public sealed class TrayIconServiceTests
{
    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NifMessage = 0x1;
    private const uint NifIcon = 0x2;
    private const uint NifTip = 0x4;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private static readonly IntPtr Owner = new(0x4000);
    private static readonly IntPtr MoreWParam = new(0x1234);

    private static Icon TestIcon() => new(IconPath());

    private static string IconPath() =>
        Path.Combine(TestEnvironment.RepositoryRoot, "dotnet", "src", "Backseat.App", "Assets", "Backseat.ico");

    [Fact]
    public void Tray_struct_size_matches_native_x64_notifyicondataw()
    {
        Assert.Equal(976, Marshal.SizeOf<TrayNotifyIconData>());
        Assert.Equal(0x8101, TrayIconService.TrayCallbackMessage);
        Assert.Equal(127, TrayIconService.MaxTooltipLength);
    }

    [Fact]
    public void Constructor_resolves_taskbar_created_message_without_adding_icon()
    {
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api);

        Assert.Equal(["TaskbarCreated"], api.RegisteredNames);
        Assert.Empty(api.Calls);
        Assert.False(tray.IsVisible);
    }

    [Fact]
    public void Show_adds_expected_data_and_is_idempotent()
    {
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api);

        tray.Show();
        tray.Show();

        (uint Message, TrayNotifyIconData Data) call = Assert.Single(api.Calls);
        Assert.Equal(NimAdd, call.Message);
        Assert.Equal(Marshal.SizeOf<TrayNotifyIconData>(), call.Data.CbSize);
        Assert.Equal(Owner, call.Data.HWnd);
        Assert.Equal(TrayIconService.IconId, call.Data.UId);
        Assert.Equal(NifMessage | NifIcon | NifTip, call.Data.UFlags);
        Assert.Equal((uint)TrayIconService.TrayCallbackMessage, call.Data.UCallbackMessage);
        Assert.Equal(icon.Handle, call.Data.HIcon);
        Assert.Equal("Backseat", call.Data.SzTip);
        Assert.Equal(string.Empty, call.Data.SzInfo);
        Assert.Equal(string.Empty, call.Data.SzInfoTitle);
        Assert.True(tray.IsVisible);
    }

    [Fact]
    public void Show_failure_leaves_hidden_and_taskbar_created_retries_when_wanted()
    {
        const int taskbarMessage = 0x9001;
        var api = new FakeTrayIconApi();
        api.PendingResults.Enqueue(false);
        api.PendingResults.Enqueue(true);
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api, taskbarMessage, 0x9002);

        tray.Show();
        Assert.False(tray.IsVisible);
        Assert.Equal(NimAdd, api.Calls[0].Message);

        Assert.True(tray.HandleMessage(taskbarMessage, IntPtr.Zero, IntPtr.Zero));
        Assert.True(tray.IsVisible);
        Assert.Equal(2, api.Calls.Count);
        Assert.Equal(NimAdd, api.Calls[1].Message);
        Assert.Equal("Backseat", api.Calls[1].Data.SzTip);
    }

    [Fact]
    public void Taskbar_created_is_ignored_when_api_returns_zero_or_not_wanted()
    {
        var zeroApi = new FakeTrayIconApi { TaskbarCreatedMessage = 0 };
        using Icon zeroIcon = TestIcon();
        using (var tray = new TrayIconService(Owner, zeroIcon, zeroApi))
        {
            tray.Show();
            Assert.False(tray.HandleMessage(0, IntPtr.Zero, IntPtr.Zero));
            Assert.Single(zeroApi.Calls);
        }

        const int taskbarMessage = 0x9003;
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using (var tray = new TrayIconService(Owner, icon, api, taskbarMessage, 0x9004))
        {
            tray.Hide();
            Assert.True(tray.HandleMessage(taskbarMessage, IntPtr.Zero, IntPtr.Zero));
            Assert.Empty(api.Calls);
            Assert.False(tray.IsVisible);

            tray.Show();
            tray.Hide();
            int callsAfterHide = api.Calls.Count;
            Assert.True(tray.HandleMessage(taskbarMessage, IntPtr.Zero, IntPtr.Zero));
            Assert.Equal(callsAfterHide, api.Calls.Count);
            Assert.False(tray.IsVisible);
        }
    }

    [Fact]
    public void UpdateTooltip_truncates_to_127_chars_and_normalizes_empty()
    {
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api);

        tray.UpdateTooltip(new string('x', 200));
        tray.Show();

        Assert.Equal(127, api.Calls[0].Data.SzTip.Length);
        Assert.Equal(new string('x', 127), api.Calls[0].Data.SzTip);

        tray.UpdateTooltip("Ready");
        (uint Message, TrayNotifyIconData Data) modify = api.Calls[1];
        Assert.Equal(NimModify, modify.Message);
        Assert.Equal(NifTip, modify.Data.UFlags);
        Assert.Equal("Ready", modify.Data.SzTip);
        Assert.Equal(Owner, modify.Data.HWnd);
        Assert.Equal(TrayIconService.IconId, modify.Data.UId);
        Assert.Equal(icon.Handle, modify.Data.HIcon);
        Assert.Equal((uint)TrayIconService.TrayCallbackMessage, modify.Data.UCallbackMessage);

        tray.UpdateTooltip(string.Empty);
        Assert.Equal("Backseat", api.Calls[2].Data.SzTip);

        tray.UpdateTooltip(null!);
        Assert.Equal("Backseat", api.Calls[3].Data.SzTip);
    }

    [Fact]
    public void UpdateTooltip_failure_keeps_previous_tooltip_and_logs_state()
    {
        const int taskbarMessage = 0x9005;
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api, taskbarMessage, 0x9006);
        tray.UpdateTooltip("Ready");
        tray.Show();
        api.PendingResults.Enqueue(false);
        api.PendingResults.Enqueue(true);

        tray.UpdateTooltip("Should not stick");
        Assert.Equal(NimModify, api.Calls[1].Message);
        Assert.True(tray.HandleMessage(taskbarMessage, IntPtr.Zero, IntPtr.Zero));

        Assert.Equal(NimAdd, api.Calls[2].Message);
        Assert.Equal("Ready", api.Calls[2].Data.SzTip);
        Assert.True(tray.IsVisible);
    }

    [Fact]
    public void HandleMessage_maps_clicks_and_ignores_unrelated_messages()
    {
        const int callbackMessage = 0x9007;
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api, 0x9008, callbackMessage);
        int left = 0;
        int right = 0;
        tray.LeftClick += () => left++;
        tray.RightClick += () => right++;

        Assert.True(tray.HandleMessage(callbackMessage, MoreWParam, new IntPtr(WmLButtonUp)));
        Assert.True(tray.HandleMessage(callbackMessage, IntPtr.Zero, new IntPtr(WmLButtonDblClk)));
        Assert.True(tray.HandleMessage(callbackMessage, IntPtr.Zero, new IntPtr(WmRButtonUp)));
        Assert.Equal(2, left);
        Assert.Equal(1, right);

        Assert.True(tray.HandleMessage(callbackMessage, IntPtr.Zero, new IntPtr((5L << 16) | WmLButtonUp)));
        Assert.Equal(3, left);

        Assert.True(tray.HandleMessage(callbackMessage, IntPtr.Zero, new IntPtr(0x0200)));
        Assert.Equal(3, left);
        Assert.Equal(1, right);
        Assert.False(tray.HandleMessage(0x1234, IntPtr.Zero, IntPtr.Zero));
    }

    [Fact]
    public void HandleMessage_swallows_click_handler_exceptions_and_calls_remaining_handlers()
    {
        const int callbackMessage = 0x9009;
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        using var tray = new TrayIconService(Owner, icon, api, 0x900A, callbackMessage);
        int second = 0;
        tray.LeftClick += () => throw new InvalidOperationException("handler failed");
        tray.LeftClick += () => second++;

        Assert.True(tray.HandleMessage(callbackMessage, IntPtr.Zero, new IntPtr(WmLButtonUp)));
        Assert.Equal(1, second);
    }

    [Fact]
    public void Hide_and_dispose_are_idempotent_and_send_one_delete()
    {
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        var tray = new TrayIconService(Owner, icon, api);
        tray.Hide();
        Assert.Empty(api.Calls);

        tray.Show();
        tray.Hide();
        tray.Hide();
        Assert.Equal(2, api.Calls.Count);
        Assert.Equal(NimAdd, api.Calls[0].Message);
        Assert.Equal(NimDelete, api.Calls[1].Message);
        Assert.False(tray.IsVisible);

        tray.Show();
        tray.Dispose();
        tray.Dispose();
        Assert.Equal(4, api.Calls.Count);
        Assert.Equal(2, api.Calls.Count(call => call.Message == NimAdd));
        Assert.Equal(2, api.Calls.Count(call => call.Message == NimDelete));
        Assert.False(tray.IsVisible);

        tray.Show();
        tray.Hide();
        tray.UpdateTooltip("Ignored");
        Assert.Equal(4, api.Calls.Count);
        Assert.False(tray.HandleMessage(TrayIconService.TrayCallbackMessage, IntPtr.Zero, new IntPtr(WmLButtonUp)));
    }

    [Fact]
    public void Dispose_before_show_does_not_send_delete()
    {
        var api = new FakeTrayIconApi();
        using Icon icon = TestIcon();
        var tray = new TrayIconService(Owner, icon, api);

        tray.Dispose();

        Assert.Empty(api.Calls);
    }

    [Fact]
    public void LoadIcon_loads_requested_sizes_and_falls_back_to_system_small_icon_size()
    {
        byte[] bytes = File.ReadAllBytes(IconPath());
        using var stream16 = new MemoryStream(bytes, writable: false);
        using (Icon icon16 = TrayIconService.LoadIcon(stream16, 16))
        {
            Assert.Equal(16, icon16.Width);
            Assert.Equal(16, icon16.Height);
        }

        using var stream32 = new MemoryStream(bytes, writable: false);
        using (Icon icon32 = TrayIconService.LoadIcon(stream32, 32))
        {
            Assert.Equal(32, icon32.Width);
            Assert.Equal(32, icon32.Height);
        }

        using var streamDefault = new MemoryStream(bytes, writable: false);
        using (Icon fallback = TrayIconService.LoadIcon(streamDefault, 0))
        {
            Assert.True(fallback.Width > 0);
            Assert.Equal(fallback.Width, fallback.Height);
        }

        Assert.Throws<ArgumentNullException>(() => TrayIconService.LoadIcon(null!));
    }

    private sealed class FakeTrayIconApi : ITrayIconApi
    {
        public List<(uint Message, TrayNotifyIconData Data)> Calls { get; } = [];

        public Queue<bool> PendingResults { get; } = new();

        public bool NotifyResult { get; set; } = true;

        public uint TaskbarCreatedMessage { get; set; } = 0xC001;

        public List<string> RegisteredNames { get; } = [];

        public bool ShellNotifyIcon(uint message, ref TrayNotifyIconData data)
        {
            Calls.Add((message, data));
            return PendingResults.Count > 0 ? PendingResults.Dequeue() : NotifyResult;
        }

        public uint RegisterWindowMessage(string name)
        {
            RegisteredNames.Add(name);
            return TaskbarCreatedMessage;
        }
    }
}
