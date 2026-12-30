using System.Text.RegularExpressions;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Profiles;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal sealed class AppTestProfileManager : IProfileManager
{
    public AppTestProfileManager()
    {
        Templates = CreateTemplates();
        Records =
        [
            new ProfileRecord
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2",
                MemorySchema = "poe2",
                PromptFile = "profiles/poe2.md",
                IsActive = true,
            },
            new ProfileRecord
            {
                Key = "general",
                DisplayName = "General Gaming",
                MemorySchema = "generic",
                PromptFile = "profiles/general.md",
                IsActive = false,
            },
        ];
        Prompts["poe2"] = "## Act 1";
        Prompts["general"] = "## Voice & Response Style";
    }

    public IReadOnlyList<ProfileTemplate> Templates { get; set; }

    public List<ProfileRecord> Records { get; set; }

    public Dictionary<string, string> Prompts { get; } = new(StringComparer.Ordinal);

    public int ListCalls { get; private set; }

    public List<string> ValidateKeyCalls { get; } = [];

    public List<string> SuggestKeyCalls { get; } = [];

    public List<ProfileCreateRequest> CreateRequests { get; } = [];

    public List<ProfileDuplicateRequest> DuplicateRequests { get; } = [];

    public List<(string Key, ProfileUpdateRequest Request)> UpdateRequests { get; } = [];

    public List<string> DeleteRequests { get; } = [];

    public List<string> ReadPromptCalls { get; } = [];

    public Func<string, string?>? OnValidateKey { get; set; }

    public Func<string, string>? OnSuggestKey { get; set; }

    public Func<string, Task<ProfilePromptSnapshot>>? OnReadPrompt { get; set; }

    public Func<ProfileCreateRequest, Task<ProfileRecord>>? OnCreate { get; set; }

    public Func<ProfileDuplicateRequest, Task<ProfileRecord>>? OnDuplicate { get; set; }

    public Func<string, ProfileUpdateRequest, Task<ProfileRecord>>? OnUpdate { get; set; }

    public Func<string, Task<ProfileDeleteResult>>? OnDelete { get; set; }

    public IReadOnlyList<ProfileRecord> List()
    {
        ListCalls++;
        return Records.ToArray();
    }

    public string SuggestKey(string? displayName)
    {
        SuggestKeyCalls.Add(displayName ?? string.Empty);
        if (OnSuggestKey is not null)
        {
            return OnSuggestKey(displayName ?? string.Empty);
        }

        return BuildUniqueKey(displayName);
    }

    public string? ValidateKey(string? key, string? ignoreExistingKey = null)
    {
        ValidateKeyCalls.Add(key ?? string.Empty);
        if (OnValidateKey is not null)
        {
            return OnValidateKey(key ?? string.Empty);
        }

        string trimmed = (key ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return "Profile key is required.";
        }

        if (!Regex.IsMatch(trimmed, "^[a-z0-9][a-z0-9_-]{0,31}$"))
        {
            return "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).";
        }

        if (Records.Any(record =>
            !string.Equals(record.Key, ignoreExistingKey, StringComparison.Ordinal)
            && string.Equals(record.Key, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return $"A profile with key '{trimmed}' already exists.";
        }

        return null;
    }

    public Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default)
    {
        ReadPromptCalls.Add(key);
        if (OnReadPrompt is not null)
        {
            return OnReadPrompt(key);
        }

        ProfileRecord record = Records.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.Ordinal))
            ?? throw new ProfileValidationException($"Unknown profile: '{key}'");
        return Task.FromResult(new ProfilePromptSnapshot
        {
            Key = record.Key,
            DisplayName = record.DisplayName,
            PromptFile = record.PromptFile,
            Content = Prompts.TryGetValue(key, out string? content) ? content : string.Empty,
        });
    }

    public Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default)
    {
        CreateRequests.Add(request);
        if (OnCreate is not null)
        {
            return OnCreate(request);
        }

        if (request.Activate)
        {
            DemoteActiveRecords();
        }

        var record = new ProfileRecord
        {
            Key = request.Key,
            DisplayName = request.DisplayName,
            MemorySchema = string.IsNullOrWhiteSpace(request.MemorySchema) ? "generic" : request.MemorySchema,
            PromptFile = $"profiles/{request.Key}.md",
            IsActive = request.Activate,
        };
        Records.Add(record);
        Prompts[request.Key] = request.PromptContent;
        return Task.FromResult(record);
    }

    public Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default)
    {
        DuplicateRequests.Add(request);
        if (OnDuplicate is not null)
        {
            return OnDuplicate(request);
        }

        ProfileRecord? source = Records.FirstOrDefault(item =>
            string.Equals(item.Key, request.SourceKey, StringComparison.Ordinal));
        if (source is null)
        {
            throw new ProfileValidationException($"Unknown profile: '{request.SourceKey}'");
        }

        if (request.Activate)
        {
            DemoteActiveRecords();
        }

        var record = new ProfileRecord
        {
            Key = request.Key,
            DisplayName = request.DisplayName,
            MemorySchema = source.MemorySchema,
            PromptFile = $"profiles/{request.Key}.md",
            GearFile = string.Equals(source.MemorySchema, "poe2", StringComparison.OrdinalIgnoreCase)
                ? $"profiles/{request.Key}_gear.md"
                : string.Empty,
            IsActive = request.Activate,
        };
        Records.Add(record);
        Prompts[request.Key] = Prompts.TryGetValue(source.Key, out string? content) ? content : string.Empty;
        return Task.FromResult(record);
    }

    public Task<ProfileRecord> UpdateAsync(string key, ProfileUpdateRequest request, CancellationToken ct = default)
    {
        UpdateRequests.Add((key, request));
        if (OnUpdate is not null)
        {
            return OnUpdate(key, request);
        }

        int index = Records.FindIndex(item => string.Equals(item.Key, key, StringComparison.Ordinal));
        if (index < 0)
        {
            throw new ProfileValidationException($"Unknown profile: '{key}'");
        }

        ProfileRecord record = Records[index];
        if (request.DisplayName is not null)
        {
            record = record with { DisplayName = request.DisplayName };
        }

        if (request.PromptContent is not null)
        {
            Prompts[key] = request.PromptContent;
        }

        Records[index] = record;
        return Task.FromResult(record);
    }

    public Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default)
    {
        DeleteRequests.Add(key);
        if (OnDelete is not null)
        {
            return OnDelete(key);
        }

        int index = Records.FindIndex(item => string.Equals(item.Key, key, StringComparison.Ordinal));
        if (index < 0)
        {
            throw new ProfileValidationException($"Unknown profile: '{key}'");
        }

        bool wasActive = Records[index].IsActive;
        Records.RemoveAt(index);
        if (wasActive && Records.Count > 0)
        {
            Records[0] = Records[0] with { IsActive = true };
        }

        string activeKey = Records.FirstOrDefault(item => item.IsActive)?.Key ?? string.Empty;
        return Task.FromResult(new ProfileDeleteResult
        {
            DeletedKey = key,
            ActiveProfileKey = activeKey,
            PromptFileDeleted = true,
            RemainingCount = Records.Count,
        });
    }

    private void DemoteActiveRecords()
    {
        for (int index = 0; index < Records.Count; index++)
        {
            if (Records[index].IsActive)
            {
                Records[index] = Records[index] with { IsActive = false };
            }
        }
    }

    private string BuildUniqueKey(string? displayName)
    {
        string folded = (displayName ?? string.Empty).Trim().ToLowerInvariant();
        string slug = Regex.Replace(folded, "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 32)
        {
            slug = slug[..32].TrimEnd('-');
        }

        if (slug.Length == 0)
        {
            slug = "profile";
        }

        string candidate = slug;
        int suffix = 2;
        while (Records.Any(record => string.Equals(record.Key, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            string tail = $"-{suffix}";
            int maxBase = Math.Max(1, 32 - tail.Length);
            string stem = slug.Length > maxBase ? slug[..maxBase].TrimEnd('-') : slug;
            if (stem.Length == 0)
            {
                stem = "profile";
            }

            candidate = stem + tail;
            suffix++;
        }

        return candidate;
    }

    private static IReadOnlyList<ProfileTemplate> CreateTemplates() =>
    [
        new ProfileTemplate
        {
            Id = "general",
            Label = "General Gaming",
            Description = "Fast spoken answers for any game with optional lookup notes.",
            DefaultDisplayName = "General Gaming",
            DefaultKey = "general",
            MemorySchema = "generic",
            WhisperPrompt = "gaming, boss, build",
            StarterPrompt = "# General Gaming Copilot Profile\n\n## Voice & Response Style\nGeneral prompt.",
        },
        new ProfileTemplate
        {
            Id = "poe2",
            Label = "Action RPG (PoE2)",
            Description = "Path of Exile 2 gear, gems, and campaign stage tracking.",
            DefaultDisplayName = "Path of Exile 2",
            DefaultKey = "poe2",
            MemorySchema = "poe2",
            WhisperPrompt = "Path of Exile 2, PoE2",
            StarterPrompt = "# Path of Exile 2 Copilot Profile\n\n## Act 1\nAdd your Act 1 notes.",
        },
        new ProfileTemplate
        {
            Id = "souls",
            Label = "Souls / Action",
            Description = "Boss patterns, dodge timing, and weapon upgrade advice.",
            DefaultDisplayName = "Souls / Action",
            DefaultKey = "souls",
            MemorySchema = "generic",
            WhisperPrompt = "boss, build, weapon",
            StarterPrompt = "# Souls / Action Copilot Profile\n\n## Voice & Response Style\nSouls prompt.",
        },
        new ProfileTemplate
        {
            Id = "crpg",
            Label = "CRPG / Strategy",
            Description = "Quests, companions, builds, and tactical combat answers.",
            DefaultDisplayName = "CRPG / Strategy",
            DefaultKey = "crpg",
            MemorySchema = "generic",
            WhisperPrompt = "quest, companion, dialogue",
            StarterPrompt = "# CRPG / Strategy Copilot Profile\n\n## Voice & Response Style\nCRPG prompt.",
        },
        new ProfileTemplate
        {
            Id = "coop",
            Label = "Co-op / Shooter",
            Description = "Loadouts, objectives, boss phases, and team coordination.",
            DefaultDisplayName = "Co-op / Shooter",
            DefaultKey = "coop",
            MemorySchema = "generic",
            WhisperPrompt = "loadout, mission, objective",
            StarterPrompt = "# Co-op / Shooter Copilot Profile\n\n## Voice & Response Style\nCo-op prompt.",
        },
    ];
}

public sealed class ProfileManagerViewModelTests
{
    [Fact]
    public async Task Unavailable_manager_disables_actions_and_stays_empty()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new ProfileManagerViewModel(null, new ImmediateUiDispatcher(), toasts);

        Assert.False(vm.IsAvailable);
        Assert.Empty(vm.Profiles);
        Assert.Empty(vm.Templates);
        Assert.False(vm.HasProfiles);
        Assert.False(vm.CanDeleteAny);
        Assert.False(vm.ToggleNewProfileCommand.CanExecute(null));
        Assert.False(vm.CreateProfileCommand.CanExecute(null));
        Assert.False(vm.SaveEditCommand.CanExecute(null));
        Assert.False(vm.RevertEditCommand.CanExecute(null));

        vm.ToggleNewProfileCommand.Execute(null);
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;
        vm.RevertEdit();
        vm.ReloadProfiles();
        vm.SetActiveProfile("poe2");

        Assert.False(vm.IsCreatingProfile);
        Assert.Empty(vm.Profiles);
        Assert.Null(vm.NewError);
    }

    [Fact]
    public void Constructor_loads_profiles_and_SetActiveProfile_updates_flags_without_reloading()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        Assert.True(vm.IsAvailable);
        Assert.Equal(5, vm.Templates.Count);
        Assert.Equal(2, vm.Profiles.Count);
        Assert.Equal("poe2", vm.Profiles[0].Key);
        Assert.Equal("PoE2", vm.Profiles[0].SchemaLabel);
        Assert.True(vm.Profiles[0].IsActive);
        Assert.False(vm.Profiles[1].IsActive);
        Assert.Equal("Generic", vm.Profiles[1].SchemaLabel);
        Assert.True(vm.HasProfiles);
        Assert.True(vm.CanDeleteAny);

        int listCalls = manager.ListCalls;
        vm.SetActiveProfile("general");

        Assert.False(vm.Profiles[0].IsActive);
        Assert.True(vm.Profiles[1].IsActive);
        Assert.Equal(listCalls, manager.ListCalls);
    }

    [Fact]
    public void Toggle_new_profile_resets_fields_and_auto_slugs_display_name()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);

        Assert.True(vm.IsCreatingProfile);
        Assert.Equal("general", vm.SelectedTemplateId);
        Assert.Equal("generic", vm.NewMemorySchema);
        Assert.Equal(manager.Templates[0].StarterPrompt, vm.NewPromptContent);
        Assert.Equal(string.Empty, vm.NewDisplayName);
        Assert.Equal(string.Empty, vm.NewKey);
        Assert.True(vm.NewActivate);
        Assert.False(vm.IsAdvancedExpanded);
        Assert.Equal("Advanced", vm.AdvancedToggleLabel);
        Assert.Null(vm.NewError);

        vm.NewDisplayName = "Souls Run!";
        Assert.Equal("souls-run", vm.NewKey);

        vm.NewDisplayName = "Another Name";
        Assert.Equal("another-name", vm.NewKey);

        vm.ToggleAdvancedCommand.Execute(null);
        Assert.True(vm.IsAdvancedExpanded);
        Assert.Equal("Hide advanced", vm.AdvancedToggleLabel);

        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.IsCreatingProfile);

        vm.ToggleNewProfileCommand.Execute(null);
        Assert.True(vm.IsCreatingProfile);
        Assert.Equal(string.Empty, vm.NewKey);
        Assert.Equal(string.Empty, vm.NewDisplayName);
        Assert.True(vm.NewActivate);
        Assert.False(vm.IsAdvancedExpanded);
        Assert.Equal("Advanced", vm.AdvancedToggleLabel);
    }

    [Fact]
    public void Template_change_updates_schema_prompt_and_default_name_when_blank()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileTemplate poe2 = manager.Templates.Single(template => template.Id == "poe2");
        ProfileTemplate general = manager.Templates.Single(template => template.Id == "general");

        vm.ToggleNewProfileCommand.Execute(null);
        vm.SelectedTemplateId = "poe2";

        Assert.Equal("poe2", vm.NewMemorySchema);
        Assert.Equal(poe2.StarterPrompt, vm.NewPromptContent);
        Assert.Equal("Path of Exile 2", vm.NewDisplayName);
        Assert.Equal("path-of-exile-2", vm.NewKey);

        vm.NewDisplayName = "My Run";
        vm.SelectedTemplateId = "general";

        Assert.Equal("generic", vm.NewMemorySchema);
        Assert.Equal(general.StarterPrompt, vm.NewPromptContent);
        Assert.Equal("My Run", vm.NewDisplayName);
        Assert.Equal("my-run", vm.NewKey);
    }

    [Fact]
    public async Task Create_auto_slug_dedupes_collisions_against_existing_profiles()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "My Game";
        Assert.Equal("my-game", vm.NewKey);
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "My Game";
        Assert.Equal("my-game-2", vm.NewKey);
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "My Game";
        Assert.Equal("my-game-3", vm.NewKey);

        Assert.Collection(
            manager.CreateRequests,
            request => Assert.Equal("my-game", request.Key),
            request => Assert.Equal("my-game-2", request.Key));
        Assert.Equal(4, vm.Profiles.Count);
    }

    [Fact]
    public async Task Template_derives_memory_schema_and_advanced_allows_manual_override()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.IsAdvancedExpanded);
        Assert.Equal("generic", vm.NewMemorySchema);

        vm.SelectedTemplateId = "poe2";
        Assert.Equal("poe2", vm.NewMemorySchema);

        vm.ToggleAdvancedCommand.Execute(null);
        Assert.True(vm.IsAdvancedExpanded);
        Assert.Equal("Hide advanced", vm.AdvancedToggleLabel);

        vm.NewMemorySchema = "generic";
        Assert.Equal("generic", vm.NewMemorySchema);

        vm.NewDisplayName = "Manual Override";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        ProfileCreateRequest request = Assert.Single(manager.CreateRequests);
        Assert.Equal("poe2", request.TemplateId);
        Assert.Equal("generic", request.MemorySchema);

        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.IsAdvancedExpanded);
        vm.SelectedTemplateId = "general";
        Assert.Equal("generic", vm.NewMemorySchema);
        vm.SelectedTemplateId = "poe2";
        Assert.Equal("poe2", vm.NewMemorySchema);
    }

    [Fact]
    public async Task Create_success_passes_request_closes_panel_reloads_and_toasts()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run";
        vm.SelectedTemplateId = "souls";
        vm.NewPromptContent = "Custom prompt";
        vm.NewActivate = true;

        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        ProfileCreateRequest request = Assert.Single(manager.CreateRequests);
        Assert.Equal("Souls Run", request.DisplayName);
        Assert.Equal("souls-run", request.Key);
        Assert.Equal("souls", request.TemplateId);
        Assert.Equal("generic", request.MemorySchema);
        Assert.Equal("Custom prompt", request.PromptContent);
        Assert.True(request.Activate);

        Assert.False(vm.IsCreatingProfile);
        Assert.Null(vm.NewError);
        Assert.Equal(3, vm.Profiles.Count);
        Assert.Contains(vm.Profiles, row => row.Key == "souls-run" && row.IsActive);
        Assert.DoesNotContain(vm.Profiles, row => row.Key == "poe2" && row.IsActive);
        Assert.Contains(toasts.Toasts, toast => toast.Message == "Created profile: Souls Run");
    }

    [Fact]
    public async Task Create_validation_errors_set_NewError_without_calling_manager()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = string.Empty;
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        Assert.Equal("Profile display name is required.", vm.NewError);
        Assert.True(vm.HasNewError);
        Assert.True(vm.IsCreatingProfile);
        Assert.Empty(manager.CreateRequests);

        manager.OnValidateKey = _ => "A profile with key 'general' already exists.";
        vm.NewDisplayName = "General";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        Assert.Equal("A profile with key 'general' already exists.", vm.NewError);
        Assert.Empty(manager.CreateRequests);
        Assert.True(vm.IsCreatingProfile);
    }

    [Fact]
    public async Task Create_tracks_busy_state_and_shows_friendly_error_while_keeping_inputs()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var pending = new TaskCompletionSource<ProfileRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.OnCreate = _ => pending.Task;
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run";
        Task createTask = vm.CreateProfileCommand.ExecuteAsync();

        Assert.True(vm.IsBusy);
        Assert.False(vm.ToggleNewProfileCommand.CanExecute(null));
        Assert.False(vm.CreateProfileCommand.CanExecute(null));
        Assert.True(vm.IsCreatingProfile);

        pending.SetException(new ProfileValidationException("A profile with key 'souls-run' already exists."));
        await createTask;
        await vm.PendingOperation;

        Assert.False(vm.IsBusy);
        Assert.Equal("A profile with key 'souls-run' already exists.", vm.NewError);
        Assert.True(vm.IsCreatingProfile);
        Assert.Equal("Souls Run", vm.NewDisplayName);
        Assert.True(vm.CreateProfileCommand.CanExecute(null));
    }

    [Fact]
    public async Task Edit_loads_snapshot_saves_updates_closes_and_toasts()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.EditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(vm.HasEditingProfile);
        Assert.Equal("poe2", vm.EditingKey);
        Assert.True(row.IsEditing);
        Assert.Equal("Path of Exile 2", vm.EditDisplayName);
        Assert.Equal("## Act 1", vm.EditPromptContent);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsEditLoading);

        Assert.False(vm.HasUnsavedChanges);
        vm.EditDisplayName = "My PoE2";
        Assert.True(vm.HasUnsavedChanges);
        vm.EditDisplayName = "Path of Exile 2";
        Assert.False(vm.HasUnsavedChanges);
        vm.EditPromptContent = "## New Prompt";
        Assert.True(vm.HasUnsavedChanges);
        vm.EditDisplayName = "My PoE2";
        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;

        (string key, ProfileUpdateRequest request) = Assert.Single(manager.UpdateRequests);
        Assert.Equal("poe2", key);
        Assert.Equal("My PoE2", request.DisplayName);
        Assert.Equal("## New Prompt", request.PromptContent);
        Assert.False(vm.HasEditingProfile);
        Assert.Equal(string.Empty, vm.EditDisplayName);
        Assert.Equal(string.Empty, vm.EditPromptContent);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("My PoE2", vm.Profiles[0].DisplayName);
        Assert.Contains(toasts.Toasts, toast => toast.Message == "Saved profile: My PoE2");
    }

    [Fact]
    public async Task Edit_loading_exposes_busy_state_and_PendingOperation()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var pending = new TaskCompletionSource<ProfilePromptSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.OnReadPrompt = _ => pending.Task;
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.EditCommand.Execute(null);

        Assert.True(vm.IsBusy);
        Assert.True(vm.IsEditLoading);
        Assert.False(vm.SaveEditCommand.CanExecute(null));
        Assert.False(vm.RevertEditCommand.CanExecute(null));

        pending.SetResult(new ProfilePromptSnapshot
        {
            Key = "poe2",
            DisplayName = "Loaded Name",
            PromptFile = "profiles/poe2.md",
            Content = "Loaded prompt",
        });
        await vm.PendingOperation;

        Assert.False(vm.IsBusy);
        Assert.False(vm.IsEditLoading);
        Assert.True(vm.HasEditingProfile);
        Assert.Equal("Loaded Name", vm.EditDisplayName);
        Assert.Equal("Loaded prompt", vm.EditPromptContent);
        Assert.True(vm.SaveEditCommand.CanExecute(null));
    }

    [Fact]
    public async Task Edit_revert_closes_without_calling_update()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.EditDisplayName = "Changed";
        vm.EditPromptContent = "Changed prompt";
        vm.RevertEditCommand.Execute(null);

        Assert.False(vm.HasEditingProfile);
        Assert.False(row.IsEditing);
        Assert.Null(vm.EditingKey);
        Assert.Equal(string.Empty, vm.EditDisplayName);
        Assert.Equal(string.Empty, vm.EditPromptContent);
        Assert.Empty(manager.UpdateRequests);
    }

    [Fact]
    public async Task Edit_read_error_sets_row_error_and_keeps_editor_closed()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager
        {
            OnReadPrompt = _ => Task.FromException<ProfilePromptSnapshot>(new InvalidOperationException("read failed")),
        };
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.EditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.False(vm.HasEditingProfile);
        Assert.False(vm.IsBusy);
        Assert.True(row.HasError);
        Assert.Equal("read failed", row.ErrorMessage);
    }

    [Fact]
    public async Task Edit_update_error_shows_EditError_and_keeps_editor_open()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.EditCommand.Execute(null);
        await vm.PendingOperation;
        manager.OnUpdate = (_, _) =>
            Task.FromException<ProfileRecord>(new ProfileValidationException("Profile display name is required."));
        vm.EditDisplayName = string.Empty;
        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(vm.HasEditingProfile);
        Assert.Equal("poe2", vm.EditingKey);
        Assert.Equal("Profile display name is required.", vm.EditError);
        Assert.True(vm.HasEditError);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Edit_switching_to_another_row_closes_previous_editor()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel first = vm.Profiles[0];
        ProfileRowViewModel second = vm.Profiles[1];

        first.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.True(first.IsEditing);

        second.EditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.False(first.IsEditing);
        Assert.True(second.IsEditing);
        Assert.Equal("general", vm.EditingKey);
        Assert.Equal("General Gaming", vm.EditDisplayName);
        Assert.Equal("## Voice & Response Style", vm.EditPromptContent);
    }

    [Fact]
    public async Task Unsaved_draft_blocks_switching_rows_until_save_or_revert()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        ProfileRowViewModel general = vm.Profiles.Single(row => row.Key == "general");

        poe2.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.True(general.CanEdit);
        Assert.True(general.EditCommand.CanExecute(null));

        vm.EditDisplayName = "Draft name";
        Assert.True(vm.HasUnsavedChanges);
        Assert.False(general.CanEdit);
        Assert.False(general.EditCommand.CanExecute(null));
        Assert.Equal(ProfileManagerViewModel.UnsavedSwitchBlockedMessage, general.EditTooltip);

        // Typing the original value back into the field clears the guard.
        vm.EditDisplayName = "Path of Exile 2";
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(general.CanEdit);
        Assert.True(general.EditCommand.CanExecute(null));
        vm.EditDisplayName = "Draft name";
        Assert.False(general.CanEdit);

        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.False(vm.HasEditingProfile);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("Draft name", manager.Records.Single(row => row.Key == "poe2").DisplayName);
        poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        general = vm.Profiles.Single(row => row.Key == "general");
        Assert.True(general.CanEdit);

        poe2.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.EditDisplayName = "Lost name";
        Assert.True(vm.HasUnsavedChanges);
        Assert.False(general.CanEdit);
        Assert.False(general.EditCommand.CanExecute(null));
        int readsBeforeBlockedSwitch = manager.ReadPromptCalls.Count;

        // Commands can be invoked directly even while WPF shows them disabled.
        general.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Equal(readsBeforeBlockedSwitch, manager.ReadPromptCalls.Count);
        Assert.Equal("poe2", vm.EditingKey);
        Assert.True(poe2.IsEditing);
        Assert.False(general.IsEditing);
        Assert.Equal("Lost name", vm.EditDisplayName);
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.HasEditGuardHint);
        Assert.Equal(ProfileManagerViewModel.UnsavedSwitchBlockedMessage, vm.EditGuardHint);
        Assert.Equal("Draft name", manager.Records.Single(row => row.Key == "poe2").DisplayName);
        Assert.Single(manager.UpdateRequests);

        // Editing the already-open profile keeps the draft instead of reloading it.
        await vm.BeginEditAsync(poe2);
        Assert.Equal("Lost name", vm.EditDisplayName);
        Assert.True(poe2.IsEditing);
        Assert.Equal(readsBeforeBlockedSwitch, manager.ReadPromptCalls.Count);
        Assert.True(vm.HasUnsavedChanges);

        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.False(vm.HasEditingProfile);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.HasEditGuardHint);
        Assert.Equal("Lost name", manager.Records.Single(row => row.Key == "poe2").DisplayName);
        poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        general = vm.Profiles.Single(row => row.Key == "general");
        Assert.True(general.CanEdit);
        Assert.True(general.EditCommand.CanExecute(null));

        general.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Equal("general", vm.EditingKey);
        Assert.True(general.IsEditing);
        Assert.False(poe2.IsEditing);
        Assert.Equal("General Gaming", vm.EditDisplayName);
        Assert.Equal("## Voice & Response Style", vm.EditPromptContent);

        // Revert also releases the guard and lets the user switch rows.
        vm.RevertEditCommand.Execute(null);
        poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        general = vm.Profiles.Single(row => row.Key == "general");
        poe2.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.EditDisplayName = "Discarded name";
        Assert.False(general.CanEdit);
        general.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Equal("poe2", vm.EditingKey);
        Assert.True(vm.HasUnsavedChanges);
        vm.RevertEditCommand.Execute(null);
        Assert.False(vm.HasEditingProfile);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.HasEditGuardHint);
        Assert.Equal("Lost name", manager.Records.Single(row => row.Key == "poe2").DisplayName);
        poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        general = vm.Profiles.Single(row => row.Key == "general");
        Assert.True(general.CanEdit);
        Assert.True(general.EditCommand.CanExecute(null));
        general.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Equal("general", vm.EditingKey);
        Assert.True(general.IsEditing);
        Assert.False(poe2.IsEditing);
        Assert.Equal("General Gaming", vm.EditDisplayName);
    }

    [Fact]
    public async Task Unsaved_draft_blocks_new_profile_duplicate_delete_and_reload()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        ProfileRowViewModel general = vm.Profiles.Single(row => row.Key == "general");

        general.DeleteCommand.Execute(null);
        Assert.True(general.IsConfirmingDelete);
        poe2.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.EditDisplayName = "Lost name";
        Assert.True(vm.HasUnsavedChanges);

        Assert.False(general.ConfirmDeleteCommand.CanExecute(null));
        await vm.ConfirmDeleteAsync(general);
        Assert.Empty(manager.DeleteRequests);
        Assert.False(general.IsConfirmingDelete);

        Assert.False(vm.ToggleNewProfileCommand.CanExecute(null));
        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.IsCreatingProfile);
        Assert.Equal(ProfileManagerViewModel.UnsavedCreateBlockedMessage, vm.EditGuardHint);

        Assert.False(general.CanDuplicate);
        Assert.False(general.DuplicateCommand.CanExecute(null));
        general.DuplicateCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Empty(manager.DuplicateRequests);

        Assert.False(general.CanDelete);
        Assert.False(general.DeleteCommand.CanExecute(null));
        Assert.Equal("Save or Revert unsaved changes first", general.DeleteDisabledTooltip);
        general.DeleteCommand.Execute(null);
        Assert.False(general.IsConfirmingDelete);
        await vm.ConfirmDeleteAsync(general);
        Assert.Empty(manager.DeleteRequests);

        vm.ReloadProfiles();
        Assert.True(poe2.IsEditing);
        Assert.Equal("Lost name", vm.EditDisplayName);
        Assert.True(vm.HasUnsavedChanges);

        // Creating a new profile started before the draft also refuses to clobber it.
        vm.RevertEdit();
        poe2 = vm.Profiles.Single(row => row.Key == "poe2");
        general = vm.Profiles.Single(row => row.Key == "general");
        vm.ToggleNewProfileCommand.Execute(null);
        Assert.True(vm.IsCreatingProfile);
        vm.NewDisplayName = "Souls Run";
        poe2.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.EditDisplayName = "Lost name";
        Assert.False(vm.CreateProfileCommand.CanExecute(null));
        await vm.CreateProfileAsync();
        Assert.Empty(manager.CreateRequests);
        Assert.True(vm.IsCreatingProfile);
        Assert.Equal(ProfileManagerViewModel.UnsavedCreateBlockedMessage, vm.NewError);
        Assert.True(poe2.IsEditing);
        Assert.Equal("Lost name", vm.EditDisplayName);
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.HasEditGuardHint);

        // Closing the empty new-profile panel is still allowed and keeps the draft.
        Assert.True(vm.ToggleNewProfileCommand.CanExecute(null));
        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.IsCreatingProfile);
        Assert.True(poe2.IsEditing);
        Assert.Equal("Lost name", vm.EditDisplayName);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Duplicate_computes_copy_name_and_suggested_key_reloads_and_toasts()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.DuplicateCommand.Execute(null);
        await vm.PendingOperation;

        ProfileDuplicateRequest request = Assert.Single(manager.DuplicateRequests);
        Assert.Equal("poe2", request.SourceKey);
        Assert.Equal("Path of Exile 2 Copy", request.DisplayName);
        Assert.Equal("path-of-exile-2-copy", request.Key);
        Assert.False(request.Activate);
        Assert.Equal(3, vm.Profiles.Count);
        Assert.Contains(vm.Profiles, item => item.Key == "path-of-exile-2-copy");
        Assert.Contains(toasts.Toasts, toast => toast.Message == "Duplicated profile: Path of Exile 2 Copy");
    }

    [Fact]
    public async Task Duplicate_truncates_copy_name_to_display_name_limit()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        string longName = new('A', 58);
        manager.Records[0] = manager.Records[0] with { DisplayName = longName };
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        row.DuplicateCommand.Execute(null);
        await vm.PendingOperation;

        ProfileDuplicateRequest request = Assert.Single(manager.DuplicateRequests);
        Assert.True(request.DisplayName.Length <= 60);
        Assert.EndsWith(" Copy", request.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duplicate_failure_sets_row_error()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];
        manager.OnDuplicate = _ =>
            Task.FromException<ProfileRecord>(new ProfileValidationException("A profile with key 'x' already exists."));

        row.DuplicateCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(row.HasError);
        Assert.Equal("A profile with key 'x' already exists.", row.ErrorMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Delete_is_two_step_confirms_reloads_and_toasts()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel first = vm.Profiles[0];
        ProfileRowViewModel second = vm.Profiles[1];

        Assert.True(first.CanDelete);
        Assert.True(first.DeleteCommand.CanExecute(null));
        Assert.False(first.IsConfirmingDelete);
        Assert.Equal("Delete this profile", first.DeleteTooltip);

        first.DeleteCommand.Execute(null);
        Assert.True(first.IsConfirmingDelete);
        Assert.False(second.IsConfirmingDelete);

        second.DeleteCommand.Execute(null);
        Assert.False(first.IsConfirmingDelete);
        Assert.True(second.IsConfirmingDelete);

        second.CancelDeleteCommand.Execute(null);
        Assert.False(second.IsConfirmingDelete);

        second.DeleteCommand.Execute(null);
        second.ConfirmDeleteCommand.Execute(null);
        await vm.PendingOperation;

        Assert.Equal("general", Assert.Single(manager.DeleteRequests));
        ProfileRowViewModel remaining = Assert.Single(vm.Profiles);
        Assert.Equal("poe2", remaining.Key);
        Assert.True(remaining.IsActive);
        Assert.False(remaining.CanDelete);
        Assert.False(remaining.DeleteCommand.CanExecute(null));
        Assert.Equal("At least one profile is required", remaining.DeleteDisabledTooltip);
        Assert.Equal("At least one profile is required", remaining.DeleteTooltip);
        Assert.False(vm.CanDeleteAny);
        Assert.Contains(toasts.Toasts, toast => toast.Message == "Deleted profile: General Gaming");
    }

    [Fact]
    public async Task Delete_is_disabled_with_tooltip_when_one_profile_remains()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager
        {
            Records =
            [
                new ProfileRecord
                {
                    Key = "poe2",
                    DisplayName = "Path of Exile 2",
                    MemorySchema = "poe2",
                    PromptFile = "profiles/poe2.md",
                    IsActive = true,
                },
            ],
        };
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = Assert.Single(vm.Profiles);

        Assert.False(vm.CanDeleteAny);
        Assert.False(row.CanDelete);
        Assert.False(row.DeleteCommand.CanExecute(null));
        Assert.Equal("At least one profile is required", row.DeleteDisabledTooltip);
        Assert.Equal("At least one profile is required", row.DeleteTooltip);

        row.DeleteCommand.Execute(null);
        Assert.False(row.IsConfirmingDelete);
        row.ConfirmDeleteCommand.Execute(null);
        await vm.PendingOperation;
        Assert.Empty(manager.DeleteRequests);
    }

    [Fact]
    public async Task Delete_requires_confirmation_before_calling_manager()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];

        Assert.False(row.ConfirmDeleteCommand.CanExecute(null));
        await vm.ConfirmDeleteAsync(row);

        Assert.Empty(manager.DeleteRequests);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Delete_failure_clears_confirming_and_sets_row_error()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel row = vm.Profiles[0];
        manager.OnDelete = _ =>
            Task.FromException<ProfileDeleteResult>(new ProfileValidationException("At least one profile must remain."));

        row.DeleteCommand.Execute(null);
        Assert.True(row.IsConfirmingDelete);
        row.ConfirmDeleteCommand.Execute(null);
        await vm.PendingOperation;

        Assert.False(row.IsConfirmingDelete);
        Assert.True(row.HasError);
        Assert.Equal("At least one profile must remain.", row.ErrorMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Delete_active_profile_reloads_with_new_active_badge()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        manager.Records.Add(new ProfileRecord
        {
            Key = "souls",
            DisplayName = "Souls / Action",
            MemorySchema = "generic",
            PromptFile = "profiles/souls.md",
            IsActive = false,
        });
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        ProfileRowViewModel active = vm.Profiles.Single(row => row.Key == "poe2");

        active.DeleteCommand.Execute(null);
        active.ConfirmDeleteCommand.Execute(null);
        await vm.PendingOperation;

        Assert.Equal("poe2", Assert.Single(manager.DeleteRequests));
        Assert.Equal(2, vm.Profiles.Count);
        Assert.True(vm.Profiles.Single(row => row.Key == "general").IsActive);
        Assert.False(vm.Profiles.Single(row => row.Key == "souls").IsActive);
    }

    [Fact]
    public async Task Create_success_shows_post_create_prompt_and_personalize_callback_dismisses_it()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var personalized = new List<(string Key, string DisplayName)>();
        var dismissed = new List<string>();
        var vm = new ProfileManagerViewModel(
            manager,
            new ImmediateUiDispatcher(),
            toasts,
            onPersonalizeNewProfile: (key, name) => personalized.Add((key, name)),
            onDismissNewProfilePrompt: key => dismissed.Add(key));

        Assert.False(vm.HasPostCreatePrompt);
        Assert.Equal(string.Empty, vm.PostCreatePromptMessage);
        Assert.False(vm.PersonalizeNewProfileCommand.CanExecute(null));
        Assert.False(vm.SkipNewProfilePersonalizationCommand.CanExecute(null));

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(vm.HasPostCreatePrompt);
        Assert.Equal("souls-run", vm.PostCreatePromptKey);
        Assert.Equal("Souls Run", vm.PostCreatePromptDisplayName);
        Assert.Equal(
            "Created Souls Run. Want to personalize it with a 3 to 4 question interview?",
            vm.PostCreatePromptMessage);
        Assert.True(vm.PersonalizeNewProfileCommand.CanExecute(null));
        Assert.True(vm.SkipNewProfilePersonalizationCommand.CanExecute(null));

        vm.PersonalizeNewProfileCommand.Execute(null);

        Assert.Equal(("souls-run", "Souls Run"), Assert.Single(personalized));
        Assert.Empty(dismissed);
        Assert.False(vm.HasPostCreatePrompt);
        Assert.Equal(string.Empty, vm.PostCreatePromptMessage);
        Assert.False(vm.PersonalizeNewProfileCommand.CanExecute(null));
    }

    [Fact]
    public async Task Create_post_create_skip_callback_and_new_form_clears_prompt()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var personalized = new List<(string Key, string DisplayName)>();
        var dismissed = new List<string>();
        var vm = new ProfileManagerViewModel(
            manager,
            new ImmediateUiDispatcher(),
            toasts,
            onPersonalizeNewProfile: (key, name) => personalized.Add((key, name)),
            onDismissNewProfilePrompt: key => dismissed.Add(key));

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;
        Assert.True(vm.HasPostCreatePrompt);

        vm.SkipNewProfilePersonalizationCommand.Execute(null);

        Assert.Equal(["souls-run"], dismissed);
        Assert.Empty(personalized);
        Assert.False(vm.HasPostCreatePrompt);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run 2";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;
        Assert.True(vm.HasPostCreatePrompt);

        vm.ToggleNewProfileCommand.Execute(null);
        Assert.False(vm.HasPostCreatePrompt);
        Assert.True(vm.IsCreatingProfile);
        vm.CancelNewProfileCommand.Execute(null);
        Assert.False(vm.IsCreatingProfile);
    }

    [Fact]
    public async Task Create_post_create_events_fire_without_callbacks_and_failed_create_shows_no_prompt()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(manager, new ImmediateUiDispatcher(), toasts);
        var personalized = new List<(string Key, string DisplayName)>();
        var dismissed = new List<string>();
        vm.PersonalizeNewProfileRequested += (key, name) => personalized.Add((key, name));
        vm.DismissNewProfilePersonalizationRequested += key => dismissed.Add(key);

        manager.OnCreate = _ => Task.FromException<ProfileRecord>(
            new ProfileValidationException("disk full"));
        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Broken";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;
        Assert.False(vm.HasPostCreatePrompt);
        Assert.Equal("disk full", vm.NewError);

        manager.OnCreate = null;
        vm.NewDisplayName = "Souls Run";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(vm.HasPostCreatePrompt);
        vm.PersonalizeNewProfileCommand.Execute(null);
        Assert.Equal(("souls-run", "Souls Run"), Assert.Single(personalized));
        Assert.Empty(dismissed);

        vm.ToggleNewProfileCommand.Execute(null);
        vm.NewDisplayName = "Souls Run 2";
        vm.CreateProfileCommand.Execute(null);
        await vm.PendingOperation;
        vm.SkipNewProfilePersonalizationCommand.Execute(null);
        Assert.Equal(["souls-run-2"], dismissed);
    }
}
