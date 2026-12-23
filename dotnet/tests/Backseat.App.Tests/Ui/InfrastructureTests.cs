using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class InfrastructureTests
{
    [Fact]
    public void ObservableObject_raises_property_changed_only_when_value_changes()
    {
        var target = new SampleObservable();
        var names = new List<string?>();
        target.PropertyChanged += (_, args) => names.Add(args.PropertyName);

        Assert.False(target.SetValue(0));
        Assert.Empty(names);

        Assert.True(target.SetValue(7));
        Assert.False(target.SetValue(7));
        Assert.Equal([nameof(SampleObservable.Value)], names);

        Assert.True(target.SetValue(8));
        Assert.Equal([nameof(SampleObservable.Value), nameof(SampleObservable.Value)], names);

        target.RaiseExplicit("Other");
        Assert.Equal([nameof(SampleObservable.Value), nameof(SampleObservable.Value), "Other"], names);
    }

    [Fact]
    public void RelayCommand_executes_respects_can_execute_and_reports_errors()
    {
        int executions = 0;
        bool enabled = true;
        var command = new RelayCommand(() => executions++, () => enabled);

        Assert.True(command.CanExecute(null));
        int changed = 0;
        command.CanExecuteChanged += (_, _) => changed++;
        command.NotifyCanExecuteChanged();
        Assert.Equal(1, changed);

        enabled = false;
        Assert.False(command.CanExecute(null));

        command.Execute(null);
        Assert.Equal(1, executions);

        Exception? captured = null;
        var failing = new RelayCommand(() => throw new InvalidOperationException("boom"), onError: ex => captured = ex);
        failing.Execute(null);
        Assert.IsType<InvalidOperationException>(captured);
    }

    [Fact]
    public void RelayCommand_of_T_validates_and_passes_parameters()
    {
        var received = new List<int>();
        var command = new RelayCommand<int>(value => received.Add(value), value => value > 0);

        Assert.False(command.CanExecute(null));
        Assert.False(command.CanExecute("not-an-int"));
        Assert.False(command.CanExecute(0));
        Assert.True(command.CanExecute(5));

        command.Execute("not-an-int");
        command.Execute(4);
        Assert.Equal([4], received);

        var stringCommand = new RelayCommand<string>(_ => { });
        Assert.True(stringCommand.CanExecute(null));
    }

    [Fact]
    public async Task AsyncRelayCommand_guards_reentrancy_and_can_execute()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executions = 0;
        var command = new AsyncRelayCommand(() =>
        {
            executions++;
            return gate.Task;
        });

        int changed = 0;
        command.CanExecuteChanged += (_, _) => changed++;
        Task first = command.ExecuteAsync();
        Assert.True(command.IsRunning);
        Assert.False(command.CanExecute(null));

        await command.ExecuteAsync();
        Assert.Equal(1, executions);

        command.Execute(null);
        Assert.Equal(1, executions);

        gate.SetResult();
        await first;

        Assert.False(command.IsRunning);
        Assert.True(command.CanExecute(null));
        Assert.True(changed >= 2);
    }

    [Fact]
    public async Task AsyncRelayCommand_catches_exceptions_and_invokes_error_handler()
    {
        Exception? captured = null;
        var command = new AsyncRelayCommand(
            () => Task.FromException(new InvalidOperationException("boom")),
            onError: ex => captured = ex);

        await command.ExecuteAsync();

        Assert.IsType<InvalidOperationException>(captured);
        Assert.False(command.IsRunning);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task AsyncRelayCommand_of_T_handles_parameter_conversion_and_reentrancy()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<string>();
        var command = new AsyncRelayCommand<string>(value =>
        {
            received.Add(value);
            return gate.Task;
        });

        Assert.False(command.CanExecute(42));

        await command.ExecuteAsync(42);
        Assert.Empty(received);

        Task first = command.ExecuteAsync("poe2");
        Assert.True(command.IsRunning);
        Assert.Equal(["poe2"], received);

        await command.ExecuteAsync("ignored");
        Assert.Equal(["poe2"], received);

        gate.SetResult();
        await first;
        Assert.False(command.IsRunning);
    }

    [Fact]
    public async Task ImmediateUiDispatcher_runs_actions_inline_and_surfaces_faults()
    {
        IUiDispatcher dispatcher = new ImmediateUiDispatcher();
        Assert.True(dispatcher.CheckAccess());

        int calls = 0;
        dispatcher.BeginInvoke(() => calls++);
        await dispatcher.InvokeAsync(() => calls++);
        await dispatcher.InvokeAsync(() => Task.CompletedTask);
        int value = await dispatcher.InvokeAsync(() => 42);
        string asyncValue = await dispatcher.InvokeAsync(() => Task.FromResult("ok"));

        Assert.Equal(2, calls);
        Assert.Equal(42, value);
        Assert.Equal("ok", asyncValue);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.InvokeAsync(() => throw new InvalidOperationException("fault")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.InvokeAsync(() => { throw new InvalidOperationException("fault"); }));
    }

    [Fact]
    public void WpfUiDispatcher_uses_supplied_dispatcher()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var dispatcher = new WpfUiDispatcher(StaTestApplication.Dispatcher);
            Assert.True(dispatcher.CheckAccess());

            int calls = 0;
            dispatcher.BeginInvoke(() => calls++);
            int value = dispatcher.InvokeAsync(() => 7).GetAwaiter().GetResult();
            dispatcher.InvokeAsync(() => { calls++; }).GetAwaiter().GetResult();

            Assert.Equal(2, calls);
            Assert.Equal(7, value);
        });
    }

    [Fact]
    public void ToastService_shows_single_toast_and_auto_dismisses()
    {
        TimeSpan? capturedDelay = null;
        Action? capturedCallback = null;
        var timers = new List<CapturedTimer>();
        var service = new ToastService(
            new ImmediateUiDispatcher(),
            autoDismissDelay: TimeSpan.FromMilliseconds(3200),
            timerFactory: (delay, callback) =>
            {
                capturedDelay = delay;
                capturedCallback = callback;
                var timer = new CapturedTimer();
                timers.Add(timer);
                return timer;
            });

        ToastItem first = service.ShowInfo("Saved");
        Assert.Single(service.Toasts);
        Assert.Same(first, service.Toasts[0]);
        Assert.Equal("Saved", first.Message);
        Assert.Equal(ToastKind.Info, first.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(3200), capturedDelay);
        Assert.Equal(3200, ToastService.DefaultAutoDismissDelay.TotalMilliseconds);

        ToastItem second = service.ShowSuccess("Done", "save");
        Assert.Single(service.Toasts);
        Assert.Same(second, service.Toasts[0]);
        Assert.True(timers[0].Disposed);
        Assert.Equal(2, timers.Count);

        ToastItem duplicate = service.ShowSuccess("Done again", "save");
        Assert.Single(service.Toasts);
        Assert.Same(duplicate, service.Toasts[0]);
        Assert.Equal("Done again", duplicate.Message);
        Assert.True(timers[1].Disposed);

        capturedCallback?.Invoke();
        Assert.Empty(service.Toasts);
        Assert.True(timers[2].Disposed);

        ToastItem error = service.ShowError("Failed");
        Assert.Single(service.Toasts);
        Assert.Equal(ToastKind.Error, error.Kind);

        error.DismissCommand.Execute(null);
        Assert.Empty(service.Toasts);

        _ = service.ShowInfo("Cleared");
        service.Clear();
        Assert.Empty(service.Toasts);
        service.Dispose();
    }

    [Fact]
    public void ToastService_default_constructor_uses_immediate_dispatcher()
    {
        using var service = new ToastService();
        ToastItem item = service.ShowInfo("Hello");
        Assert.Single(service.Toasts);
        item.DismissCommand.Execute(null);
        Assert.Empty(service.Toasts);
    }

    [Theory]
    [InlineData(1100, AdaptiveState.Wide)]
    [InlineData(1099, AdaptiveState.Medium)]
    [InlineData(880, AdaptiveState.Medium)]
    [InlineData(879, AdaptiveState.Narrow)]
    [InlineData(700, AdaptiveState.Narrow)]
    [InlineData(699, AdaptiveState.Compact)]
    [InlineData(560, AdaptiveState.Compact)]
    public void AdaptiveStateHelper_matches_locked_thresholds(double width, AdaptiveState expected)
    {
        Assert.Equal(expected, AdaptiveStateHelper.FromWidth(width));
    }

    [Fact]
    public void AppView_defines_the_four_shell_destinations()
    {
        Assert.Equal(["Live", "Character", "Guides", "Settings"], Enum.GetNames<AppView>());
    }

    [Fact]
    public void Converters_map_visibility_bool_and_strings()
    {
        var boolConverter = new BoolToVisibilityConverter();
        Assert.Equal(Visibility.Visible, boolConverter.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, boolConverter.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, boolConverter.Convert(null, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, boolConverter.Convert(false, typeof(Visibility), "Invert", CultureInfo.InvariantCulture));
        Assert.Equal(true, boolConverter.ConvertBack(Visibility.Visible, typeof(bool), null, CultureInfo.InvariantCulture));

        var inverse = new InverseBoolToVisibilityConverter();
        Assert.Equal(Visibility.Collapsed, inverse.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, inverse.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(true, inverse.ConvertBack(Visibility.Collapsed, typeof(bool), null, CultureInfo.InvariantCulture));

        var empty = new NullOrEmptyToVisibilityConverter();
        Assert.Equal(Visibility.Collapsed, empty.Convert(null, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, empty.Convert(string.Empty, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, empty.Convert("   ", typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, empty.Convert("text", typeof(Visibility), null, CultureInfo.InvariantCulture));

        var equals = new StringEqualsConverter();
        Assert.Equal(true, equals.Convert("poe2", typeof(bool), "POE2", CultureInfo.InvariantCulture));
        Assert.Equal(false, equals.Convert("general", typeof(bool), "poe2", CultureInfo.InvariantCulture));
        Assert.Equal("poe2", equals.ConvertBack(true, typeof(string), "poe2", CultureInfo.InvariantCulture));
        Assert.Same(Binding.DoNothing, equals.ConvertBack(false, typeof(string), "poe2", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Converters_map_ui_state_and_rarity_to_locked_tokens()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var stateConverter = new UiStateToBrushConverter();
            AssertBrushColor(stateConverter, UiState.Ready, "#48b86e");
            AssertBrushColor(stateConverter, UiState.Listening, "#f0704f");
            AssertBrushColor(stateConverter, UiState.Thinking, "#e8ad3e");
            AssertBrushColor(stateConverter, UiState.Speaking, "#5b9cf6");
            AssertBrushColor(stateConverter, UiState.Starting, "#9ba2ad");
            AssertBrushColor(stateConverter, UiState.Error, "#f2555d");
            AssertBrushColor(stateConverter, null, "#8c929d");

            var rarityConverter = new RarityToBrushConverter();
            AssertRarityColor(rarityConverter, "Normal", "#d9dce2");
            AssertRarityColor(rarityConverter, "Magic", "#8eaaf2");
            AssertRarityColor(rarityConverter, "RARE", "#e7cf6f");
            AssertRarityColor(rarityConverter, "unique", "#de8c4c");
            AssertRarityColor(rarityConverter, "unknown", "#d9dce2");
        });
    }

    [Fact]
    public void RelativeTimeFormatter_formats_clock_relative_and_utc_timestamps()
    {
        Assert.Equal("0:00", RelativeTimeFormatter.FormatClock(0));
        Assert.Equal("0:00", RelativeTimeFormatter.FormatClock(-5));
        Assert.Equal("0:00", RelativeTimeFormatter.FormatClock(double.NaN));
        Assert.Equal("0:59", RelativeTimeFormatter.FormatClock(59.9));
        Assert.Equal("1:00", RelativeTimeFormatter.FormatClock(60));
        Assert.Equal("1:05", RelativeTimeFormatter.FormatClock(65));

        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("just now", RelativeTimeFormatter.FormatRelative(now.AddSeconds(-30), now));
        Assert.Equal("just now", RelativeTimeFormatter.FormatRelative(now.AddSeconds(30), now));
        Assert.Equal("2m ago", RelativeTimeFormatter.FormatRelative(now.AddMinutes(-2), now));
        Assert.Equal("3h ago", RelativeTimeFormatter.FormatRelative(now.AddHours(-3), now));
        Assert.Equal("1d ago", RelativeTimeFormatter.FormatRelative(now.AddDays(-1), now));
        Assert.Equal("yesterday", RelativeTimeFormatter.FormatRelative(now.AddDays(-1), now, useYesterday: true));
        Assert.Equal("2d ago", RelativeTimeFormatter.FormatRelative(now.AddDays(-2), now, useYesterday: true));

        Assert.Equal("just now", RelativeTimeFormatter.FormatRelative("2026-12-17T11:59:30Z", now));
        Assert.Equal("2m ago", RelativeTimeFormatter.FormatRelative("2026-12-17T11:58:00Z", now));
        Assert.Equal(string.Empty, RelativeTimeFormatter.FormatRelative("not-a-date", now));

        Assert.Equal("2026-12-17 10:05", RelativeTimeFormatter.FormatTimestamp("2026-12-17T10:05:00Z"));
        Assert.Equal("2026-12-17 10:05", RelativeTimeFormatter.FormatTimestamp("2026-12-17T12:05:00+02:00"));
        Assert.Equal(string.Empty, RelativeTimeFormatter.FormatTimestamp(null));
        Assert.Equal(string.Empty, RelativeTimeFormatter.FormatTimestamp("nope"));

        Assert.Equal("plain", RelativeTimeFormatter.ErrorText(new InvalidOperationException("plain")));
        Assert.NotEmpty(RelativeTimeFormatter.ErrorText(new Exception()));
    }

    private static void AssertBrushColor(UiStateToBrushConverter converter, object? state, string expectedHex)
    {
        var brush = Assert.IsAssignableFrom<SolidColorBrush>(
            converter.Convert(state, typeof(Brush), null, CultureInfo.InvariantCulture));
        Assert.Equal((Color)ColorConverter.ConvertFromString(expectedHex)!, brush.Color);
    }

    private static void AssertRarityColor(RarityToBrushConverter converter, string rarity, string expectedHex)
    {
        var brush = Assert.IsAssignableFrom<SolidColorBrush>(
            converter.Convert(rarity, typeof(Brush), null, CultureInfo.InvariantCulture));
        Assert.Equal((Color)ColorConverter.ConvertFromString(expectedHex)!, brush.Color);
    }

    private sealed class SampleObservable : ObservableObject
    {
        private int _value;

        public int Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        public bool SetValue(int value) => SetProperty(ref _value, value, nameof(Value));

        public void RaiseExplicit(string name) => OnPropertyChanged(name);
    }

    private sealed class CapturedTimer : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
        }
    }
}
