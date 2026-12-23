using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class GuidePathTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("guide-1")]
    [InlineData("a123456789012345678901234567890123456789012345678901234567890123")]
    public void Valid_guide_ids_are_accepted(string guideId)
    {
        Assert.True(GuidePath.IsValidGuideId(guideId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad.id")]
    [InlineData("Bad-ID")]
    [InlineData("_leading")]
    [InlineData("-leading")]
    [InlineData(".hidden")]
    [InlineData("trail ")]
    [InlineData("line\n")]
    [InlineData("a12345678901234567890123456789012345678901234567890123456789012345")]
    public void Invalid_guide_ids_are_rejected(string guideId)
    {
        Assert.False(GuidePath.IsValidGuideId(guideId));
        Assert.Throws<GuideValidationException>(() => GuidePath.EnsureValidGuideId(guideId));
    }

    [Theory]
    [InlineData("My New Build", "my-new-build")]
    [InlineData("Path of Exile 2 Guide", "path-of-exile-2-guide")]
    [InlineData("A & B", "a-b")]
    [InlineData("\u00dcber Caf\u00e9", "uber-cafe")]
    [InlineData("---", "guide")]
    [InlineData("", "guide")]
    public void Slugify_matches_python_rules(string name, string expected)
    {
        Assert.Equal(expected, GuidePath.Slugify(name));
    }

    [Fact]
    public void Slugify_truncates_to_64_characters_and_trims_trailing_separators()
    {
        string slug = GuidePath.Slugify(new string('a', 70));
        Assert.Equal(64, slug.Length);
        Assert.Equal(new string('a', 64), slug);

        string withDash = GuidePath.Slugify(new string('a', 62) + " b");
        Assert.True(withDash.Length <= 64);
        Assert.True(GuidePath.IsValidGuideId(withDash));
    }

    [Fact]
    public void Prompt_path_confinement_rejects_escape_and_root()
    {
        using var temp = new TempDirectory();

        Assert.Null(GuidePath.PromptPath(temp.Root, ""));
        Assert.Null(GuidePath.PromptPath(temp.Root, "   "));

        string inside = GuidePath.PromptPath(temp.Root, "profiles/poe2.md")!;
        Assert.Equal(Path.Combine(temp.Root, "profiles", "poe2.md"), inside);

        Assert.Throws<GuideValidationException>(() =>
            GuidePath.ConfinePromptPath(temp.Root, "  "));
        Assert.Throws<GuidePathException>(() =>
            GuidePath.ConfinePromptPath(temp.Root, "../outside.md"));
        Assert.Throws<GuidePathException>(() =>
            GuidePath.ConfinePromptPath(temp.Root, "."));

        string absoluteOutside = Path.Combine(Path.GetDirectoryName(temp.Root)!, "outside.md");
        Assert.Throws<GuidePathException>(() =>
            GuidePath.ConfinePromptPath(temp.Root, absoluteOutside));
    }

    [Fact]
    public void Guide_directory_and_file_resolution_stay_confined()
    {
        using var temp = new TempDirectory();

        string guideDir = GuidePath.GuideDirectory(temp.Root, "poe2");
        Assert.Equal(Path.Combine(temp.Root, "profiles", "guides", "poe2"), guideDir);
        Assert.Equal(
            Path.Combine(guideDir, "my-guide.md"),
            GuidePath.GuideFilePath(guideDir, "my-guide"));

        Assert.Throws<GuidePathException>(() => GuidePath.GuideDirectory(temp.Root, "../escape"));
        Assert.Throws<GuidePathException>(() => GuidePath.GuideDirectory(temp.Root, "a\\b"));
        Assert.Throws<GuidePathException>(() => GuidePath.GuideDirectory(temp.Root, "a:b"));
        Assert.Throws<GuideValidationException>(() => GuidePath.GuideFilePath(guideDir, "../escape"));
    }

    [Fact]
    public async Task Guide_path_confinement_resolves_windows_junctions()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        using var outside = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string guides = temp.CreateDirectory("profiles", "guides");
        string guideLink = Path.Combine(guides, "poe2");
        string promptLink = Path.Combine(profiles, "linked");
        CreateJunction(guideLink, outside.Root);
        CreateJunction(promptLink, outside.Root);
        try
        {
            Assert.Throws<GuidePathException>(() => GuidePath.GuideDirectory(temp.Root, "poe2"));
            Assert.Throws<GuidePathException>(() =>
                GuidePath.ConfinePromptPath(temp.Root, "profiles/linked/poe2.md"));

            GuideStore store = GuideTestSupport.CreateStore(temp);
            await Assert.ThrowsAsync<GuidePathException>(() => store.CreateAsync(
                "poe2",
                new GuideWritePayload
                {
                    Name = "Escape",
                    Content = "### Skill & Support Progression\n- Essence Drain",
                }));
            Assert.Empty(Directory.GetFiles(outside.Root));
        }
        finally
        {
            DeleteJunction(guideLink);
            DeleteJunction(promptLink);
        }
    }

    private static void CreateJunction(string link, string target)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(link);
        startInfo.ArgumentList.Add(target);
        using var process = Process.Start(startInfo)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"mklink /J failed with exit code {process.ExitCode}");
    }

    private static void DeleteJunction(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
