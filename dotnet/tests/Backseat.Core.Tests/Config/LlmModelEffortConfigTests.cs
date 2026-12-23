using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class LlmModelEffortConfigTests
{
    [Fact]
    public void ValidateLlmConfig_trims_model_and_normalizes_effort()
    {
        var llm = new LlmConfig { Model = "  gemini-4-neon  ", Effort = "  XHIGH  " };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal("gemini-4-neon", llm.Model);
        Assert.Equal("xhigh", llm.Effort);
    }

    [Fact]
    public void ValidateLlmConfig_handles_null_model_and_effort()
    {
        var llm = new LlmConfig { Model = null!, Effort = null! };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal("", llm.Model);
        Assert.Equal("", llm.Effort);
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    [InlineData("max")]
    [InlineData("HIGH")]
    [InlineData("  Medium  ")]
    public void ValidateLlmConfig_accepts_valid_effort_values(string effort)
    {
        var llm = new LlmConfig { Model = "claude-sonnet-5-5", Effort = effort };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(effort.Trim().ToLowerInvariant(), llm.Effort);
    }

    [Theory]
    [InlineData("gemini-4-neon-low")]
    [InlineData("gemini-4-neon-medium")]
    [InlineData("gemini-4-neon-high")]
    [InlineData("gemini-4-neon-xhigh")]
    [InlineData("gemini-4-neon-none")]
    [InlineData("gemini-4-neon-max")]
    [InlineData("gemini-4-carbon-medium")]
    [InlineData("gemini-4-hydrogen-xhigh")]
    [InlineData("gemini-helium-low")]
    [InlineData("gemini-helium-medium")]
    [InlineData("gemini-helium-high")]
    [InlineData("gemini-helium-xhigh")]
    [InlineData("claude-opus-5-5-medium")]
    [InlineData("claude-sonnet-5-5-medium")]
    [InlineData("GEMINI-4-NEON-HIGH")]
    [InlineData("  claude-sonnet-5-5-low  ")]
    public void ValidateLlmConfig_rejects_effort_when_model_has_effort_suffix(string model)
    {
        string normalizedModel = model.Trim();
        var llm = new LlmConfig { Model = model, Effort = "high" };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(llm));

        Assert.Equal(
            $"llm.effort cannot be set when llm.model '{normalizedModel}' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
    }

    [Theory]
    [InlineData("gemini-pro-orchestrator")]
    [InlineData("gemini-pro-orchestrator-neon")]
    [InlineData("gemini-4-neon")]
    public void ValidateLlmConfig_allows_effort_with_base_agy_models(string model)
    {
        var llm = new LlmConfig { Provider = "agy", Model = model, Effort = "high" };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(model, llm.Model);
        Assert.Equal("high", llm.Effort);
    }

    [Theory]
    [InlineData("gemini-4-neon-low")]
    [InlineData("gemini-4-neon-high")]
    public void ValidateLlmConfig_allows_empty_effort_with_suffixed_model(string model)
    {
        var llm = new LlmConfig { Model = model, Effort = "" };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(model, llm.Model);
        Assert.Equal("", llm.Effort);
    }

    [Theory]
    [InlineData("turbo", "turbo")]
    [InlineData("high low", "high low")]
    [InlineData("  ULTRA  ", "ULTRA")]
    [InlineData("x-high", "x-high")]
    public void ValidateLlmConfig_rejects_invalid_effort_with_exact_message(string effort, string rawTrimmed)
    {
        var llm = new LlmConfig { Effort = effort };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(llm));

        Assert.Equal(
            $"llm.effort must be empty or one of none, low, medium, high, xhigh, max, got '{rawTrimmed}'",
            ex.Message);
    }

    [Fact]
    public void Load_normalizes_trimmed_model_and_lowercased_effort()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmodel = \"  gemini-4-hydrogen  \"\neffort = \"  High  \"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("gemini-4-hydrogen", cfg.Llm.Model);
        Assert.Equal("high", cfg.Llm.Effort);
    }

    [Fact]
    public void Load_rejects_effort_with_suffixed_model()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmodel = \"gemini-4-neon-low\"\neffort = \"high\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(
            "llm.effort cannot be set when llm.model 'gemini-4-neon-low' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
    }

    [Fact]
    public void Load_rejects_invalid_effort_with_exact_message()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\neffort = \"  Turbo  \"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(
            "llm.effort must be empty or one of none, low, medium, high, xhigh, max, got 'Turbo'",
            ex.Message);
    }

    [Fact]
    public async Task Patch_model_and_effort_normalize_without_restart_required()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nmodel = \"gemini-4-neon-low\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Model = "  claude-sonnet-5-5  ", Effort = " MAX " },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("claude-sonnet-5-5", result.Config.Llm.Model);
        Assert.Equal("max", result.Config.Llm.Effort);
        Assert.Equal("claude-sonnet-5-5", cfg.Llm.Model);
        Assert.Equal("max", cfg.Llm.Effort);

        string text = File.ReadAllText(path);
        Assert.Contains("model = \"claude-sonnet-5-5\"", text, StringComparison.Ordinal);
        Assert.Contains("effort = \"max\"", text, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("claude-sonnet-5-5", reloaded.Llm.Model);
        Assert.Equal("max", reloaded.Llm.Effort);
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    [InlineData("max")]
    public async Task Patch_accepts_each_effort_choice_without_restart_required(string effort)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmodel = \"claude-sonnet-5-5\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Effort = effort } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal(effort, cfg.Llm.Effort);
        Assert.Equal(effort, new ConfigLoader().Load(path).Llm.Effort);
    }

    [Fact]
    public async Task Patch_rejects_effort_conflict_for_existing_suffixed_model_without_changes()
    {
        using var temp = new TempDirectory();
        const string original = "[llm]\nmodel = \"gemini-4-neon-low\"\neffort = \"\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Effort = "high" },
                Tts = new TtsConfigPatch { Speed = 1.3 },
            }));

        Assert.Equal(
            "llm.effort cannot be set when llm.model 'gemini-4-neon-low' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("", cfg.Llm.Effort);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_rejects_model_and_effort_conflict_without_changes()
    {
        using var temp = new TempDirectory();
        const string original = "[llm]\nmodel = \"claude-sonnet-5-5\"\neffort = \"\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = "gemini-4-neon-medium", Effort = "low" },
            }));

        Assert.Equal(
            "llm.effort cannot be set when llm.model 'gemini-4-neon-medium' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
        Assert.Equal("claude-sonnet-5-5", cfg.Llm.Model);
        Assert.Equal("", cfg.Llm.Effort);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_effort_only_returns_no_restart_and_keeps_example_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        string original = File.ReadAllText(path)
            .Replace("model = \"gemini-4-neon-low\"", "model = \"gemini-4-neon\"", StringComparison.Ordinal);
        File.WriteAllText(path, original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Effort = "High" } });

        Assert.Empty(result.RestartRequired);
        string updated = File.ReadAllText(path);
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("effort = \"high\"", updated, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("gemini-4-neon", reloaded.Llm.Model);
        Assert.Equal("high", reloaded.Llm.Effort);
    }

    [Theory]
    [InlineData("turbo", "llm.effort must be empty or one of none, low, medium, high, xhigh, max, got 'turbo'")]
    [InlineData("  Fancy  ", "llm.effort must be empty or one of none, low, medium, high, xhigh, max, got 'Fancy'")]
    public async Task Patch_invalid_effort_rejects_entire_patch_without_disk_or_memory_changes(
        string effort,
        string expectedMessage)
    {
        using var temp = new TempDirectory();
        const string original = "[llm]\nmodel = \"gemini-4-neon\"\neffort = \"low\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = "claude-opus-5-5-high", Effort = effort },
                Tts = new TtsConfigPatch { Speed = 1.3 },
            }));

        Assert.Equal(expectedMessage, ex.Message);
        Assert.Equal("gemini-4-neon", cfg.Llm.Model);
        Assert.Equal("low", cfg.Llm.Effort);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_model_to_empty_string_is_allowed_and_trimmed()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nmodel = \"gemini-4-neon-low\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Model = "   " } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("", cfg.Llm.Model);
        Assert.Equal("", result.Config.Llm.Model);
        Assert.Equal("", new ConfigLoader().Load(path).Llm.Model);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("omp")]
    public void ValidateLlmConfig_allows_effort_with_suffixed_model_for_non_agy_providers(string provider)
    {
        var llm = new LlmConfig
        {
            Provider = provider,
            Model = "gemini-4-neon-low",
            Effort = "  HIGH  ",
        };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(provider, llm.Provider);
        Assert.Equal("gemini-4-neon-low", llm.Model);
        Assert.Equal("high", llm.Effort);
    }

    [Fact]
    public void ValidateLlmConfig_still_rejects_effort_with_suffixed_model_for_explicit_agy_provider()
    {
        var llm = new LlmConfig
        {
            Provider = "agy",
            Model = "gemini-4-neon-low",
            Effort = "high",
        };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(llm));

        Assert.Equal(
            "llm.effort cannot be set when llm.model 'gemini-4-neon-low' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
    }

    [Fact]
    public void Load_accepts_suffixed_model_with_effort_for_claude_provider()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"claude\"\nmodel = \"gemini-4-neon-low\"\neffort = \"high\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("claude", cfg.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("high", cfg.Llm.Effort);
    }
}
