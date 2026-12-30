using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class LlmProviderConfigTests
{
    [Fact]
    public void Llm_config_defaults_provider_to_agy()
    {
        Assert.Equal("agy", new LlmConfig().Provider);
        Assert.Equal("agy", new LlmConfigView().Provider);
        Assert.Equal("agy", new ConfigView().Llm.Provider);
        Assert.Null(new LlmConfigPatch().Provider);
    }

    [Fact]
    public void Load_missing_provider_defaults_to_agy()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nmodel = \"gemini-4-neon-low\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("agy", cfg.Llm.Provider);
    }

    [Fact]
    public void Load_reads_provider_and_normalizes_known_values()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"claude\"\nmodel = \"sonnet\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("claude", cfg.Llm.Provider);

        path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"  OMP  \"\nmodel = \"opencode-go/glm-5.4\"\n");

        cfg = new ConfigLoader().Load(path);
        Assert.Equal("pi", cfg.Llm.Provider);
    }

    [Theory]
    [InlineData("bogus", "bogus")]
    [InlineData("  Bogus  ", "Bogus")]
    public void Load_rejects_unknown_provider_with_exact_message(string raw, string trimmed)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[llm]\nprovider = \"{raw}\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(
            $"llm.provider must be one of agy, claude, codex, pi, gemini, openai, openrouter, local, got '{trimmed}'",
            ex.Message);
    }

    [Fact]
    public void Load_rejects_non_string_provider_with_load_type_error()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nprovider = 1\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal("[llm].provider must be str, got int 1", ex.Message);
    }

    [Theory]
    [InlineData(null, "agy")]
    [InlineData("", "agy")]
    [InlineData("   ", "agy")]
    [InlineData("  CLAUDE  ", "claude")]
    [InlineData("omp", "pi")]
    [InlineData("pi", "pi")]
    [InlineData("  OMP  ", "pi")]
    public void ValidateLlmConfig_normalizes_provider(string? raw, string expected)
    {
        var llm = new LlmConfig { Provider = raw! };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(expected, llm.Provider);
    }

    [Fact]
    public void ValidateLlmConfig_rejects_unknown_provider_with_exact_message()
    {
        var llm = new LlmConfig { Provider = "  Bogus  " };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(llm));

        Assert.Equal(
            "llm.provider must be one of agy, claude, codex, pi, gemini, openai, openrouter, local, got 'Bogus'",
            ex.Message);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("pi")]
    public void ValidateLlmConfig_allows_suffixed_model_with_effort_for_non_agy_provider(string provider)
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
    public void ValidateLlmConfig_rejects_suffixed_model_with_effort_when_provider_is_agy()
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
    public async Task Patch_provider_only_is_hot_reloadable_writes_and_reloads()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon-low\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Provider = "  CLAUDE  " } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("claude", result.Config.Llm.Provider);
        Assert.Equal("claude", cfg.Llm.Provider);
        string text = File.ReadAllText(path);
        Assert.Contains("provider = \"claude\"", text, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("claude", reloaded.Llm.Provider);
    }

    [Fact]
    public async Task Patch_combined_provider_model_and_effort_validates_atomically()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon-low\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "claude",
                Model = "  sonnet  ",
                Effort = " LOW ",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("claude", result.Config.Llm.Provider);
        Assert.Equal("sonnet", result.Config.Llm.Model);
        Assert.Equal("low", result.Config.Llm.Effort);
        Assert.Equal("claude", cfg.Llm.Provider);
        Assert.Equal("sonnet", cfg.Llm.Model);
        Assert.Equal("low", cfg.Llm.Effort);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("claude", reloaded.Llm.Provider);
        Assert.Equal("sonnet", reloaded.Llm.Model);
        Assert.Equal("low", reloaded.Llm.Effort);
    }

    [Fact]
    public async Task Patch_provider_scoped_suffix_conflict_follows_active_provider()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "claude",
                Model = "gemini-4-neon-low",
                Effort = "high",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("claude", cfg.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("high", cfg.Llm.Effort);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Provider = "agy" },
            }));

        Assert.Equal(
            "llm.effort cannot be set when llm.model 'gemini-4-neon-low' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID",
            ex.Message);
        Assert.Equal("claude", cfg.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("high", cfg.Llm.Effort);
        Assert.Equal("claude", new ConfigLoader().Load(path).Llm.Provider);
    }

    [Fact]
    public async Task Patch_invalid_provider_rejects_entire_patch_without_disk_or_memory_changes()
    {
        using var temp = new TempDirectory();
        const string original =
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon-low\"\n\n[tts]\nspeed = 1.08\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Provider = "bogus", Model = "sonnet", Effort = "high" },
                Tts = new TtsConfigPatch { Speed = 1.3 },
            }));

        Assert.Equal(
            "llm.provider must be one of agy, claude, codex, pi, gemini, openai, openrouter, local, got 'bogus'",
            ex.Message);
        Assert.Equal("agy", cfg.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("", cfg.Llm.Effort);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_empty_provider_normalizes_to_agy()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"claude\"\nmodel = \"sonnet\"\neffort = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Provider = "   " } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("agy", result.Config.Llm.Provider);
        Assert.Equal("agy", cfg.Llm.Provider);
        Assert.Equal("agy", new ConfigLoader().Load(path).Llm.Provider);
    }

    [Fact]
    public async Task Patch_provider_preserves_example_config_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        string original = File.ReadAllText(path);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "pi",
                Model = "opencode-go/deepseek-v4.1-flash",
                Effort = "low",
            },
        });

        Assert.Empty(result.RestartRequired);
        string updated = File.ReadAllText(path);
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Equal(60, updated.Count(static c => c == '#'));
        Assert.Contains(
            "# Subscription CLI backend: agy, claude, codex, or pi (no API key)",
            updated,
            StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("pi", reloaded.Llm.Provider);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", reloaded.Llm.Model);
        Assert.Equal("low", reloaded.Llm.Effort);
    }

    [Fact]
    public void ToView_maps_provider()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "pi";

        Assert.Equal("pi", ConfigService.ToView(cfg).Llm.Provider);
    }

    [Fact]
    public void Catalog_profiles_have_exact_order_labels_binaries_and_defaults()
    {
        Assert.Equal(
            new[] { "agy", "claude", "codex", "pi", "gemini", "openai", "openrouter", "local" },
            LlmProviderCatalog.Providers.Select(static p => p.Key));
        Assert.Equal(
            new[]
            {
                "Antigravity (agy)",
                "Claude Code (claude)",
                "Codex CLI (codex)",
                "pi",
                "Google Gemini (API Key)",
                "OpenAI (API Key)",
                "OpenRouter (API Key)",
                "Local LLM (Ollama / LM Studio)",
            },
            LlmProviderCatalog.Providers.Select(static p => p.DisplayName));
        Assert.Equal(
            new[] { "agy", "claude", "codex", "pi", "", "", "", "" },
            LlmProviderCatalog.Providers.Select(static p => p.BinaryName));
        Assert.Equal(
            new[]
            {
                "gemini-4-neon-low",
                "sonnet",
                "",
                "opencode-go/deepseek-v4.1-flash",
                "gemini-2.5-flash",
                "gpt-5.4-mini",
                "google/gemini-2.5-flash",
                "",
            },
            LlmProviderCatalog.Providers.Select(static p => p.DefaultModel));
        Assert.Equal(
            new[]
            {
                LlmProviderId.Agy,
                LlmProviderId.Claude,
                LlmProviderId.Codex,
                LlmProviderId.Pi,
                LlmProviderId.Gemini,
                LlmProviderId.OpenAi,
                LlmProviderId.OpenRouter,
                LlmProviderId.Local,
            },
            LlmProviderCatalog.Providers.Select(static p => p.Id));
        Assert.Equal(
            new[]
            {
                LlmProviderKind.Cli,
                LlmProviderKind.Cli,
                LlmProviderKind.Cli,
                LlmProviderKind.Cli,
                LlmProviderKind.HttpApi,
                LlmProviderKind.HttpApi,
                LlmProviderKind.HttpApi,
                LlmProviderKind.Local,
            },
            LlmProviderCatalog.Providers.Select(static p => p.Kind));
        Assert.Equal(
            new[] { false, false, false, false, true, true, true, false },
            LlmProviderCatalog.Providers.Select(static p => p.RequiresApiKey));
        Assert.Equal("agy", LlmProviderCatalog.DefaultProviderKey);
        Assert.Equal("agy", LlmProviderCatalog.Agy);
        Assert.Equal("claude", LlmProviderCatalog.Claude);
        Assert.Equal("codex", LlmProviderCatalog.Codex);
        Assert.Equal("pi", LlmProviderCatalog.Pi);
        Assert.Equal("gemini", LlmProviderCatalog.Gemini);
        Assert.Equal("openai", LlmProviderCatalog.OpenAi);
        Assert.Equal("openrouter", LlmProviderCatalog.OpenRouter);
        Assert.Equal("local", LlmProviderCatalog.Local);
        Assert.Equal(
            "agy, claude, codex, pi, gemini, openai, openrouter, local",
            LlmProviderCatalog.ProviderListText);
        Assert.Equal("gemini-4-neon-low", LlmProviderCatalog.AgyDefaultModel);
        Assert.Equal("sonnet", LlmProviderCatalog.ClaudeDefaultModel);
        Assert.Equal("", LlmProviderCatalog.CodexDefaultModel);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", LlmProviderCatalog.PiDefaultModel);
        Assert.Equal("gemini-2.5-flash", LlmProviderCatalog.GeminiDefaultModel);
        Assert.Equal("gpt-5.4-mini", LlmProviderCatalog.OpenAiDefaultModel);
        Assert.Equal("google/gemini-2.5-flash", LlmProviderCatalog.OpenRouterDefaultModel);
        Assert.Equal("", LlmProviderCatalog.LocalDefaultModel);
        Assert.Equal("http://localhost:11434/v1", LlmProviderCatalog.LocalDefaultBaseEndpoint);
        Assert.Equal("http://localhost:1234/v1", LlmProviderCatalog.LocalStudioBaseEndpoint);
        Assert.Equal("none, low, medium, high, xhigh, max", LlmProviderCatalog.EffortChoices);
    }

    [Fact]
    public void Catalog_curated_models_match_contract_order_and_labels()
    {
        Assert.Equal(
            new[]
            {
                "gemini-4-neon-low=Gemini Neon (Low)",
                "gemini-4-neon-medium=Gemini Neon (Medium)",
                "gemini-4-neon-high=Gemini Neon (High)",
                "gemini-4-neon-xhigh=Gemini Neon (XHigh)",
                "gemini-4-hydrogen-low=Gemini Hydrogen (Low)",
                "gemini-4-hydrogen-medium=Gemini Hydrogen (Medium)",
                "gemini-4-hydrogen-high=Gemini Hydrogen (High)",
                "gemini-4-hydrogen-xhigh=Gemini Hydrogen (XHigh)",
                "gemini-4-carbon-low=Gemini Carbon (Low)",
                "gemini-4-carbon-medium=Gemini Carbon (Medium)",
                "gemini-4-carbon-high=Gemini Carbon (High)",
                "gemini-helium-low=Gemini Helium (Low)",
                "gemini-helium-medium=Gemini Helium (Medium)",
                "gemini-helium-high=Gemini Helium (High)",
                "gemini-helium-xhigh=Gemini Helium (XHigh)",
                "gemini-pro-orchestrator-neon=Orchestrator (Neon)",
                "gemini-pro-orchestrator=Orchestrator (Carbon)",
                "claude-sonnet-5-5-low=Claude Sonnet 5.5 (Low)",
                "claude-sonnet-5-5-medium=Claude Sonnet 5.5 (Medium)",
                "claude-sonnet-5-5-high=Claude Sonnet 5.5 (High)",
                "claude-opus-5-5-low=Claude Opus 5.5 (Low)",
                "claude-opus-5-5-medium=Claude Opus 5.5 (Medium)",
                "claude-opus-5-5-high=Claude Opus 5.5 (High)",
            },
            ModelSummary("agy"));
        Assert.Equal(
            new[]
            {
                "sonnet=Sonnet (latest)",
                "opus=Opus (latest)",
                "fable=Fable (latest)",
            },
            ModelSummary("claude"));
        Assert.Equal(
            new[]
            {
                "gpt-6.3-astra=GPT-6.3 Astra",
                "gpt-6-luna=GPT-6 Luna",
                "gpt-5.6-luna=GPT-5.6 Luna",
            },
            ModelSummary("codex"));
        Assert.Equal(
            new[]
            {
                "opencode-go/deepseek-v4.1-flash=DeepSeek V4.1 Flash",
                "opencode-go/glm-5.4=GLM-5.4",
                "opencode-go/kimi-k3=Kimi K3",
                "opencode-go/gemini-4-argon=Gemini 4 Argon",
                "opencode-go/claude-haiku-5-5=Claude Haiku 5.5",
                "opencode-go/gpt-6-luna=GPT-6 Luna",
            },
            ModelSummary("pi"));
        Assert.Equal(ModelSummary("pi"), ModelSummary("omp"));
        Assert.Empty(ModelSummary("local"));
        Assert.Equal(
            new[]
            {
                "gemini-2.5-flash=Gemini 2.5 Flash",
                "gemini-2.5-pro=Gemini 2.5 Pro",
                "gemini-2.5-flash-lite=Gemini 2.5 Flash-Lite",
            },
            ModelSummary("gemini"));
        Assert.Equal(
            new[]
            {
                "gpt-5.4-mini=GPT-5.4 Mini",
                "gpt-5.4=GPT-5.4",
                "gpt-4o-mini=GPT-4o Mini",
                "gpt-4o=GPT-4o",
            },
            ModelSummary("openai"));
        Assert.Equal(
            new[]
            {
                "google/gemini-2.5-flash=Gemini 2.5 Flash (OpenRouter)",
                "openai/gpt-5.4-mini=GPT-5.4 Mini (OpenRouter)",
                "anthropic/claude-sonnet-4.5=Claude Sonnet 4.5 (OpenRouter)",
            },
            ModelSummary("openrouter"));
        Assert.Equal("Sonnet (latest)", new LlmModelOption("sonnet", "Sonnet (latest)").ToString());
    }

    [Fact]
    public void Catalog_keys_known_and_label_lookups()
    {
        Assert.True(LlmProviderCatalog.IsKnown("agy"));
        Assert.True(LlmProviderCatalog.IsKnown("  CLAUDE  "));
        Assert.True(LlmProviderCatalog.IsKnown("Codex"));
        Assert.True(LlmProviderCatalog.IsKnown("pi"));
        Assert.True(LlmProviderCatalog.IsKnown("omp"));
        Assert.True(LlmProviderCatalog.IsKnown("gemini"));
        Assert.True(LlmProviderCatalog.IsKnown("  OPENAI  "));
        Assert.True(LlmProviderCatalog.IsKnown("OpenRouter"));
        Assert.True(LlmProviderCatalog.IsKnown("local"));
        Assert.False(LlmProviderCatalog.IsKnown(null));
        Assert.False(LlmProviderCatalog.IsKnown(""));
        Assert.False(LlmProviderCatalog.IsKnown("bogus"));

        Assert.True(LlmProviderCatalog.IsHttpApiProvider("gemini"));
        Assert.True(LlmProviderCatalog.IsHttpApiProvider("openai"));
        Assert.True(LlmProviderCatalog.IsHttpApiProvider("openrouter"));
        Assert.False(LlmProviderCatalog.IsHttpApiProvider("local"));
        Assert.False(LlmProviderCatalog.IsHttpApiProvider("agy"));
        Assert.False(LlmProviderCatalog.IsHttpApiProvider("bogus"));
        Assert.False(LlmProviderCatalog.IsHttpApiProvider(null));
        Assert.True(LlmProviderCatalog.IsCliProvider("agy"));
        Assert.True(LlmProviderCatalog.IsCliProvider("claude"));
        Assert.True(LlmProviderCatalog.IsCliProvider("codex"));
        Assert.True(LlmProviderCatalog.IsCliProvider("pi"));
        Assert.True(LlmProviderCatalog.IsCliProvider("omp"));
        Assert.False(LlmProviderCatalog.IsCliProvider("local"));
        Assert.False(LlmProviderCatalog.IsCliProvider("gemini"));
        Assert.False(LlmProviderCatalog.IsCliProvider("bogus"));
        Assert.Equal(LlmProviderKind.HttpApi, LlmProviderCatalog.GetProviderKind("gemini"));
        Assert.Equal(LlmProviderKind.Cli, LlmProviderCatalog.GetProviderKind("agy"));
        Assert.Equal(LlmProviderKind.Local, LlmProviderCatalog.GetProviderKind("local"));
        Assert.True(LlmProviderCatalog.IsLocalProvider("local"));
        Assert.True(LlmProviderCatalog.IsLocalProvider("  LOCAL  "));
        Assert.False(LlmProviderCatalog.IsLocalProvider("openai"));
        Assert.False(LlmProviderCatalog.IsLocalProvider("bogus"));
        Assert.False(LlmProviderCatalog.IsLocalProvider(null));
        Assert.True(LlmProviderCatalog.RequiresApiKeyFor("openrouter"));
        Assert.False(LlmProviderCatalog.RequiresApiKeyFor("pi"));
        Assert.False(LlmProviderCatalog.RequiresApiKeyFor("local"));
        Assert.True(LlmProviderCatalog.IsApiKeyOptionalFor("local"));
        Assert.True(LlmProviderCatalog.IsApiKeyOptionalFor("pi"));
        Assert.False(LlmProviderCatalog.IsApiKeyOptionalFor("openai"));
        Assert.False(LlmProviderCatalog.IsApiKeyOptionalFor("bogus"));
        Assert.Equal(
            LlmProviderCatalog.LocalDefaultBaseEndpoint,
            LlmProviderCatalog.BaseEndpointFor("local"));
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta",
            LlmProviderCatalog.BaseEndpointFor("gemini"));
        Assert.Equal("https://api.openai.com/v1", LlmProviderCatalog.BaseEndpointFor("openai"));
        Assert.Equal("https://openrouter.ai/api/v1", LlmProviderCatalog.BaseEndpointFor("openrouter"));

        Assert.Equal("agy", LlmProviderCatalog.NormalizeKey(null));
        Assert.Equal("agy", LlmProviderCatalog.NormalizeKey(""));
        Assert.Equal("agy", LlmProviderCatalog.NormalizeKey("   "));
        Assert.Equal("pi", LlmProviderCatalog.NormalizeKey("  OMP  "));
        Assert.Equal("pi", LlmProviderCatalog.NormalizeKey("omp"));
        Assert.Equal("local", LlmProviderCatalog.NormalizeKey("  LOCAL  "));
        Assert.Equal("gemini", LlmProviderCatalog.NormalizeKey("  Gemini  "));

        Assert.Equal(LlmProviderId.Agy, LlmProviderCatalog.ParseId(null));
        Assert.Equal(LlmProviderId.Agy, LlmProviderCatalog.ParseId(" AGY "));
        Assert.Equal(LlmProviderId.Claude, LlmProviderCatalog.ParseId("claude"));
        Assert.Equal(LlmProviderId.Codex, LlmProviderCatalog.ParseId("codex"));
        Assert.Equal(LlmProviderId.Pi, LlmProviderCatalog.ParseId("pi"));
        Assert.Equal(LlmProviderId.Pi, LlmProviderCatalog.ParseId("omp"));
        Assert.Equal(LlmProviderId.Gemini, LlmProviderCatalog.ParseId("gemini"));
        Assert.Equal(LlmProviderId.OpenAi, LlmProviderCatalog.ParseId("openai"));
        Assert.Equal(LlmProviderId.OpenRouter, LlmProviderCatalog.ParseId("openrouter"));
        Assert.Equal(LlmProviderId.Local, LlmProviderCatalog.ParseId("local"));

        Assert.Equal("Antigravity (agy)", LlmProviderCatalog.LabelForProvider("agy"));
        Assert.Equal("Claude Code (claude)", LlmProviderCatalog.LabelForProvider("  claude  "));
        Assert.Equal("Google Gemini (API Key)", LlmProviderCatalog.LabelForProvider("gemini"));
        Assert.Equal("OpenAI (API Key)", LlmProviderCatalog.LabelForProvider("openai"));
        Assert.Equal("OpenRouter (API Key)", LlmProviderCatalog.LabelForProvider("openrouter"));
        Assert.Equal("pi", LlmProviderCatalog.LabelForProvider("pi"));
        Assert.Equal("pi", LlmProviderCatalog.LabelForProvider("omp"));
        Assert.Equal("Local LLM (Ollama / LM Studio)", LlmProviderCatalog.LabelForProvider("local"));
        Assert.Equal("Gemini Neon (Low)", LlmProviderCatalog.LabelForModel("agy", "gemini-4-neon-low"));
        Assert.Equal("Sonnet (latest)", LlmProviderCatalog.LabelForModel("claude", "sonnet"));
        Assert.Equal("custom-model", LlmProviderCatalog.LabelForModel("pi", "  custom-model  "));
        Assert.Equal("custom-model", LlmProviderCatalog.LabelForModel("omp", "  custom-model  "));
        Assert.Equal("", LlmProviderCatalog.LabelForModel("codex", null));

        Assert.True(LlmProviderCatalog.IsCuratedModel("agy", "gemini-4-neon-low"));
        Assert.False(LlmProviderCatalog.IsCuratedModel("agy", "sonnet"));
        Assert.False(LlmProviderCatalog.IsCuratedModel("claude", "gemini-4-neon-low"));
        Assert.True(LlmProviderCatalog.IsCuratedModel("pi", "opencode-go/glm-5.4"));
        Assert.True(LlmProviderCatalog.IsCuratedModel("omp", "opencode-go/glm-5.4"));
        Assert.True(LlmProviderCatalog.IsCuratedModel("gemini", "gemini-2.5-flash"));
        Assert.True(LlmProviderCatalog.IsCuratedModel("openai", "gpt-5.4-mini"));
        Assert.True(LlmProviderCatalog.IsCuratedModel("openrouter", "google/gemini-2.5-flash"));
        Assert.False(LlmProviderCatalog.IsCuratedModel("pi", ""));
        Assert.False(LlmProviderCatalog.IsCuratedModel("pi", null));
        Assert.False(LlmProviderCatalog.IsCuratedModel("local", "anything"));
    }

    [Fact]
    public void Catalog_unknown_profile_throws_with_provider_key()
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => LlmProviderCatalog.ProfileFor("  Bogus  "));

        Assert.Contains("bogus", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("agy", "claude", "sonnet", false, "sonnet")]
    [InlineData("agy", "claude", "  sonnet  ", false, "sonnet")]
    [InlineData("agy", "claude", "", false, "sonnet")]
    [InlineData("agy", "claude", null, false, "sonnet")]
    [InlineData("agy", "claude", "custom-model", true, "custom-model")]
    [InlineData("agy", "claude", "custom-model", false, "sonnet")]
    [InlineData("agy", "claude", "gemini-4-neon-low", true, "sonnet")]
    [InlineData("claude", "pi", "sonnet", true, "opencode-go/deepseek-v4.1-flash")]
    [InlineData("claude", "pi", "opencode-go/glm-5.4", false, "opencode-go/glm-5.4")]
    [InlineData("claude", "omp", "sonnet", true, "opencode-go/deepseek-v4.1-flash")]
    [InlineData("pi", "agy", "   ", true, "gemini-4-neon-low")]
    [InlineData("agy", "local", "gpt-5.4-mini", true, "")]
    [InlineData("local", "openai", "custom-local-model", true, "gpt-5.4-mini")]
    [InlineData("local", "openai", "gpt-5.4-mini", true, "gpt-5.4-mini")]
    [InlineData("agy", "codex", "gemini-4-neon-low", true, "")]
    [InlineData("agy", "codex", "", false, "")]
    [InlineData("codex", "agy", "gpt-6.3-astra", true, "gemini-4-neon-low")]
    public void ResolveModelAfterProviderSwitch_picks_compatible_curated_or_default(
        string previousProvider,
        string nextProvider,
        string? currentModel,
        bool keepCustomModel,
        string expected)
    {
        string resolved = LlmProviderCatalog.ResolveModelAfterProviderSwitch(
            previousProvider,
            nextProvider,
            currentModel,
            keepCustomModel);

        Assert.Equal(expected, resolved);
    }

    [Theory]
    [InlineData("agy", "gemini-4-neon-low", "high", "")]
    [InlineData("agy", "gemini-4-neon-low", " High ", "")]
    [InlineData("agy", "gemini-4-neon-low", "", "")]
    [InlineData("agy", "gemini-4-neon", " High ", "high")]
    [InlineData("agy", "gemini-4-neon", "", "")]
    [InlineData("claude", "gemini-4-neon-low", "high", "high")]
    [InlineData("pi", "gemini-4-neon-low", " MAX ", "max")]
    [InlineData("local", "llama3.2:latest", " high ", "high")]
    [InlineData("codex", "gemini-4-neon-low", " none ", "none")]
    public void ResolveEffortAfterModelSwitch_clears_conflict_only_for_agy(
        string provider,
        string model,
        string currentEffort,
        string expected)
    {
        string resolved = LlmProviderCatalog.ResolveEffortAfterModelSwitch(provider, model, currentEffort);

        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void Load_migrates_legacy_omp_provider_to_pi()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"omp\"\nmodel = \"opencode-go/deepseek-v4.1-flash\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("pi", cfg.Llm.Provider);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", cfg.Llm.Model);
    }

    [Fact]
    public async Task Patch_legacy_omp_provider_normalizes_and_persists_pi()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon-low\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Llm = new LlmConfigPatch { Provider = "  OMP  " } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("pi", result.Config.Llm.Provider);
        Assert.Equal("pi", cfg.Llm.Provider);
        Assert.Contains("provider = \"pi\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("pi", new ConfigLoader().Load(path).Llm.Provider);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1")]
    [InlineData("http://localhost:11434/v1/", "http://localhost:11434/v1")]
    [InlineData("http://127.0.0.1:1234/v1", "http://127.0.0.1:1234/v1")]
    [InlineData("https://localhost:8443/v1", "https://localhost:8443/v1")]
    [InlineData("https://127.0.0.1/v1", "https://127.0.0.1/v1")]
    [InlineData("http://[::1]", "http://[::1]")]
    [InlineData("http://[::1]:11434", "http://[::1]:11434")]
    [InlineData("http://[::1]:11434/v1", "http://[::1]:11434/v1")]
    [InlineData("http://[::1]:11434/v1/", "http://[::1]:11434/v1")]
    [InlineData("https://[::1]:8443/v1", "https://[::1]:8443/v1")]
    [InlineData("https://[::1]/v1", "https://[::1]/v1")]
    public void ValidateLocalApiBaseUrlValue_accepts_empty_or_strict_loopback_urls(
        string raw,
        string expected)
    {
        Assert.Equal(expected, ConfigValidator.ValidateLocalApiBaseUrlValue(raw));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("http://example.com/v1")]
    [InlineData("http://0.0.0.0:11434/v1")]
    [InlineData("http://10.0.0.5:11434/v1")]
    [InlineData("http://192.168.1.20:11434/v1")]
    [InlineData("http://169.254.169.254/latest")]
    [InlineData("http://localhost.evil.com/v1")]
    [InlineData("http://localhost.attacker.test:11434/v1")]
    [InlineData("http://2130706433:11434/v1")]
    [InlineData("http://0x7f000001:11434/v1")]
    [InlineData("http://017700000001:11434/v1")]
    [InlineData("http://127.1:11434/v1")]
    [InlineData("https://[2001:db8::1]/v1")]
    [InlineData("http://[::ffff:192.168.1.1]:11434/v1")]
    [InlineData("http://[::ffff:127.0.0.1]:11434/v1")]
    [InlineData("http://[::ffff:7f00:1]:11434/v1")]
    [InlineData("http://[fe80::1]:11434/v1")]
    [InlineData("http://[::2]:11434/v1")]
    [InlineData("http://[0:0:0:0:0:0:0:1]:11434/v1")]
    [InlineData("http://[::1%25lo]:11434/v1")]
    [InlineData("http://[::1]:0/v1")]
    [InlineData("http://[::1]:99999/v1")]
    [InlineData("http://[::1]evil.com/v1")]
    [InlineData("http://user@localhost:11434/v1")]
    [InlineData("http://localhost:11434/v1?api=1")]
    [InlineData("http://localhost:11434/v1#frag")]
    [InlineData("ftp://localhost/v1")]
    [InlineData("file://localhost/etc/hosts")]
    [InlineData("not-a-url")]
    [InlineData("http://localhost:99999/v1")]
    [InlineData("http://127.0.0.1./v1")]
    [InlineData("http://localhost./v1")]
    public void ValidateLocalApiBaseUrlValue_rejects_non_loopback_or_unsafe_urls(string raw)
    {
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLocalApiBaseUrlValue(raw));

        Assert.Contains("llm.api_base_url", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateLlmConfig_applies_local_rule_only_for_local_provider()
    {
        var localOk = new LlmConfig { Provider = "local", ApiBaseUrl = "http://localhost:11434/v1/" };
        ConfigValidator.ValidateLlmConfig(localOk);
        Assert.Equal("http://localhost:11434/v1", localOk.ApiBaseUrl);

        var localRejectsRemote = new LlmConfig
        {
            Provider = "local",
            ApiBaseUrl = "https://api.openai.com/v1",
        };
        Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(localRejectsRemote));

        var localRejectsPrivate = new LlmConfig
        {
            Provider = "local",
            ApiBaseUrl = "http://192.168.1.5:11434/v1",
        };
        Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(localRejectsPrivate));

        var remoteStillAllowsHttps = new LlmConfig
        {
            Provider = "openai",
            ApiBaseUrl = "https://gateway.example.com/v1",
        };
        ConfigValidator.ValidateLlmConfig(remoteStillAllowsHttps);
        Assert.Equal("https://gateway.example.com/v1", remoteStillAllowsHttps.ApiBaseUrl);

        var remoteStillRejectsPrivateHttp = new LlmConfig
        {
            Provider = "openai",
            ApiBaseUrl = "http://192.168.1.5:11434/v1",
        };
        Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(remoteStillRejectsPrivateHttp));
    }

    [Fact]
    public async Task Patch_local_provider_rejects_non_loopback_saved_base_url_atomically()
    {
        using var temp = new TempDirectory();
        const string original =
            "[llm]\nprovider = \"openai\"\nmodel = \"gpt-5.4-mini\"\napi_base_url = \"https://gateway.example.com/v1\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Provider = "local", Model = "llama3.2:latest" },
                Tts = new TtsConfigPatch { Speed = 1.3 },
            }));

        Assert.Contains("llm.api_base_url", ex.Message, StringComparison.Ordinal);
        Assert.Equal("openai", cfg.Llm.Provider);
        Assert.Equal("https://gateway.example.com/v1", cfg.Llm.ApiBaseUrl);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));

        ConfigPatchResult ok = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "local",
                Model = "llama3.2:latest",
                ApiBaseUrl = "http://localhost:11434/v1/",
            },
        });
        Assert.Empty(ok.RestartRequired);
        Assert.Equal("local", cfg.Llm.Provider);
        Assert.Equal("http://localhost:11434/v1", cfg.Llm.ApiBaseUrl);
    }

    [Fact]
    public void Local_profile_exposes_endpoints_and_secret_key()
    {
        LlmProviderProfile profile = LlmProviderCatalog.ProfileFor("local");
        Assert.Equal(LlmProviderId.Local, profile.Id);
        Assert.Equal(LlmProviderKind.Local, profile.Kind);
        Assert.Equal("Local LLM (Ollama / LM Studio)", profile.DisplayName);
        Assert.Equal("", profile.BinaryName);
        Assert.Equal("", profile.DefaultModel);
        Assert.Empty(profile.Models);
        Assert.False(profile.RequiresApiKey);
        Assert.Equal("http://localhost:11434/v1", profile.BaseEndpoint);
        Assert.Equal("http://localhost:1234/v1", LlmProviderCatalog.LocalStudioBaseEndpoint);
        Assert.Equal("backseat/llm/local", SecretKeys.ForLlmProvider("local"));
        Assert.Equal("backseat/llm/local", SecretKeys.LocalApiKey);
        Assert.Equal("backseat/llm/local", SecretKeys.ForLlmProvider("  LOCAL  "));
    }

    private static string[] ModelSummary(string provider)
        => [.. LlmProviderCatalog.ModelsFor(provider).Select(static m => $"{m.Value}={m.Label}")];
}
