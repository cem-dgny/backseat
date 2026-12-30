using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CliProviderDetectorTests
{
    [Fact]
    public void Detect_reports_installed_binary_with_resolved_path()
    {
        using var temp = new TempDirectory();
        string exe = temp.WriteFile("claude.exe", "stub");
        var calls = new List<string>();
        var detector = new CliProviderDetector(resolveBinary: name =>
        {
            calls.Add(name);
            return name == "claude" ? exe : null;
        });

        ProviderAvailability availability = detector.Detect("claude");

        Assert.Equal("claude", availability.Provider);
        Assert.Equal("Claude Code (claude)", availability.Label);
        Assert.True(availability.Installed);
        Assert.Equal(exe, availability.ResolvedPath);
        Assert.Equal("Installed", availability.StatusText);
        Assert.Equal(new[] { "claude" }, calls);
    }

    [Fact]
    public void Detect_reports_not_found_for_missing_or_nonexistent_path()
    {
        using var temp = new TempDirectory();
        string missing = Path.Combine(temp.Root, "missing", "pi.exe");
        var detector = new CliProviderDetector(resolveBinary: _ => missing);

        ProviderAvailability availability = detector.Detect("pi");

        Assert.Equal("pi", availability.Provider);
        Assert.Equal("pi", availability.Label);
        Assert.False(availability.Installed);
        Assert.Equal("", availability.ResolvedPath);
        Assert.Equal("Not found on PATH", availability.StatusText);

        var nullDetector = new CliProviderDetector(resolveBinary: _ => null);
        ProviderAvailability missingAvailability = nullDetector.Detect("codex");
        Assert.Equal("codex", missingAvailability.Provider);
        Assert.False(missingAvailability.Installed);
        Assert.Equal("", missingAvailability.ResolvedPath);
        Assert.Equal("Not found on PATH", missingAvailability.StatusText);
    }

    [Fact]
    public void DetectAll_uses_catalog_order_and_resolver_results()
    {
        using var temp = new TempDirectory();
        string piExe = temp.WriteFile("pi.exe", "stub");
        var calls = new List<string>();
        var detector = new CliProviderDetector(resolveBinary: name =>
        {
            calls.Add(name);
            return name == "pi" ? piExe : null;
        });

        IReadOnlyList<ProviderAvailability> all = detector.DetectAll();

        Assert.Equal(
            new[] { "agy", "claude", "codex", "pi", "gemini", "openai", "openrouter", "local" },
            all.Select(static a => a.Provider));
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
            all.Select(static a => a.Label));
        Assert.Equal(
            new[] { false, false, false, true, false, false, false, false },
            all.Select(static a => a.Installed));
        Assert.Equal(new[] { "", "", "", piExe, "", "", "", "" }, all.Select(static a => a.ResolvedPath));
        Assert.Equal(new[] { "agy", "claude", "codex", "pi", "", "", "", "" }, calls);
    }

    [Fact]
    public void Detect_uses_environment_fallback_without_spawning_process()
    {
        using var temp = new TempDirectory();
        string piExe = temp.WriteFile("local/pi/pi.exe", "stub");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = temp.Combine("local"),
            ["APPDATA"] = temp.Combine("appdata"),
            ["USERPROFILE"] = temp.Combine("home"),
            ["HOME"] = temp.Combine("home"),
            ["PATH"] = "",
            ["PATHEXT"] = ".EXE;.CMD",
        };
        var detector = new CliProviderDetector(environment, isWindows: true);

        ProviderAvailability pi = detector.Detect("pi");
        ProviderAvailability claude = detector.Detect("claude");

        Assert.True(pi.Installed);
        Assert.Equal(piExe, pi.ResolvedPath);
        Assert.Equal("Installed", pi.StatusText);
        Assert.False(claude.Installed);
        Assert.Equal("", claude.ResolvedPath);
        Assert.Equal("Not found on PATH", claude.StatusText);
    }

    [Fact]
    public void Detect_unknown_provider_throws_ArgumentOutOfRangeException()
    {
        var detector = new CliProviderDetector(resolveBinary: _ => null);

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => detector.Detect("bogus"));

        Assert.Contains("bogus", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
