using System.IO;
using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Storage;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class ProfileDocumentServiceTests
{
    private const string ConfigToml = """
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"
gear_file = "profiles/poe2_gear.md"
memory_schema = "poe2"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
memory_schema = "generic"
""";

    [Fact]
    public async Task Get_reads_prompt_file_and_missing_file_returns_empty()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigToml);
        temp.WriteFile("profiles/poe2.md", "hello prompt");
        AppConfig config = new ConfigLoader().Load(configPath);
        var orchestrator = new AppTestOrchestrator();
        var service = new ProfileDocumentService(config, orchestrator, workspaceRoot: temp.Root);

        ProfileDocument poe = await service.GetAsync("poe2");
        Assert.Equal("poe2", poe.Key);
        Assert.Equal("Path of Exile 2", poe.DisplayName);
        Assert.Equal(Path.GetFullPath(temp.Combine("profiles", "poe2.md")), poe.PromptFile);
        Assert.Equal("hello prompt", poe.Content);

        ProfileDocument general = await service.GetAsync("general");
        Assert.Equal(string.Empty, general.Content);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetAsync("missing"));
    }

    [Fact]
    public async Task Save_writes_atomically_syncs_active_guide_and_reloads_prompt()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigToml);
        AppConfig config = new ConfigLoader().Load(configPath);
        var orchestrator = new AppTestOrchestrator();
        var guideStore = new GuideStore(temp.Root, config.Profiles);
        GuideMutation created = await guideStore.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "Starter",
                Content = "## Act 1\n### Notes\n- old guide content",
                Activate = true,
            });
        string guideId = Assert.IsType<string>(created.ActiveGuideId);
        string guidePath = temp.Combine("profiles", "guides", "poe2", $"{guideId}.md");
        var fileStore = new RecordingAtomicFileStore(new AtomicFileStore());
        var service = new ProfileDocumentService(
            config,
            orchestrator,
            guideStore,
            temp.Root,
            fileStore);

        const string updated = "## Act 1\n### Notes\n- updated guide content";
        await service.SaveAsync("poe2", updated);

        Assert.Single(fileStore.Writes);
        Assert.Equal(temp.Combine("profiles", "poe2.md"), fileStore.Writes[0].Path);
        Assert.Equal(updated, File.ReadAllText(temp.Combine("profiles", "poe2.md")));
        Assert.Equal(updated, File.ReadAllText(guidePath));
        Assert.Equal([("poe2", updated)], orchestrator.ReloadPromptCalls);

        ProfileDocument reloaded = await service.GetAsync("poe2");
        Assert.Equal(updated, reloaded.Content);
    }

    [Fact]
    public async Task Save_without_prompt_file_throws_validation_error()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigToml);
        AppConfig config = new ConfigLoader().Load(configPath);
        config.Profiles["poe2"].PromptFile = string.Empty;
        var service = new ProfileDocumentService(config, new AppTestOrchestrator(), workspaceRoot: temp.Root);

        await Assert.ThrowsAsync<GuideValidationException>(() => service.SaveAsync("poe2", "content"));
    }

    [Fact]
    public async Task ActivateProfile_switches_orchestrator_and_updates_active_profile()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigToml);
        AppConfig config = new ConfigLoader().Load(configPath);
        var orchestrator = new AppTestOrchestrator();
        var service = new ProfileDocumentService(config, orchestrator, workspaceRoot: temp.Root);

        await service.ActivateProfileAsync("general");

        Assert.Equal(["general"], orchestrator.SwitchProfileCalls);
        Assert.Equal("general", config.ActiveProfileKey);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ActivateProfileAsync("missing"));
    }

    [Fact]
    public async Task Prompt_file_outside_workspace_is_rejected()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigToml);
        AppConfig config = new ConfigLoader().Load(configPath);
        config.Profiles["poe2"].PromptFile = "../outside.md";
        var service = new ProfileDocumentService(config, new AppTestOrchestrator(), workspaceRoot: temp.Root);

        await Assert.ThrowsAsync<GuidePathException>(() => service.GetAsync("poe2"));
    }

    private sealed class RecordingAtomicFileStore : IAtomicFileStore
    {
        private readonly IAtomicFileStore _inner;

        public RecordingAtomicFileStore(IAtomicFileStore inner)
        {
            _inner = inner;
        }

        public List<(string Path, string Content)> Writes { get; } = [];

        public void WriteText(string path, string content)
        {
            Writes.Add((path, content));
            _inner.WriteText(path, content);
        }
    }
}
