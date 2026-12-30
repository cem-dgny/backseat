using System.Runtime.InteropServices;
using Backseat.Core.Cli;
using Backseat.Core.Diagnostics;
using Backseat.Core.Security;
using Xunit;

namespace Backseat.Core.Tests.Diagnostics;

public sealed class SanitizedDebugInfoBuilderTests
{
    private const char EmDash = (char)0x2014;

    [Fact]
    public void Build_includes_expected_safe_fields_with_dynamic_version()
    {
        var input = new SanitizedDebugInfoInput
        {
            InstallMode = "Installer",
            GameName = "Path of Exile 2",
            ProfileKey = "poe2",
            ProviderId = "agy",
            Model = "gemini-4-neon-low",
            SttEngine = "Whisper",
            SttModel = "large-v3-turbo",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "af_heart",
            Theme = "Carbon & Cobalt",
            AutoCompact = true,
        };

        string text = SanitizedDebugInfoBuilder.Build(input);

        Assert.Contains("Backseat Debug Info", text, StringComparison.Ordinal);
        Assert.Contains($"Version: {CliParser.ResolveVersion()}", text, StringComparison.Ordinal);
        Assert.Contains("Install mode: Installer", text, StringComparison.Ordinal);
        Assert.Contains("OS: ", text, StringComparison.Ordinal);
        Assert.Contains(RuntimeInformation.OSArchitecture.ToString(), text, StringComparison.Ordinal);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Assert.Contains("Windows", text, StringComparison.Ordinal);
        }

