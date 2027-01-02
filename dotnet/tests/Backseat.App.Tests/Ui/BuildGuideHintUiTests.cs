using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class BuildGuideHintUiTests
{
    [Fact]
    public void Hint_toggle_and_copy_prompt_update_state_and_reset_on_panel_close()
    {
        using var toasts = CreateToastService();
        string? copied = null;
        GuidesViewModel vm = CreateViewModel(toasts, text => copied = text);

        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);
        Assert.DoesNotContain('\u2014', GuidesViewModel.BuildGuidePromptText);
        Assert.DoesNotContain("build.md", GuidesViewModel.BuildGuidePromptText, StringComparison.OrdinalIgnoreCase);

        vm.OpenAddGuideCommand.Execute(null);
        Assert.True(vm.IsGuidePanelOpen);
        Assert.False(vm.IsBuildGuideHintExpanded);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        Assert.True(vm.IsBuildGuideHintExpanded);

        vm.CopyBuildGuidePromptCommand.Execute(null);
        Assert.Equal(GuidesViewModel.BuildGuidePromptText, copied);
        Assert.True(vm.BuildGuidePromptCopied);
        Assert.Equal("Copied", vm.CopyBuildGuidePromptLabel);
        Assert.Equal("Prompt copied. Paste it with a build guide into any AI or Backseat.", toasts.Toasts.LastOrDefault()?.Message);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        vm.CopyBuildGuidePromptCommand.Execute(null);
        Assert.True(vm.IsBuildGuideHintExpanded);
        Assert.True(vm.BuildGuidePromptCopied);

        vm.CancelGuidePanelCommand.Execute(null);
        Assert.False(vm.IsGuidePanelOpen);
        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
    }

    [Fact]
    public void Copy_prompt_failure_surfaces_error_toast_without_marking_copied()
    {
        using var toasts = CreateToastService();
        GuidesViewModel vm = CreateViewModel(
            toasts,
            _ => throw new InvalidOperationException("Could not copy to clipboard: busy"));

        vm.OpenAddGuideCommand.Execute(null);
        vm.ToggleBuildGuideHintCommand.Execute(null);
        vm.CopyBuildGuidePromptCommand.Execute(null);

        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);
        Assert.NotEmpty(toasts.Toasts);
        Assert.Equal("Could not copy to clipboard: busy", toasts.Toasts.Last().Message);
    }

    private static GuidesViewModel CreateViewModel(ToastService toasts, Action<string> copyText)
    {
        var profiles = new StaticProfileService(key => new ProfileDocument
        {
            Key = key,
            DisplayName = "Path of Exile 2",
            PromptFile = $"profiles/{key}.md",
            Content = "## Act 1\n- Spark\n",
        });
        var guides = new StaticGuideService([]);
        var vm = new GuidesViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            profiles,
            guides,
            copyText: copyText);
        vm.SetActiveProfile("poe2");
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return vm;
    }

    private static ToastService CreateToastService()
    {
        return new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopTimer());
    }

    private sealed class StaticProfileService : IProfileDocumentService
    {
        private readonly Func<string, ProfileDocument> _document;

        public StaticProfileService(Func<string, ProfileDocument> document) => _document = document;

        public Task<ProfileDocument> GetAsync(string profileKey) => Task.FromResult(_document(profileKey));

        public Task SaveAsync(string profileKey, string content) => Task.CompletedTask;

        public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
    }

    private sealed class StaticGuideService : IGuideService
    {
        private readonly IReadOnlyList<GuideSummary> _guides;

        public StaticGuideService(IReadOnlyList<GuideSummary> guides) => _guides = guides;

        public IReadOnlyList<GuideSummary> List(string profileKey) => _guides;

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload) =>
            Task.FromResult(new GuideMutation());

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload) =>
            Task.FromResult(new GuideMutation());

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId) =>
            Task.FromResult(new GuideMutation());

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId) =>
            Task.FromResult(new GuideMutation());
    }

    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
