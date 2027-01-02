using Backseat.App.ViewModels;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CompanionEffortSelectorTests
{
    private const string BaseAgyModel = "gemini-pro-orchestrator";

    private static (CompanionViewModel Vm, FakeConfigService Config, ToastService Toasts) CreateHarness(
        ConfigView? initialConfig = null,
        Func<ConfigPatch, Task<ConfigPatchResult>>? patchHandler = null)
    {
        var config = new FakeConfigService(initialConfig ?? SettingsHarness.CreateConfig())
        {
            PatchHandler = patchHandler,
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            config: config,
            toasts: toasts,
            providerDetector: AllProvidersInstalled());
        return (vm, config, toasts);
    }

    private static FakeProviderDetector AllProvidersInstalled()
    {
        var detector = new FakeProviderDetector();
        foreach (string key in new[]
                 {
                     LlmProviderCatalog.Agy,
                     LlmProviderCatalog.Claude,
                     LlmProviderCatalog.Codex,
                     LlmProviderCatalog.Pi,
                 })
        {
            detector.Map[key] = new ProviderAvailability(key, key, true, "path", "Installed");
        }

        return detector;
    }

    private static UiSnapshot Snapshot(string provider, string model, string effort = "")
        => LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine(model, effort) with { LlmProvider = provider },
        };

    [Fact]
    public void Effort_options_match_the_settings_catalog_and_labels()
    {
        (CompanionViewModel vm, _, ToastService toasts) = CreateHarness();
        try
        {
            Assert.Equal(LlmModelCatalog.EffortOptions, vm.EffortOptions);
            Assert.Equal(
                ["Model default", "None", "Low", "Medium", "High", "XHigh", "Max"],
                vm.EffortOptions.Select(option => option.Label));
            Assert.Equal(
                ["", "none", "low", "medium", "high", "xhigh", "max"],
                vm.EffortOptions.Select(option => option.Value));
            Assert.Equal(
                "Choose how much thinking the model does before replying. Model default leaves it to the provider.",
                vm.EffortSwitcherTooltip);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Theory]
    [InlineData("agy", "gemini-pro-orchestrator", true)]
    [InlineData("agy", "gemini-pro-orchestrator-neon", true)]
    [InlineData("agy", "custom-model", true)]
    [InlineData("agy", "gemini-4-neon-low", false)]
    [InlineData("agy", "gemini-4-neon-high", false)]
    [InlineData("claude", "sonnet", true)]
    [InlineData("codex", "", true)]
    [InlineData("pi", "opencode-go/deepseek-v4.1-flash", true)]
    [InlineData("openai", "gpt-5.4", true)]
    [InlineData("openai", "o3-mini", true)]
    [InlineData("openai", "gpt-4o", false)]
    [InlineData("gemini", "gemini-2.5-pro", false)]
    [InlineData("openrouter", "google/gemini-2.5-flash", false)]
    [InlineData("local", "llama3.2:latest", false)]
    public void Show_effort_selector_reflects_provider_and_model_support(
        string provider,
        string model,
        bool expected)
    {
        (CompanionViewModel vm, _, ToastService toasts) = CreateHarness();
        try
        {
            vm.ApplySnapshot(Snapshot(provider, model, "high"));

            Assert.Equal(expected, vm.ShowEffortSelector);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Selecting_effort_patches_only_effort_and_updates_active_state()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(initial);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));
            var changed = new List<string?>();
            vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

            vm.SelectedEffort = " HIGH ";
            Assert.Equal("high", vm.SelectedEffort);
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            ConfigPatch sent = Assert.Single(config.Patches);
            LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(sent.Llm);
            Assert.Equal("high", llm.Effort);
            Assert.Null(llm.Provider);
            Assert.Null(llm.Model);
            Assert.Null(llm.ApiBaseUrl);
            Assert.Null(sent.Hotkeys);
            Assert.Null(sent.Audio);
            Assert.Null(sent.Memory);
            Assert.Null(sent.Tts);
            Assert.Null(sent.Poe2);
            Assert.Null(sent.Ui);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal("Orchestrator (Carbon) \u00b7 effort: High", vm.ModelSwitcherTooltip);
            Assert.Contains(nameof(CompanionViewModel.SelectedEffort), changed);
            Assert.Contains(nameof(CompanionViewModel.ActiveEffort), changed);
            Assert.Contains(nameof(CompanionViewModel.ModelSwitcherTooltip), changed);
            Assert.Empty(toasts.Toasts);

            vm.SelectedEffort = "high";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(config.Patches);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Selecting_effort_without_config_service_reverts_to_active_effort()
    {
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            providerDetector: AllProvidersInstalled());
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Claude, "sonnet", "high"));

            vm.SelectedEffort = "low";

            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task Selecting_effort_failure_reverts_selection_and_toasts_error()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            _ => Task.FromException<ConfigPatchResult>(new InvalidOperationException("effort rejected")));
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));

            vm.SelectedEffort = "high";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal("", vm.SelectedEffort);
            Assert.Contains(
                toasts.Toasts,
                toast => toast.Message == "Could not change effort: effort rejected"
                    && toast.Kind == ToastKind.Error);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Selecting_effort_is_ignored_when_provider_or_model_has_no_effort_support()
    {
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness();
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, "gemini-4-neon-low"));
            vm.SelectedEffort = "high";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal("", vm.SelectedEffort);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Local, "llama3.2:latest"));
            vm.SelectedEffort = "low";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal("", vm.SelectedEffort);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.OpenAi, "gpt-4o"));
            vm.SelectedEffort = "high";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal("", vm.SelectedEffort);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));
            vm.SelectedEffort = "ultra";
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("", vm.SelectedEffort);
            Assert.Empty(config.Patches);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Effort_patch_snapshot_reload_does_not_reenter_selection_or_duplicate_patch()
    {
        CompanionViewModel? companion = null;
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        var config = new FakeConfigService(initial);
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                config: config,
                toasts: toasts,
                providerDetector: AllProvidersInstalled());
            config.PatchHandler = patch =>
            {
                FakeConfigService.ApplyPatch(config.View, patch);
                companion.ApplySnapshot(Snapshot(
                    config.View.Llm.Provider,
                    config.View.Llm.Model,
                    config.View.Llm.Effort));
                return Task.FromResult(new ConfigPatchResult { Config = config.View, RestartRequired = [] });
            };
            companion.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));

            companion.SelectedEffort = "high";
            await companion.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("high", companion.ActiveEffort);
            Assert.Equal("high", companion.SelectedEffort);
            Assert.True(companion.ShowEffortSelector);

            companion.SelectedEffort = "high";
            await companion.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(config.Patches);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            companion?.Dispose();
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task In_flight_effort_switch_is_not_clobbered_by_snapshot_updates()
    {
        var pending = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            _ => pending.Task);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));
            vm.SelectedEffort = "high";
            Assert.Equal("high", vm.SelectedEffort);
            await WaitUntilAsync(() => config.Patches.Count == 1);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel, "low"));
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal("low", vm.ActiveEffort);

            pending.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "high";
                }),
                RestartRequired = [],
            });
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("Orchestrator (Carbon) \u00b7 effort: High", vm.ModelSwitcherTooltip);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Rapid_effort_switches_ignore_stale_completion_and_keep_latest_selection()
    {
        var first = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            _ => ++call == 1 ? first.Task : second.Task);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));

            vm.SelectedEffort = "high";
            await WaitUntilAsync(() => config.Patches.Count == 1);
            vm.SelectedEffort = "low";
            await WaitUntilAsync(() => config.Patches.Count == 2);
            Assert.Equal("low", vm.SelectedEffort);

            second.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "low";
                }),
                RestartRequired = [],
            });
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("low", vm.SelectedEffort);
            Assert.Equal("low", vm.ActiveEffort);

            first.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "high";
                }),
                RestartRequired = [],
            });
            await Task.Delay(50);

            Assert.Equal("low", vm.SelectedEffort);
            Assert.Equal("low", vm.ActiveEffort);
            Assert.Equal("Orchestrator (Carbon) \u00b7 effort: Low", vm.ModelSwitcherTooltip);
            Assert.Equal(2, config.Patches.Count);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Effort_selection_back_to_active_while_in_flight_issues_latest_patch()
    {
        var first = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var restore = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            _ => ++call == 1 ? first.Task : restore.Task);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));

            vm.SelectedEffort = "high";
            await WaitUntilAsync(() => config.Patches.Count == 1);
            vm.SelectedEffort = "";
            await WaitUntilAsync(() => config.Patches.Count == 2);
            Assert.Equal("", vm.SelectedEffort);
            Assert.Equal("", Assert.IsType<LlmConfigPatch>(config.Patches[1].Llm).Effort);

            restore.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "";
                }),
                RestartRequired = [],
            });
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            first.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "high";
                }),
                RestartRequired = [],
            });
            await Task.Delay(50);

            Assert.Equal("", vm.SelectedEffort);
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal(2, config.Patches.Count);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Provider_switch_updates_effort_selector_visibility_and_selected_effort()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Claude;
            view.Llm.Model = "sonnet";
            view.Llm.Effort = "high";
        });
        var patches = new List<ConfigPatch>();
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            patch =>
            {
                patches.Add(patch);
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                if (llm.Provider == LlmProviderCatalog.Gemini)
                {
                    return Task.FromResult(new ConfigPatchResult
                    {
                        Config = SettingsHarness.CreateConfig(view =>
                        {
                            view.Llm.Provider = LlmProviderCatalog.Gemini;
                            view.Llm.Model = "gemini-2.5-pro";
                            view.Llm.Effort = "high";
                        }),
                        RestartRequired = [],
                    });
                }

                Assert.Equal(LlmProviderCatalog.Pi, llm.Provider);
                return Task.FromResult(new ConfigPatchResult
                {
                    Config = SettingsHarness.CreateConfig(view =>
                    {
                        view.Llm.Provider = LlmProviderCatalog.Pi;
                        view.Llm.Model = LlmProviderCatalog.PiDefaultModel;
                        view.Llm.Effort = "high";
                    }),
                    RestartRequired = [],
                });
            });
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Claude, "sonnet", "high"));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("high", vm.SelectedEffort);

            vm.SelectedProvider = LlmProviderCatalog.Gemini;
            await vm.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(vm.ShowEffortSelector);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal("gemini-2.5-pro", vm.ActiveModel);

            vm.SelectedProvider = LlmProviderCatalog.Pi;
            await vm.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal(LlmProviderCatalog.PiDefaultModel, vm.ActiveModel);
            Assert.Equal(2, patches.Count);
            Assert.Equal(2, config.Patches.Count);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Model_switch_between_reasoning_and_non_reasoning_openai_models_toggles_effort_selector()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.OpenAi;
            view.Llm.Model = "gpt-5.4";
            view.Llm.Effort = "high";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(initial);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.OpenAi, "gpt-5.4", "high"));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("high", vm.SelectedEffort);

            vm.SelectedModel = "gpt-4o";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(vm.ShowEffortSelector);
            Assert.Equal("gpt-4o", vm.ActiveModel);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);

            vm.SelectedModel = "gpt-5.4";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("gpt-5.4", vm.ActiveModel);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal(2, config.Patches.Count);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Model_switch_to_suffixed_agy_model_clears_effort_and_hides_selector()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "high";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(initial);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel, "high"));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("high", vm.SelectedEffort);

            vm.SelectedModel = "gemini-4-neon-high";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(vm.ShowEffortSelector);
            Assert.Equal("gemini-4-neon-high", vm.ActiveModel);
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal("", vm.SelectedEffort);
            Assert.Equal("", Assert.IsType<LlmConfigPatch>(Assert.Single(config.Patches).Llm).Effort);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Apply_snapshot_syncs_provider_model_and_effort_without_patching()
    {
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness();
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel, ""));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("", vm.SelectedEffort);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Claude, "sonnet", "high"));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("claude", vm.ActiveProvider);
            Assert.Equal("sonnet", vm.ActiveModel);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal("high", vm.SelectedEffort);
            Assert.Equal(["sonnet", "opus", "fable"], vm.ModelOptions.Select(option => option.Value));

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Gemini, "gemini-2.5-pro", "medium"));
            Assert.False(vm.ShowEffortSelector);
            Assert.Equal("medium", vm.ActiveEffort);
            Assert.Equal("medium", vm.SelectedEffort);

            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.OpenAi, "gpt-5.4", "low"));
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("low", vm.ActiveEffort);
            Assert.Equal("low", vm.SelectedEffort);
            Assert.Empty(config.Patches);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Ui_event_bus_effort_reload_applies_to_companion_without_patching()
    {
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness();
        try
        {
            var bus = new UiEventBus(Snapshot(LlmProviderCatalog.Claude, "sonnet", ""));
            vm.ApplySnapshot(bus.GetSnapshot());
            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("", vm.SelectedEffort);

            bus.EmitLlmConfig("sonnet", "max", 0, 20, LlmProviderCatalog.Claude);
            vm.ApplySnapshot(bus.GetSnapshot());

            Assert.True(vm.ShowEffortSelector);
            Assert.Equal("max", vm.ActiveEffort);
            Assert.Equal("max", vm.SelectedEffort);
            Assert.Equal("Sonnet (latest) \u00b7 effort: Max", vm.ModelSwitcherTooltip);
            Assert.Empty(config.Patches);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Dispose_during_pending_effort_switch_ignores_completion()
    {
        var pending = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Agy;
            view.Llm.Model = BaseAgyModel;
            view.Llm.Effort = "";
        });
        (CompanionViewModel vm, FakeConfigService config, ToastService toasts) = CreateHarness(
            initial,
            _ => pending.Task);
        try
        {
            vm.ApplySnapshot(Snapshot(LlmProviderCatalog.Agy, BaseAgyModel));
            vm.SelectedEffort = "high";
            await WaitUntilAsync(() => config.Patches.Count == 1);

            vm.Dispose();
            pending.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Agy;
                    view.Llm.Model = BaseAgyModel;
                    view.Llm.Effort = "high";
                }),
                RestartRequired = [],
            });
            await vm.EffortSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("", vm.ActiveEffort);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
    }
}