        Assert.Contains(RuntimeInformation.FrameworkDescription, text, StringComparison.Ordinal);
        Assert.Contains("Game: Path of Exile 2 (poe2)", text, StringComparison.Ordinal);
        Assert.Contains("AI provider: agy", text, StringComparison.Ordinal);
        Assert.Contains("Model: gemini-4-neon-low", text, StringComparison.Ordinal);
        Assert.Contains("STT engine: Whisper", text, StringComparison.Ordinal);
        Assert.Contains("STT model: large-v3-turbo", text, StringComparison.Ordinal);
        Assert.Contains("TTS engine: Kokoro-82M", text, StringComparison.Ordinal);
        Assert.Contains("TTS voice: af_heart", text, StringComparison.Ordinal);
        Assert.Contains("Theme: Carbon & Cobalt", text, StringComparison.Ordinal);
        Assert.Contains("Auto-compact: On", text, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, text);
    }

    [Fact]
    public void Build_resolves_known_theme_keys_and_optional_fields()
    {
        var input = new SanitizedDebugInfoInput
        {
            GameName = "Path of Exile 2",
            ProviderId = "gemini",
            Model = "gemini-2.5-flash",
            Theme = "obsidian_azure",
            AutoCompact = false,
        };

        string text = SanitizedDebugInfoBuilder.Build(input);

        Assert.DoesNotContain("Install mode:", text, StringComparison.Ordinal);
        Assert.Contains("Theme: Obsidian Azure", text, StringComparison.Ordinal);
        Assert.Contains("Auto-compact: Off", text, StringComparison.Ordinal);
        Assert.Contains("STT engine: Whisper", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_reports_local_provider_as_loopback_without_urls_or_credentials()
    {
        string text = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            ProviderId = "local",
            Model = "llama3.2",
            GameName = "General Gaming",
            ProfileKey = "general",
            SttEngine = "Whisper",
            SttModel = "large-v3-turbo",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "af_heart",
            Theme = "Carbon & Cobalt",
        });

        Assert.Contains("AI provider: local (loopback)", text, StringComparison.Ordinal);
        Assert.Contains("Model: llama3.2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("localhost", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);

        string hostileUrl = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            ProviderId = "local",
            Model = "http://apiuser:apipass@localhost:11434/v1",
            GameName = "General Gaming",
            ProfileKey = "general",
        });

        Assert.Contains("AI provider: local (loopback)", hostileUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", hostileUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("localhost", hostileUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("apiuser", hostileUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("apipass", hostileUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("11434", hostileUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_redacts_hostile_paths_keys_tokens_urls_identity_and_em_dashes()
    {
        string personalName = "do" + "gan";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("runtime-secret-abc123");
        var input = new SanitizedDebugInfoInput
        {
            InstallMode = $"Portable C:\\Users\\{personalName}\\Backseat",
            GameName = $"C:\\Users\\{personalName}\\Documents\\Path of Exile 2",
            ProfileKey = $"/home/{personalName}/profiles/poe2",
            ProviderId = "openai",
            Model = "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789",
            SttEngine = "Whisper",
            SttModel = "AIzaSyD-1234567890abcdefghijklmnopQRST",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "Bearer abcdef1234567890",
            Theme = $"Path of Exile 2 {EmDash} Hardcore",
            AutoCompact = false,
            OsVersion = $"/Users/{personalName}/macOS",
            DotNetRuntime = $"file:///C:/Users/{personalName}/runtime",
        };

        string text = SanitizedDebugInfoBuilder.Build(input, redactor);

        Assert.DoesNotContain(personalName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-proj", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AIza", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bearer ", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abcdef1234567890", text, StringComparison.Ordinal);
        Assert.DoesNotContain("file://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(EmDash, text);
        Assert.Contains("Path of Exile 2 - Hardcore", text, StringComparison.Ordinal);
        Assert.Contains("Auto-compact: Off", text, StringComparison.Ordinal);

        string secretText = SanitizedDebugInfoBuilder.Build(
            new SanitizedDebugInfoInput
            {
                GameName = "runtime-secret-abc123",
                ProfileKey = "poe2",
            },
            redactor);
        Assert.DoesNotContain("runtime-secret-abc123", secretText, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_never_leaks_current_user_or_machine_name()
    {
        string userName = Environment.UserName;
        string machineName = Environment.MachineName;
        string text = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            GameName = $"Profile for {userName} on {machineName}",
            ProfileKey = $"{userName}-{machineName}",
            ProviderId = "agy",
            Model = "gemini-4-neon-low",
        });

        if (userName.Length >= 3)
        {
            Assert.DoesNotContain(userName, text, StringComparison.OrdinalIgnoreCase);
        }

        if (machineName.Length >= 3)
        {
            Assert.DoesNotContain(machineName, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ScrubIdentityText_redacts_long_tokens_everywhere_and_short_tokens_on_boundaries()
    {
        Assert.Equal(
            "[REDACTED]_[REDACTED]",
            SanitizedDebugInfoBuilder.ScrubIdentityText("alice_DESKTOP-12345", "alice", "DESKTOP-12345"));
        Assert.Equal(
            "[REDACTED]_[REDACTED]",
            SanitizedDebugInfoBuilder.ScrubIdentityText("ALICE_desktop-12345", "alice", "DESKTOP-12345"));
        Assert.Equal(
            "x[REDACTED]y",
            SanitizedDebugInfoBuilder.ScrubIdentityText("xalicey", "alice", "DESKTOP-12345"));
        Assert.Equal(
            "[REDACTED]_profile",
            SanitizedDebugInfoBuilder.ScrubIdentityText("DESKTOP-12345_profile", "alice", "DESKTOP-12345"));

        Assert.Equal(
            "[REDACTED] apple plan [REDACTED] pcs al also",
            SanitizedDebugInfoBuilder.ScrubIdentityText("an apple plan pc pcs al also", "an", "pc"));
        Assert.Equal(
            "[REDACTED] [REDACTED]",
            SanitizedDebugInfoBuilder.ScrubIdentityText("device-123 device", "device", "device-123"));
    }

    [Fact]
    public void Build_redacts_whole_paths_and_urls_even_when_they_contain_spaces()
    {
        var cases = new (string Hostile, string[] Forbidden)[]
        {
            (
                "file:///C:/Users/John Doe/Documents/secret.txt",
                ["John", "Doe", "Documents", "secret.txt"]),
            (
                @"C:\Users\John Doe\AppData\Local\secret.toml",
                ["John", "Doe", "AppData", "secret.toml"]),
            (
                @"\\fileserver\private share\secret.txt",
                ["fileserver", "private", "share", "secret.txt"]),
            (
                "/Users/John Doe/notes/secret.md",
                ["John", "Doe", "notes", "secret.md"]),
            (
                "/home/john doe/secret",
                ["john", "doe", "secret"]),
            (
                "https://user:pass@example.com/api?token=secret123&x=1",
                ["user", "pass", "secret123", "example.com"]),
            (
                "https://host/path?token=abc def",
                ["host", "path", "token", "abc", "def"]),
        };

        foreach ((string hostile, string[] forbidden) in cases)
        {
            string textField = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
            {
                InstallMode = hostile,
                GameName = "General Gaming",
                ProfileKey = "general",
                ProviderId = "agy",
                Model = "gemini-4-neon-low",
                SttEngine = "Whisper",
                SttModel = "large-v3-turbo",
                TtsEngine = "Kokoro-82M",
                TtsVoice = "af_heart",
                Theme = "Carbon & Cobalt",
            });
            string nameField = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
            {
                GameName = hostile,
                ProfileKey = "general",
                ProviderId = "agy",
                Model = hostile,
                SttEngine = "Whisper",
                SttModel = hostile,
                TtsEngine = "Kokoro-82M",
                TtsVoice = hostile,
                Theme = "Carbon & Cobalt",
            });

            AssertSanitized(textField, hostile, forbidden);
            AssertSanitized(nameField, hostile, forbidden);
        }
    }

    [Fact]
    public void Build_redacts_paths_and_urls_fail_closed_through_line_end()
    {
        string text = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            GameName = @"(C:\Users\John Doe\secret.txt)",
            ProfileKey = "poe2",
            ProviderId = "agy",
            Model = "gemini-4-neon-low",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "[https://user:pass@example.com/api?token=secret123]",
            Theme = "Carbon & Cobalt",
        });

        Assert.Contains("([REDACTED_PATH]", text, StringComparison.Ordinal);
        Assert.Contains("[[REDACTED]", text, StringComparison.Ordinal);
        AssertSanitized(
            text,
            "fail closed delimiters",
            ["John", "Doe", "secret.txt", "user", "pass", "secret123", "example.com"]);
    }

    [Fact]
    public void Build_redacts_paths_and_urls_with_embedded_delimiters_without_leaks()
    {
        string text = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            InstallMode = @"C:\Program Files (x86)\Backseat\secret.txt",
            GameName = @"C:\Users\John O'Brien\Documents\secret.txt",
            ProfileKey = "poe2",
            ProviderId = "agy",
            Model = "gemini-4-neon-low",
            SttEngine = "Whisper",
            SttModel = "large-v3-turbo",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "https://host/a)b?token=secret",
            Theme = "Carbon & Cobalt",
        });

        string[] lines = text.Split('\n');
        string installLine = Assert.Single(
            lines,
            line => line.StartsWith("Install mode:", StringComparison.Ordinal));
        Assert.Equal("Install mode: [REDACTED_PATH]", installLine);
        Assert.DoesNotContain("x86", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret.txt", text, StringComparison.OrdinalIgnoreCase);

        string gameLine = Assert.Single(
            lines,
            line => line.StartsWith("Game:", StringComparison.Ordinal));
        Assert.Equal("Game: [REDACTED_PATH] (poe2)", gameLine);
        AssertSanitized(
            text,
            @"C:\Users\John O'Brien\Documents\secret.txt",
            ["John", "Brien", "Documents", "secret.txt"]);

        string ttsLine = Assert.Single(
            lines,
            line => line.StartsWith("TTS voice:", StringComparison.Ordinal));
        Assert.Equal("TTS voice: [REDACTED]", ttsLine);
        AssertSanitized(
            text,
            "https://host/a)b?token=secret",
            ["host", "token", "secret"]);
    }

    [Fact]
    public void Build_keeps_normal_safe_lines_intact()
    {
        string text = SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            OsVersion = "Windows 10.0.26100",
            Architecture = "X64",
            GameName = "Path of Exile 2",
            ProfileKey = "poe2",
            ProviderId = "local",
            Model = "llama3.2",
            SttEngine = "Whisper",
            SttModel = "large-v3-turbo",
            TtsEngine = "Kokoro-82M",
            TtsVoice = "af_heart",
            Theme = "Carbon & Cobalt",
            AutoCompact = true,
        });

        Assert.Contains("OS: Windows 10.0.26100 (X64)", text, StringComparison.Ordinal);
        Assert.Contains("AI provider: local (loopback)", text, StringComparison.Ordinal);
        Assert.Contains("Game: Path of Exile 2 (poe2)", text, StringComparison.Ordinal);
        Assert.Contains("Model: llama3.2", text, StringComparison.Ordinal);
        Assert.Contains("STT model: large-v3-turbo", text, StringComparison.Ordinal);
        Assert.Contains("TTS voice: af_heart", text, StringComparison.Ordinal);
        Assert.Contains("Theme: Carbon & Cobalt", text, StringComparison.Ordinal);
        Assert.Contains("Auto-compact: On", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[REDACTED", text, StringComparison.Ordinal);
    }

    private static void AssertSanitized(string text, string hostile, string[] forbidden)
    {
        foreach (string fragment in forbidden)
        {
            Assert.False(
                text.Contains(fragment, StringComparison.OrdinalIgnoreCase),
                $"Hostile value '{hostile}' leaked fragment '{fragment}' into:\n{text}");
        }
    }

    [Fact]
    public void Build_with_default_input_is_safe_and_dynamic()
    {
        string text = SanitizedDebugInfoBuilder.Build();

        Assert.Contains("Backseat Debug Info", text, StringComparison.Ordinal);
        Assert.Contains($"Version: {CliParser.ResolveVersion()}", text, StringComparison.Ordinal);
        Assert.Contains(RuntimeInformation.FrameworkDescription, text, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, text);
    }

    [Fact]
    public void Feedback_links_defaults_keep_optional_destinations_hidden()
    {
        Assert.Equal(
            "https://github.com/cem-dgny/backseat/issues/new/choose",
            FeedbackLinks.GitHubNewIssueUrl);
        Assert.Null(FeedbackLinks.WebFormUrl);
        Assert.Null(FeedbackLinks.DiscordInviteUrl);

        FeedbackLinkOptions options = FeedbackLinkOptions.Default;
        Assert.Equal(FeedbackLinks.GitHubNewIssueUrl, options.GitHubNewIssueUrl);
        Assert.Null(options.WebFormUrl);
        Assert.Null(options.DiscordInviteUrl);
    }

    [Theory]
    [InlineData("https://github.com/cem-dgny/backseat/issues/new/choose")]
    [InlineData("https://tally.so/r/abc123")]
    [InlineData("https://discord.gg/backseat")]
    [InlineData("https://example.com/form?source=backseat")]
    [InlineData("HTTPS://Example.com/path")]
    public void TryParseExternalHttpsUri_accepts_valid_external_https_links(string raw)
    {
        Assert.True(FeedbackLinks.TryParseExternalHttpsUri(raw, out Uri? uri));
        Assert.NotNull(uri);
        Assert.True(uri!.IsAbsoluteUri);
        Assert.Equal(Uri.UriSchemeHttps, uri.Scheme.ToLowerInvariant());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/form")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/form")]
    [InlineData("not a uri")]
    [InlineData("https://local host/form")]
    [InlineData(" https://example.com/form")]
    [InlineData("https://example.com/form ")]
    [InlineData("https://localhost/form")]
    [InlineData("https://LOCALHOST/form")]
    [InlineData("https://127.0.0.1/form")]
    [InlineData("https://127.0.0.2/form")]
    [InlineData("https://[::1]/form")]
    [InlineData(@"\\server\share\form")]
    [InlineData("//server/share/form")]
    [InlineData("https://user:pass@example.com/form")]
    [InlineData("https://example.com./form")]
    public void TryParseExternalHttpsUri_rejects_unsafe_or_invalid_links(string? raw)
    {
        Assert.False(FeedbackLinks.TryParseExternalHttpsUri(raw, out Uri? uri));
        Assert.Null(uri);
    }
}
