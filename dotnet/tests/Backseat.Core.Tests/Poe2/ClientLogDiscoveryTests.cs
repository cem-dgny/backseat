using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class ClientLogDiscoveryTests
{
    [Fact]
    public void Explicit_existing_file_wins_after_trim()
    {
        using var temp = new TempDirectory();
        string log = temp.WriteFile("Client.txt", "");
        Assert.Equal(log, ClientLogDiscovery.DiscoverClientLog(log));
        Assert.Equal(log, ClientLogDiscovery.DiscoverClientLog($"  {log}  "));
    }

    [Fact]
    public void Explicit_missing_returns_null_even_with_extras()
    {
        using var temp = new TempDirectory();
        string existing = temp.WriteFile("Client.txt", "");
        string missing = temp.Combine("nope", "Client.txt");
        Assert.Null(ClientLogDiscovery.DiscoverClientLog(
            missing,
            extraCandidates: [existing],
            standardCandidates: [],
            steamLibraryFolders: []));
    }

    [Fact]
    public void Extra_candidates_first_existing()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing.txt");
        string found = temp.WriteFile("found.txt", "");
        Assert.Equal(
            found,
            ClientLogDiscovery.DiscoverClientLog(
                "",
                extraCandidates: [missing, found],
                standardCandidates: [],
                steamLibraryFolders: []));
    }

    [Fact]
    public void Vdf_library_folders_are_scanned_in_order()
    {
        using var temp = new TempDirectory();
        string libOne = temp.Combine("LibraryOne");
        string libTwo = temp.Combine("LibraryTwo");
        string logTwo = Path.Combine(
            libTwo,
            "steamapps",
            "common",
            "Path of Exile 2",
            "logs",
            "Client.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(logTwo)!);
        File.WriteAllText(logTwo, "");

        string vdf = temp.Combine("libraryfolders.vdf");
        string escapedOne = libOne.Replace("\\", "\\\\", StringComparison.Ordinal);
        string escapedTwo = libTwo.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(
            vdf,
            "\"libraryfolders\"\n{\n"
            + "\t\"0\"\n\t{\n"
            + $"\t\t\"path\"\t\t\"{escapedOne}\"\n"
            + "\t}\n"
            + "\t\"1\"\n\t{\n"
            + $"\t\t\"path\"\t\t\"{escapedTwo}\"\n"
            + "\t}\n"
            + "}\n");

        Assert.Equal(
            logTwo,
            ClientLogDiscovery.DiscoverClientLog(
                "",
                standardCandidates: [],
                steamLibraryFolders: [vdf]));
    }

    [Fact]
    public void Ignores_missing_vdf_and_missing_logs()
    {
        using var temp = new TempDirectory();
        Assert.Null(ClientLogDiscovery.DiscoverClientLog(
            "",
            standardCandidates: [],
            steamLibraryFolders: [temp.Combine("absent.vdf")]));
    }

    [Fact]
    public void Vdf_unescapes_backslashes()
    {
        using var temp = new TempDirectory();
        string log = Path.Combine(
            temp.Root,
            "steamapps",
            "common",
            "Path of Exile 2",
            "logs",
            "Client.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, "");

        string vdf = temp.Combine("libraryfolders.vdf");
        string escapedLib = temp.Root.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(
            vdf,
            "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n"
            + $"\t\t\"path\"\t\"{escapedLib}\"\n"
            + "\t}\n}\n");

        Assert.Equal(
            log,
            ClientLogDiscovery.DiscoverClientLog(
                "",
                standardCandidates: [],
                steamLibraryFolders: [vdf]));
    }

    [Fact]
    public void Standard_candidates_are_searched_in_python_order()
    {
        using var temp = new TempDirectory();
        string second = temp.WriteFile("second.txt", "");
        string third = temp.WriteFile("third.txt", "");
        Assert.Equal(
            second,
            ClientLogDiscovery.DiscoverClientLog(
                "",
                standardCandidates: [temp.Combine("missing.txt"), second, third],
                steamLibraryFolders: []));
    }
}
