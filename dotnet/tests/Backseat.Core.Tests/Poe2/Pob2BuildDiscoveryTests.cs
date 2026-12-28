using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class Pob2BuildDiscoveryTests
{
    [Fact]
    public void Missing_folders_return_null_and_empty_list()
    {
        using var temp = new TempDirectory();
        string docs = temp.Combine("NonExistentDocs");
        string profile = temp.Combine("UserProfile");
        var discovery = CreateDiscovery(myDocuments: docs, userProfile: profile);

        Assert.Null(discovery.FindExistingBuildsDirectory());
        Assert.Null(discovery.FindLatestBuildXml());
        Assert.Empty(discovery.ListRecentBuildXmls());
        Assert.Empty(discovery.ListRecentBuildXmls(maxCount: 0));
    }

    [Fact]
    public void Multiple_folders_pick_newest_xml_across_standard_community_and_onedrive()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string oneDrive = temp.CreateDirectory("OneDriveRoot");

        string standardBuilds = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds");
        string communityBuilds = temp.CreateDirectory(@"Docs\Path of Building Community (PoE2)\Builds");
        string oneDriveBuilds = temp.CreateDirectory(@"OneDriveRoot\Documents\Path of Building (PoE2)\Builds");

        string oldBuild = WriteXmlWithUtcTime(
            Path.Combine(standardBuilds, "old_monk.xml"),
            new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));
        string midBuild = WriteXmlWithUtcTime(
            Path.Combine(communityBuilds, "mid_ranger.xml"),
            new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc));
        string newestBuild = WriteXmlWithUtcTime(
            Path.Combine(oneDriveBuilds, "Latest Deadeye.xml"),
            new DateTime(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc));

        var discovery = CreateDiscovery(myDocuments: myDocs, oneDrive: oneDrive);

        Pob2DiscoveredBuild? latest = discovery.FindLatestBuildXml();
        Assert.NotNull(latest);
        Assert.Equal(Path.GetFullPath(newestBuild), latest!.FilePath);
        Assert.Equal("Latest Deadeye", latest.DisplayName);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero), latest.LastWriteTimeUtc);

        IReadOnlyList<Pob2DiscoveredBuild> recent = discovery.ListRecentBuildXmls(maxCount: 2);
        Assert.Equal(2, recent.Count);
        Assert.Equal(Path.GetFullPath(newestBuild), recent[0].FilePath);
        Assert.Equal(Path.GetFullPath(midBuild), recent[1].FilePath);

        IReadOnlyList<Pob2DiscoveredBuild> all = discovery.ListRecentBuildXmls(maxCount: 10);
        Assert.Equal(3, all.Count);
        Assert.Equal(Path.GetFullPath(oldBuild), all[2].FilePath);
    }

    [Fact]
    public void FindExistingBuildsDirectory_prefers_folder_containing_xml_over_empty_folder()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string emptyStandard = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds");
        string populatedCommunity = temp.CreateDirectory(@"Docs\Path of Building Community (PoE2)\Builds");

        var discovery = CreateDiscovery(myDocuments: myDocs);

        // When both exist and neither has XML, return the first existing directory.
        Assert.Equal(Path.GetFullPath(emptyStandard), discovery.FindExistingBuildsDirectory());

        // Once the community folder has an XML build, prefer it.
        WriteXmlWithUtcTime(
            Path.Combine(populatedCommunity, "spark_stormweaver.xml"),
            new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));

        Assert.Equal(Path.GetFullPath(populatedCommunity), discovery.FindExistingBuildsDirectory());
    }

    [Fact]
    public void Nested_subfolders_are_discovered_within_max_depth_and_deeper_folders_are_skipped()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string buildsRoot = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds");

        string depth2Dir = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds\League\Endgame");
        string depth4Dir = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds\A\B\C\D");
        string depth5Dir = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds\A\B\C\D\E");

        string depth2File = WriteXmlWithUtcTime(
            Path.Combine(depth2Dir, "nested.xml"),
            new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc));
        string depth4File = WriteXmlWithUtcTime(
            Path.Combine(depth4Dir, "depth4.xml"),
            new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc));
        WriteXmlWithUtcTime(
            Path.Combine(depth5Dir, "too_deep.xml"),
            new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));

        var discovery = CreateDiscovery(myDocuments: myDocs, maxDepth: 4);

        IReadOnlyList<Pob2DiscoveredBuild> found = discovery.ListRecentBuildXmls(10);
        Assert.Equal(2, found.Count);
        Assert.Equal(Path.GetFullPath(depth4File), found[0].FilePath);
        Assert.Equal(Path.GetFullPath(depth2File), found[1].FilePath);
        Assert.DoesNotContain(found, build => build.DisplayName == "too_deep");
        Assert.Equal(Path.GetFullPath(buildsRoot), discovery.FindExistingBuildsDirectory());
    }

    [Fact]
    public void Non_xml_files_are_ignored_and_uppercase_xml_is_accepted()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string buildsRoot = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds");

        File.WriteAllText(Path.Combine(buildsRoot, "notes.txt"), "notes");
        File.WriteAllText(Path.Combine(buildsRoot, "snapshot.json"), "{}");
        File.WriteAllText(Path.Combine(buildsRoot, "backup.xml.bak"), "<PathOfBuilding2/>");
        File.WriteAllText(Path.Combine(buildsRoot, "README"), "readme");
        string upperXml = WriteXmlWithUtcTime(
            Path.Combine(buildsRoot, "TITAN.XML"),
            new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc));

        var discovery = CreateDiscovery(myDocuments: myDocs);

        IReadOnlyList<Pob2DiscoveredBuild> found = discovery.ListRecentBuildXmls(10);
        Pob2DiscoveredBuild single = Assert.Single(found);
        Assert.Equal(Path.GetFullPath(upperXml), single.FilePath);
        Assert.Equal("TITAN", single.DisplayName);
    }

    [Fact]
    public void Onedrive_and_documents_candidate_paths_are_deduplicated_case_insensitively()
    {
        using var temp = new TempDirectory();
        string userProfile = temp.CreateDirectory("User");
        string docs = temp.CreateDirectory(@"User\Documents");
        string oneDrive = temp.CreateDirectory(@"User\OneDrive");
        string oneDriveDocs = temp.CreateDirectory(@"User\OneDrive\Documents");
        string buildsDir = temp.CreateDirectory(@"User\OneDrive\Documents\Path of Building (PoE2)\Builds");

        string xmlPath = WriteXmlWithUtcTime(
            Path.Combine(buildsDir, "shared_build.xml"),
            new DateTime(2026, 12, 23, 14, 0, 0, DateTimeKind.Utc));

        // Point MyDocuments, OneDrive, OneDriveConsumer, and USERPROFILE\OneDrive\Documents
        // to overlapping paths with different casing and trailing separators.
        var discovery = CreateDiscovery(
            myDocuments: oneDriveDocs.ToUpperInvariant() + Path.DirectorySeparatorChar,
            userProfile: userProfile,
            oneDrive: oneDrive.ToLowerInvariant(),
            oneDriveConsumer: oneDrive.ToUpperInvariant() + Path.DirectorySeparatorChar);

        IReadOnlyList<string> candidates = discovery.GetCandidateBuildsDirectories();
        // Expect 2 unique base Documents roots (OneDrive\Documents and User\Documents) x 2 PoB2 folder variants = 4.
        Assert.Equal(4, candidates.Count);
        Assert.Equal(candidates.Count, candidates.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(
            Path.Combine(docs, "Path of Building (PoE2)", "Builds"),
            candidates,
            StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<Pob2DiscoveredBuild> recent = discovery.ListRecentBuildXmls(10);
        Pob2DiscoveredBuild single = Assert.Single(recent);
        Assert.Equal(Path.GetFullPath(xmlPath), single.FilePath, ignoreCase: true);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\server\share\sub")]
    [InlineData("//server/share")]
    [InlineData(@"\/server\share")]
    [InlineData(@"/\server\share")]
    [InlineData(@"\\?\C:\foo")]
    [InlineData(@"\\.\pipe\foo")]
    [InlineData(@"foo\bar")]
    [InlineData("C:relative")]
    public void Unsafe_and_relative_env_and_folder_paths_are_rejected(string unsafePath)
    {
        var discovery = CreateDiscovery(
            myDocuments: unsafePath,
            userProfile: unsafePath,
            oneDrive: unsafePath,
            oneDriveConsumer: unsafePath);

        Assert.Empty(discovery.GetCandidateBuildsDirectories());
        Assert.Null(discovery.FindExistingBuildsDirectory());
        Assert.Null(discovery.FindLatestBuildXml());
        Assert.Empty(discovery.ListRecentBuildXmls());
    }

    [Fact]
    public void Parent_directory_junction_is_skipped_safely()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string externalParent = temp.CreateDirectory("ExternalPob2");
        string externalBuilds = temp.CreateDirectory(@"ExternalPob2\Builds");
        WriteXmlWithUtcTime(
            Path.Combine(externalBuilds, "test.xml"),
            new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc));

        string parentJunctionPath = Path.Combine(myDocs, "Path of Building (PoE2)");
        if (!TryCreateDirectoryJunction(parentJunctionPath, externalParent, out string error))
        {
            Assert.False(OperatingSystem.IsWindows(), $"Expected mklink /J to succeed on Windows: {error}");
            return;
        }

        try
        {
            var discovery = CreateDiscovery(myDocuments: myDocs);
            Assert.Null(discovery.FindExistingBuildsDirectory());
            Assert.Null(discovery.FindLatestBuildXml());
            Assert.Empty(discovery.ListRecentBuildXmls(10));
        }
        finally
        {
            if (Directory.Exists(parentJunctionPath))
            {
                Directory.Delete(parentJunctionPath, recursive: false);
            }
        }
    }

    [Fact]
    public void Reparse_point_junction_subdirectories_are_skipped_safely()
    {
        using var temp = new TempDirectory();
        string myDocs = temp.CreateDirectory("Docs");
        string buildsRoot = temp.CreateDirectory(@"Docs\Path of Building (PoE2)\Builds");
        string externalTarget = temp.CreateDirectory("ExternalTarget");

        string localXml = WriteXmlWithUtcTime(
            Path.Combine(buildsRoot, "local.xml"),
            new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));
        WriteXmlWithUtcTime(
            Path.Combine(externalTarget, "linked_newer.xml"),
            new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));

        string junctionPath = Path.Combine(buildsRoot, "LinkedFolder");
        if (!TryCreateDirectoryJunction(junctionPath, externalTarget, out string error))
        {
            Assert.False(OperatingSystem.IsWindows(), $"Expected mklink /J to succeed on Windows: {error}");
            return;
        }

        try
        {
            var discovery = CreateDiscovery(myDocuments: myDocs);
            IReadOnlyList<Pob2DiscoveredBuild> recent = discovery.ListRecentBuildXmls(10);

            Pob2DiscoveredBuild single = Assert.Single(recent);
            Assert.Equal(Path.GetFullPath(localXml), single.FilePath);
            Assert.DoesNotContain(recent, build => build.DisplayName == "linked_newer");
        }
        finally
        {
            if (Directory.Exists(junctionPath))
            {
                Directory.Delete(junctionPath, recursive: false);
            }
        }
    }

    private static bool TryCreateDirectoryJunction(string junctionPath, string targetPath, out string error)
    {
        error = string.Empty;
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                error = "Failed to start cmd.exe process.";
                return false;
            }

            string stderr = process.StandardError.ReadToEnd();
            string stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                error = "mklink timed out.";
                return false;
            }

            if (process.ExitCode != 0 || !Directory.Exists(junctionPath))
            {
                error = $"ExitCode={process.ExitCode}; stdout={stdout.Trim()}; stderr={stderr.Trim()}";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static Pob2BuildDiscovery CreateDiscovery(
        string? myDocuments = null,
        string? userProfile = null,
        string? oneDrive = null,
        string? oneDriveConsumer = null,
        int maxDepth = Pob2BuildDiscovery.DefaultMaxDepth)
    {
        return new Pob2BuildDiscovery(
            getFolderPath: folder => folder == Environment.SpecialFolder.MyDocuments
                ? (myDocuments ?? string.Empty)
                : string.Empty,
            getEnvironmentVariable: name => name switch
            {
                "USERPROFILE" => userProfile,
                "OneDrive" => oneDrive,
                "OneDriveConsumer" => oneDriveConsumer,
                _ => null,
            },
            maxDepth: maxDepth);
    }

    private static string WriteXmlWithUtcTime(string path, DateTime lastWriteUtc)
    {
        File.WriteAllText(path, "<PathOfBuilding2><Build level=\"50\"/></PathOfBuilding2>");
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }
}
