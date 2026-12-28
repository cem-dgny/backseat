using System.Diagnostics;
using Backseat.Core.Packs;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Packs;

public sealed class SafePackPathResolverTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly Dictionary<string, string> _roots;
    private readonly string _steamOne;
    private readonly string _steamTwo;

    public SafePackPathResolverTests()
    {
        string baseDir = _temp.CreateDirectory("roots");
        _roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["%LOCALAPPDATA%"] = Directory.CreateDirectory(Path.Combine(baseDir, "localappdata")).FullName,
            ["%APPDATA%"] = Directory.CreateDirectory(Path.Combine(baseDir, "appdata")).FullName,
            ["%USERPROFILE%"] = Directory.CreateDirectory(Path.Combine(baseDir, "userprofile")).FullName,
            ["%DOCUMENTS%"] = Directory.CreateDirectory(Path.Combine(baseDir, "documents")).FullName,
            ["%SAVEDGAMES%"] = Directory.CreateDirectory(Path.Combine(baseDir, "savedgames")).FullName,
            ["%PROGRAMDATA%"] = Directory.CreateDirectory(Path.Combine(baseDir, "programdata")).FullName,
        };
        _steamOne = Directory.CreateDirectory(Path.Combine(baseDir, "steam-one")).FullName;
        _steamTwo = Directory.CreateDirectory(Path.Combine(baseDir, "steam-two")).FullName;
    }

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private SafePackPathResolver CreateResolver(Func<string, FileAttributes?>? probe = null) =>
        new(_roots, () => [_steamOne, _steamTwo], probe);

    [Fact]
    public void Resolves_each_allowlisted_root_to_its_expanded_path()
    {
        SafePackPathResolver resolver = CreateResolver();
        (string Candidate, string RootToken, string Expected)[] cases =
        [
            ("%LOCALAPPDATA%/Game/game.log", "%LOCALAPPDATA%", Path.Combine(_roots["%LOCALAPPDATA%"], "Game", "game.log")),
            ("%APPDATA%/Game/game.txt", "%APPDATA%", Path.Combine(_roots["%APPDATA%"], "Game", "game.txt")),
            ("%USERPROFILE%/Game/game.json", "%USERPROFILE%", Path.Combine(_roots["%USERPROFILE%"], "Game", "game.json")),
            ("%DOCUMENTS%/Game/game.jsonl", "%DOCUMENTS%", Path.Combine(_roots["%DOCUMENTS%"], "Game", "game.jsonl")),
            ("%SAVEDGAMES%/Game/game.csv", "%SAVEDGAMES%", Path.Combine(_roots["%SAVEDGAMES%"], "Game", "game.csv")),
            ("%PROGRAMDATA%/Game/game.log", "%PROGRAMDATA%", Path.Combine(_roots["%PROGRAMDATA%"], "Game", "game.log")),
        ];

        foreach ((string candidate, string rootToken, string expected) in cases)
        {
            PackPathResolution result = resolver.Resolve(candidate);
            Assert.True(result.IsValid, result.Error);
            Assert.Equal(rootToken, result.RootToken);
            Assert.Equal("Game/" + Path.GetFileName(expected), result.RelativePath);
            string resolved = Assert.Single(result.ResolvedPaths);
            Assert.Equal(Path.GetFullPath(expected), resolved);
        }
    }

    [Fact]
    public void Steam_root_expands_across_every_library()
    {
        SafePackPathResolver resolver = CreateResolver();
        PackPathResolution result = resolver.Resolve("{STEAM_COMMON}/Factorio/factorio-current.log");

        Assert.True(result.IsValid, result.Error);
        Assert.Equal("{STEAM_COMMON}", result.RootToken);
        Assert.Equal(2, result.ResolvedPaths.Count);
        Assert.Equal(
            Path.Combine(_steamOne, "steamapps", "common", "Factorio", "factorio-current.log"),
            result.ResolvedPaths[0]);
        Assert.Equal(
            Path.Combine(_steamTwo, "steamapps", "common", "Factorio", "factorio-current.log"),
            result.ResolvedPaths[1]);
    }

    [Fact]
    public void Token_matching_and_extensions_are_case_insensitive()
    {
        SafePackPathResolver resolver = CreateResolver();
        PackPathResolution result = resolver.Resolve("%appdata%/Game/GAME.LOG");

        Assert.True(result.IsValid, result.Error);
        string resolved = Assert.Single(result.ResolvedPaths);
        Assert.Equal(
            Path.Combine(_roots["%APPDATA%"], "Game", "GAME.LOG"),
            resolved,
            ignoreCase: true);
    }

    [Fact]
    public void Steam_override_key_is_used_when_no_provider_is_supplied()
    {
        var resolver = new SafePackPathResolver(
            new Dictionary<string, string> { ["{STEAM_COMMON}"] = _steamOne });
        PackPathResolution result = resolver.Resolve("{STEAM_COMMON}/Game/game.log");

        Assert.True(result.IsValid, result.Error);
        string resolved = Assert.Single(result.ResolvedPaths);
        Assert.Equal(
            Path.Combine(_steamOne, "steamapps", "common", "Game", "game.log"),
            resolved);
    }

    [Fact]
    public void Steam_candidate_with_no_libraries_is_valid_with_empty_resolution()
    {
        var resolver = new SafePackPathResolver(
            new Dictionary<string, string> { ["%APPDATA%"] = _roots["%APPDATA%"] });
        PackPathResolution result = resolver.Resolve("{STEAM_COMMON}/Game/game.log");

        Assert.True(result.IsValid, result.Error);
        Assert.Empty(result.ResolvedPaths);
    }

    [Fact]
    public void Partial_overrides_leave_other_roots_unconfigured()
    {
        var resolver = new SafePackPathResolver(
            new Dictionary<string, string> { ["%APPDATA%"] = _roots["%APPDATA%"] });

        PackPathResolution configured = resolver.Resolve("%APPDATA%/Game/game.log");
        Assert.True(configured.IsValid, configured.Error);

        PackPathResolution missing = resolver.Resolve("%LOCALAPPDATA%/Game/game.log");
        Assert.False(missing.IsValid);
        Assert.Contains("not configured", missing.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("game.log")]
    [InlineData("/Game/game.log")]
    [InlineData("%APPDATA%")]
    [InlineData("%APPDATA%/")]
    [InlineData("%APPDATA%/../game.log")]
    [InlineData("%APPDATA%/sub/../../game.log")]
    [InlineData("%APPDATA%/./game.log")]
    [InlineData("%APPDATA%//game.log")]
    [InlineData("%APPDATA%/sub//game.log")]
    [InlineData("%USERNAME%/game.log")]
    [InlineData("%TEMP%/game.log")]
    [InlineData("C:/game.log")]
    [InlineData("C:\\game.log")]
    [InlineData("\\\\server\\share\\game.log")]
    [InlineData("//server/share/game.log")]
    [InlineData("%APPDATA%/game*.log")]
    [InlineData("%APPDATA%/game?.log")]
    [InlineData("%APPDATA%/game.exe")]
    [InlineData("%APPDATA%/game")]
    [InlineData("%APPDATA%/game.log/")]
    [InlineData("%APPDATA%/sub/game.bat")]
    [InlineData("%APPDATA%/con.log")]
    [InlineData("%APPDATA%/NUL")]
    [InlineData("%APPDATA%/sub/aux.txt")]
    [InlineData("%APPDATA%/com1.log")]
    [InlineData("%APPDATA%/trailing./game.log")]
    [InlineData("%APPDATA%/trailing /game.log")]
    [InlineData("%APPDATA%/bad\u0001.log")]
    [InlineData("%APPDATA%/bad\\game.log")]
    [InlineData(" %APPDATA%/game.log")]
    [InlineData("%APPDATA%/game.log ")]
    [InlineData("%APPDATA%/game:stream.log")]
    public void Rejects_unsafe_or_disallowed_candidates(string candidate)
    {
        SafePackPathResolver resolver = CreateResolver();
        PackPathResolution result = resolver.Resolve(candidate);

        Assert.False(result.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Empty(result.ResolvedPaths);
    }

    [Theory]
    [InlineData(".log")]
    [InlineData(".txt")]
    [InlineData(".json")]
    [InlineData(".jsonl")]
    [InlineData(".csv")]
    public void Accepts_all_allowlisted_log_extensions(string extension)
    {
        SafePackPathResolver resolver = CreateResolver();
        PackPathResolution result = resolver.Resolve("%APPDATA%/Game/game" + extension);
        Assert.True(result.IsValid, result.Error);
        Assert.Single(result.ResolvedPaths);
    }

    [Fact]
    public void Reparse_point_along_existing_components_is_rejected_by_probe()
    {
        Func<string, FileAttributes?> probe = path =>
        {
            if (path.EndsWith("link", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("link/game.log", StringComparison.OrdinalIgnoreCase))
            {
                return FileAttributes.Directory | FileAttributes.ReparsePoint;
            }

            return null;
        };
        SafePackPathResolver resolver = CreateResolver(probe);

        PackPathResolution linked = resolver.Resolve("%APPDATA%/link/game.log");
        Assert.False(linked.IsValid);
        Assert.Contains("symlink", linked.Error, StringComparison.OrdinalIgnoreCase);

        PackPathResolution clean = resolver.Resolve("%APPDATA%/normal/game.log");
        Assert.True(clean.IsValid, clean.Error);
    }

    [Fact]
    public void Reparse_point_as_the_root_itself_is_rejected()
    {
        Func<string, FileAttributes?> probe = path =>
            string.Equals(path, _roots["%APPDATA%"], StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : null;
        SafePackPathResolver resolver = CreateResolver(probe);

        PackPathResolution result = resolver.Resolve("%APPDATA%/Game/game.log");
        Assert.False(result.IsValid);
        Assert.Contains("symlink", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Real_junction_component_is_rejected()
    {
        string target = _temp.CreateDirectory("junction-target");
        string link = Path.Combine(_roots["%APPDATA%"], "linked-folder");
        if (!TryCreateJunction(link, target))
        {
            return;
        }

        SafePackPathResolver resolver = CreateResolver();
        PackPathResolution result = resolver.Resolve("%APPDATA%/linked-folder/game.log");

        Assert.False(result.IsValid);
        Assert.Contains("symlink", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("library")]
    [InlineData("steamapps")]
    [InlineData("common")]
    public void Steam_ancestor_reparse_points_are_rejected(string component)
    {
        string blockedPath = component switch
        {
            "library" => Path.GetFullPath(_steamOne),
            "steamapps" => Path.Combine(Path.GetFullPath(_steamOne), "steamapps"),
            "common" => Path.Combine(Path.GetFullPath(_steamOne), "steamapps", "common"),
            _ => throw new ArgumentOutOfRangeException(nameof(component)),
        };
        Func<string, FileAttributes?> probe = path =>
            string.Equals(Path.GetFullPath(path), blockedPath, StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : null;
        SafePackPathResolver resolver = CreateResolver(probe);

        PackPathResolution result = resolver.Resolve("{STEAM_COMMON}/Game/game.log");

        Assert.False(result.IsValid);
        Assert.Contains("symlink", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Real_junction_at_steamapps_is_rejected()
    {
        string target = _temp.CreateDirectory("steamapps-junction-target");
        string steamAppsPath = Path.Combine(_steamOne, "steamapps");
        if (!TryCreateJunction(steamAppsPath, target))
        {
            return;
        }

        try
        {
            SafePackPathResolver resolver = CreateResolver();
            PackPathResolution result = resolver.Resolve("{STEAM_COMMON}/Game/game.log");

            Assert.False(result.IsValid);
            Assert.Contains("symlink", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteJunction(steamAppsPath);
        }
    }

    [Fact]
    public void ResolveCandidates_flattens_valid_resolutions_and_skips_invalid()
    {
        SafePackPathResolver resolver = CreateResolver();
        IReadOnlyList<string> resolved = resolver.ResolveCandidates(
        [
            "%APPDATA%/Game/a.log",
            "../escape.log",
            "{STEAM_COMMON}/Game/b.log",
            "%APPDATA%/Game/c.exe",
        ]);

        Assert.Equal(3, resolved.Count);
        Assert.Equal(Path.Combine(_roots["%APPDATA%"], "Game", "a.log"), resolved[0]);
        Assert.Equal(
            Path.Combine(_steamOne, "steamapps", "common", "Game", "b.log"),
            resolved[1]);
        Assert.Equal(
            Path.Combine(_steamTwo, "steamapps", "common", "Game", "b.log"),
            resolved[2]);
        Assert.Empty(resolver.ResolveCandidates(null));
    }

    [Fact]
    public void Constructor_rejects_unknown_tokens_and_blank_roots()
    {
        Assert.Throws<ArgumentException>(() =>
            new SafePackPathResolver(new Dictionary<string, string> { ["%TEMP%"] = _temp.Root }));
        Assert.Throws<ArgumentException>(() =>
            new SafePackPathResolver(new Dictionary<string, string> { ["%APPDATA%"] = " " }));
        Assert.Throws<ArgumentException>(() =>
            new SafePackPathResolver(new Dictionary<string, string> { [""] = _temp.Root }));
    }

    [Fact]
    public void Probe_access_failure_fails_closed()
    {
        Func<string, FileAttributes?> probe = path =>
        {
            if (path.EndsWith("locked", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("denied");
            }

            return null;
        };
        SafePackPathResolver resolver = CreateResolver(probe);

        PackPathResolution result = resolver.Resolve("%APPDATA%/locked/game.log");
        Assert.False(result.IsValid);
        Assert.Contains("verify", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            };
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.ExitCode == 0
                && Directory.Exists(linkPath)
                && (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void TryDeleteJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                var startInfo = new ProcessStartInfo("cmd.exe")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    Arguments = $"/c rmdir \"{linkPath}\"",
                };
                using Process? process = Process.Start(startInfo);
                process?.WaitForExit(5000);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // Best-effort test cleanup.
            }
        }
    }
}
