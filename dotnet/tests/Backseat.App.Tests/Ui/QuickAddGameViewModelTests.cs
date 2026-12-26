using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Backseat.Core.Profiles;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class QuickAddGameViewModelTests
{
    [Fact]
    public void General_profile_is_stateless_hides_personalize_and_shows_quick_add_card()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = CreateToasts(dispatcher);
        var orchestrator = new LiveFakeOrchestrator();
        var memory = new LiveFakeMemoryService();
        var vm = new LiveViewModel(
            dispatcher,
            toasts,
            orchestrator,
            memory,
            new LiveFakeClipboard(),
            createQuickGame: (name, _) => Task.FromResult(new ProfileRecord
            {
                Key = "elden-ring",
                DisplayName = name,
                MemorySchema = "generic",
            }));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "general",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
            ],
            Memory = new MemoryView { Profile = "general", SchemaKey = "generic" },
        });

        Assert.True(vm.IsStateless);
        Assert.False(vm.SupportsMemory);
        Assert.False(vm.ShowPlayerProfilePrompt);
        Assert.True(vm.ShowStatelessQuickAddCard);
        Assert.False(vm.StartPlayerProfileInterviewCommand.CanExecute(null));

        vm.StartPlayerProfileInterviewCommand.Execute(null);
        Assert.Empty(orchestrator.PlayerProfileInterviewCalls);

        Assert.True(vm.Companion.IsStateless);
        Assert.False(vm.Companion.SupportsMemory);
        Assert.Equal("Stateless", vm.Companion.MemoryRowValueText);
        Assert.False(vm.Companion.CanUndoLastMemory);
        Assert.False(vm.Companion.SoulMemory.StartInterviewCommand.CanExecute(null));

        vm.Companion.NavigateTo(CompanionSubView.Memory);
        Assert.True(vm.Companion.ShowStatelessMemoryCard);
        Assert.False(vm.Companion.ShowMemoryBrowser);
        Assert.False(vm.Companion.ShowMemoryPersonalizeButton);
    }

    [Fact]
    public async Task Switching_between_general_and_named_game_updates_live_and_companion_memory_state()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = CreateToasts(dispatcher);
        var orchestrator = new LiveFakeOrchestrator();
        var memory = new FakeMemoryService
        {
            HistoryEntries =
            [
                new MemoryHistoryEntry
                {
                    Rev = 7,
                    Summary = "Added durable fact",
                    Kinds = [ChangeKind.Memory],
                    Undoable = true,
                },
            ],
        };
        var vm = new LiveViewModel(
            dispatcher,
            toasts,
            orchestrator,
            memory,
            new LiveFakeClipboard());

        UiSnapshot poe2 = LiveTestData.Ready() with
        {
            ActiveProfile = "poe2",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
            ],
            Memory = new MemoryView
            {
                Profile = "poe2",
                SchemaKey = "poe2",
                MemoryFiles =
                [
                    new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
                ],
            },
        };
        vm.ApplySnapshot(poe2);
        vm.Companion.NavigateTo(CompanionSubView.Memory);

        Assert.False(vm.IsStateless);
        Assert.True(vm.SupportsMemory);
        Assert.True(vm.ShowPlayerProfilePrompt);
        Assert.False(vm.ShowStatelessQuickAddCard);
        Assert.True(vm.Companion.ShowMemoryBrowser);
        Assert.True(vm.Companion.ShowMemoryPersonalizeButton);
        Assert.False(vm.Companion.ShowStatelessMemoryCard);
        Assert.True(vm.Companion.CanUndoLastMemory);

        // Switching to stateless general while Memory sub-view is open hides editable memory and Personalize.
        vm.ApplySnapshot(poe2 with
        {
            ActiveProfile = "general",
            Memory = new MemoryView { Profile = "general", SchemaKey = "generic" },
        });
        Assert.True(vm.IsStateless);
        Assert.False(vm.ShowPlayerProfilePrompt);
        Assert.True(vm.ShowStatelessQuickAddCard);
        Assert.Equal("Stateless", vm.Companion.MemoryRowValueText);
        Assert.False(vm.Companion.ShowMemoryBrowser);
        Assert.False(vm.Companion.ShowMemoryPersonalizeButton);
        Assert.True(vm.Companion.ShowStatelessMemoryCard);
        Assert.False(vm.Companion.CanUndoLastMemory);

        // Switching to a newly added named game restores active memory and tailored Personalize prompt.
        vm.ApplySnapshot(poe2 with
        {
            ActiveProfile = "elden-ring",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
                new ProfileSummary { Key = "elden-ring", DisplayName = "Elden Ring" },
            ],
            Memory = new MemoryView
            {
                Profile = "elden-ring",
                SchemaKey = "generic",
                MemoryFiles =
                [
                    new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
                ],
            },
        });
        Assert.False(vm.IsStateless);
        Assert.True(vm.SupportsMemory);
        Assert.True(vm.ShowPlayerProfilePrompt);
        Assert.Equal("Personalize Elden Ring", vm.PlayerProfilePromptTitle);
        Assert.False(vm.ShowStatelessQuickAddCard);
        Assert.Equal("1 saved note", vm.Companion.MemoryRowValueText);
        Assert.True(vm.Companion.ShowMemoryBrowser);
        Assert.True(vm.Companion.ShowMemoryPersonalizeButton);
        Assert.False(vm.Companion.ShowStatelessMemoryCard);

        await vm.StartPlayerProfileInterviewCommand.ExecuteAsync();
        Assert.Single(orchestrator.PlayerProfileInterviewCalls);
    }

    [Fact]
    public async Task QuickAddGameViewModel_validates_empty_and_long_names_and_handles_in_flight_and_errors()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = CreateToasts(dispatcher);
        var tcs = new TaskCompletionSource<ProfileRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        ProfileRecord? addedRecord = null;
        var vm = new QuickAddGameViewModel(
            dispatcher,
            toasts,
            createQuickGame: (name, _) =>
            {
                calls.Add(name);
                return tcs.Task;
            },
            onAdded: record => addedRecord = record);

        // Empty / whitespace validation
        vm.GameName = "   ";
        Assert.Null(await vm.SubmitAsync());
        Assert.True(vm.HasError);
        Assert.Equal(QuickAddGameViewModel.EmptyNameError, vm.ErrorMessage);
        Assert.Empty(calls);

        // Editing clears error
        vm.GameName = "E";
        Assert.False(vm.HasError);

        // Too long validation
        vm.GameName = new string('A', 61);
        Assert.Null(await vm.SubmitAsync());
        Assert.True(vm.HasError);
        Assert.Contains("60 characters", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(calls);

        // In-flight busy state disables button and trims name
        vm.GameName = "  Elden Ring  ";
        Task<ProfileRecord?> pending = vm.SubmitAsync();
        Assert.True(vm.IsAddingGame);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.SubmitCommand.CanExecute(null));
        Assert.Equal("Adding...", vm.SubmitButtonText);
        Assert.Equal(["Elden Ring"], calls);

        var created = new ProfileRecord
        {
            Key = "elden-ring",
            DisplayName = "Elden Ring",
            MemorySchema = "generic",
        };
        tcs.SetResult(created);
        ProfileRecord? result = await pending;

        Assert.Equal(created, result);
        Assert.Equal(created, addedRecord);
        Assert.False(vm.IsAddingGame);
        Assert.True(vm.CanSubmit);
        Assert.Equal(string.Empty, vm.GameName);
        Assert.False(vm.HasError);
        Assert.Contains(toasts.Toasts, t => t.Message == "Added game: Elden Ring");

        // Error surfaces cleanly and preserves user text
        var failingVm = new QuickAddGameViewModel(
            dispatcher,
            toasts,
            createQuickGame: (_, _) => Task.FromException<ProfileRecord>(
                new ProfileValidationException("Profile write failed.")));
        failingVm.GameName = "Factorio";
        Assert.Null(await failingVm.SubmitAsync());
        Assert.False(failingVm.IsAddingGame);
        Assert.True(failingVm.HasError);
        Assert.Equal("Profile write failed.", failingVm.ErrorMessage);
        Assert.Equal("Factorio", failingVm.GameName);
    }

    [Fact]
    public async Task Companion_quick_add_navigates_back_to_overview_on_success()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = CreateToasts(dispatcher);
        var calls = new List<string>();
        var companion = new CompanionViewModel(
            dispatcher,
            new FakeProfileDocumentService(),
            toasts: toasts,
            createQuickGame: (name, _) =>
            {
                calls.Add(name);
                return Task.FromResult(new ProfileRecord
                {
                    Key = "factorio",
                    DisplayName = name,
                    MemorySchema = "generic",
                });
            });

        companion.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "general",
            Memory = new MemoryView { Profile = "general", SchemaKey = "generic" },
        });
        companion.NavigateTo(CompanionSubView.Memory);
        Assert.True(companion.ShowStatelessMemoryCard);

        companion.QuickAddGame.GameName = "Factorio";
        ProfileRecord? added = await companion.QuickAddGame.SubmitAsync();

        Assert.NotNull(added);
        Assert.Equal(["Factorio"], calls);
        Assert.Equal(CompanionSubView.Overview, companion.ActiveSubView);
    }

    [Fact]
    public async Task Shell_quick_add_closes_profile_menu_navigates_live_and_keeps_character_nav_poe2_only()
    {
        var manager = new QuickAddFakeProfileManager();
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = CreateToasts(dispatcher);
        var orchestrator = new LiveFakeOrchestrator();
        var config = new AppTestConfigService();
        var profiles = new AppTestProfileDocumentService();
        var guides = new AppTestGuideService();
        var audioDevices = new AppTestAudioDeviceService();
        var clipboard = new LiveFakeClipboard();
        var live = new LiveViewModel(dispatcher, toasts, orchestrator, null, clipboard, profileManager: manager);
        var character = new CharacterViewModel(
            dispatcher,
            toasts,
            orchestrator,
            null,
            clipboard,
            new UiEventBus(new UiSnapshot()));
        var guidesVm = new GuidesViewModel(dispatcher, toasts, profiles, guides);
        var settings = new SettingsViewModel(dispatcher, toasts, config, audioDevices, profileManager: manager);
        using var shell = new ShellViewModel(
            dispatcher,
            toasts,
            orchestrator,
            config,
            profiles,
            guides,
            audioDevices,
            clipboard,
            null,
            live,
            character,
            guidesVm,
            settings,
            events: null,
            profileManager: manager);

        shell.Navigate(AppView.Settings);
        shell.IsProfileMenuOpen = true;
        shell.QuickAddGame.GameName = "Red Dead Redemption 2";
        ProfileRecord? record = await shell.QuickAddGame.SubmitAsync();

        Assert.NotNull(record);
        Assert.Equal("red-dead-redemption-2", record!.Key);
        Assert.False(shell.IsProfileMenuOpen);
        Assert.Equal(AppView.Live, shell.ActiveView);
        Assert.Contains(settings.Profiles.Profiles, p => p.Key == "red-dead-redemption-2" && p.IsActive);

        shell.ApplySnapshot(new UiSnapshot
        {
            State = UiState.Ready,
            ActiveProfile = "red-dead-redemption-2",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
                new ProfileSummary { Key = "red-dead-redemption-2", DisplayName = "Red Dead Redemption 2" },
            ],
            Memory = new MemoryView { Profile = "red-dead-redemption-2", SchemaKey = "generic" },
        });

        Assert.False(shell.ShowCharacterNav);
        Assert.Equal("Red Dead Redemption 2", shell.ActiveProfileDisplayName);
        Assert.True(live.ShowPlayerProfilePrompt);
        Assert.Equal("Personalize Red Dead Redemption 2", live.PlayerProfilePromptTitle);
    }

    private sealed class QuickAddFakeProfileManager : IProfileManager
    {
        private readonly List<ProfileRecord> _records =
        [
            new ProfileRecord { Key = "poe2", DisplayName = "Path of Exile 2", MemorySchema = "poe2" },
            new ProfileRecord { Key = "general", DisplayName = "General Gaming", MemorySchema = "generic" },
        ];

        public IReadOnlyList<ProfileTemplate> Templates => [];

        public IReadOnlyList<ProfileRecord> List() => _records.ToList();

        public string SuggestKey(string? displayName) =>
            (displayName ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '-');

        public string? ValidateKey(string? key, string? ignoreExistingKey = null) => null;

        public Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(new ProfilePromptSnapshot { Key = key, DisplayName = key, Content = string.Empty });

        public Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default) =>
            CreateQuickGameProfileAsync(request.DisplayName, request.Activate, ct);

        public Task<ProfileRecord> CreateQuickGameProfileAsync(
            string gameName,
            bool activate = true,
            CancellationToken ct = default)
        {
            string key = SuggestKey(gameName);
            var record = new ProfileRecord
            {
                Key = key,
                DisplayName = gameName.Trim(),
                MemorySchema = "generic",
            };
            _records.Add(record);
            return Task.FromResult(record);
        }

        public Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> UpdateAsync(string key, ProfileUpdateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static ToastService CreateToasts(IUiDispatcher dispatcher) =>
        new(dispatcher, timerFactory: (_, _) => new NoopDisposable());

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
