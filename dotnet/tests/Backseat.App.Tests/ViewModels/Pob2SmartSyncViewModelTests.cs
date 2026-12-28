using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Backseat.App.Controls.Character;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Storage;
using Xunit;

namespace Backseat.App.Tests.ViewModels;

public sealed class Pob2SmartSyncViewModelTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DetectLatestBuildCommand_imports_and_watches_newest_local_xml()
    {
        using var temp = new TempDirectory();
        string profiles = CreateSubdir(temp, "profiles");
        string buildsDir = CreateSubdir(temp, "Builds");
        string xmlPath = Path.Combine(buildsDir, "deadeye_endgame.xml");
        File.WriteAllText(xmlPath, MakeBuildXml(92, "Deadeye"));

        var clock = new FixedClock(BaseTime);
        var watched = new List<(string Profile, string? Path)>();
        using var innerService = new Pob2BuildService(profiles, new AtomicFileStore(), null, clock);
        var trackingService = new TrackingPob2BuildService(innerService, watched);
        var discovery = new FakeBuildDiscovery
        {
            ExistingBuildsDirectory = buildsDir,
            LatestBuild = new Pob2DiscoveredBuild(xmlPath, "deadeye_endgame", BaseTime),
        };

        var vm = new Pob2BuildViewModel(trackingService, "poe2", clock: clock, buildDiscovery: discovery);

        Assert.Equal(buildsDir, vm.ResolveInitialBuildsDirectory());
        Assert.True(vm.DetectLatestBuildCommand.CanExecute(null));

        await vm.DetectLatestBuildCommand.ExecuteAsync();

        Assert.True(vm.HasSummary);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.StatusText);
        Assert.Equal("Lv 92 Deadeye", vm.BuildLine);
        Assert.Equal("deadeye_endgame.xml \u00B7 just now", vm.SourceLine);
        Assert.True(vm.HasSourcePath);
        Assert.Single(watched);
        Assert.Equal(("poe2", xmlPath), watched[0]);
    }

    [Fact]
    public async Task DetectLatestBuildCommand_skips_applying_result_when_profile_changes_mid_flight()
    {
        using var temp = new TempDirectory();
        string profiles = CreateSubdir(temp, "profiles");
        string buildsDir = CreateSubdir(temp, "Builds");
        string xmlPath = Path.Combine(buildsDir, "deadeye_midflight.xml");
        File.WriteAllText(xmlPath, MakeBuildXml(88, "Deadeye"));

        var clock = new FixedClock(BaseTime);
        var watched = new List<(string Profile, string? Path)>();
        var importStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseImport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var innerService = new Pob2BuildService(profiles, new AtomicFileStore(), null, clock);
        var trackingService = new TrackingPob2BuildService(
            innerService,
            watched,
            onImportXmlAsync: async () =>
            {
                importStarted.TrySetResult();
                await releaseImport.Task.ConfigureAwait(false);
            });
        var discovery = new FakeBuildDiscovery
        {
            ExistingBuildsDirectory = buildsDir,
            LatestBuild = new Pob2DiscoveredBuild(xmlPath, "deadeye_midflight", BaseTime),
        };

        var vm = new Pob2BuildViewModel(trackingService, "poe2", clock: clock, buildDiscovery: discovery);
        Task detectTask = vm.DetectLatestBuildCommand.ExecuteAsync();

        await importStarted.Task;
        vm.SetProfile("poe2-alt");
        releaseImport.TrySetResult();
        await detectTask;

        Assert.Equal("poe2-alt", vm.ProfileKey);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasError);
        Assert.Empty(watched);
        Assert.False(vm.IsSyncing);
    }

    [Fact]
    public async Task DetectLatestBuildCommand_shows_friendly_status_when_no_folder_or_builds_exist()
    {
        using var temp = new TempDirectory();
        string profiles = CreateSubdir(temp, "profiles");
        using var service = new Pob2BuildService(profiles, new AtomicFileStore(), null, new FixedClock(BaseTime));

        // Case 1: No local Builds folder at all.
        var emptyDiscovery = new FakeBuildDiscovery
        {
            ExistingBuildsDirectory = null,
            LatestBuild = null,
        };
        var vm = new Pob2BuildViewModel(service, "poe2", clock: new FixedClock(BaseTime), buildDiscovery: emptyDiscovery);

        await vm.DetectLatestBuildCommand.ExecuteAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasError);
        Assert.Equal("No local Path of Building 2 builds folder found yet.", vm.StatusText);
        Assert.Null(vm.ResolveInitialBuildsDirectory());

        // Case 2: Builds folder exists, but no XML files inside yet.
        string emptyDir = CreateSubdir(temp, "EmptyBuilds");
        emptyDiscovery.ExistingBuildsDirectory = emptyDir;

        await vm.DetectLatestBuildCommand.ExecuteAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasError);
        Assert.Equal("No Path of Building 2 build files found in your local Builds folder yet.", vm.StatusText);
        Assert.Equal(emptyDir, vm.ResolveInitialBuildsDirectory());
    }

    [Fact]
    public async Task SubmitShareCodeCommand_imports_pobb_in_link_and_rejects_non_pobb_in_urls()
    {
        using var temp = new TempDirectory();
        string profiles = CreateSubdir(temp, "profiles");
        string shareCode = MakeShareCode(MakeBuildXml(95, "Invoker"));
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(shareCode, Encoding.UTF8, "text/plain"),
        });
        using var fetcher = new Pob2LinkFetcher(handler);
        var clock = new FixedClock(BaseTime);
        using var service = new Pob2BuildService(profiles, new AtomicFileStore(), null, clock, fetcher);
        var vm = new Pob2BuildViewModel(service, "poe2", clock: clock, buildDiscovery: new FakeBuildDiscovery());

        // Happy path: paste https://pobb.in/<slug>
        vm.TogglePasteCodeCommand.Execute(null);
        Assert.True(vm.IsPasteCodeOpen);
        vm.ShareCodeText = "https://pobb.in/Invoker95";

        await vm.SubmitShareCodeCommand.ExecuteAsync();

        Assert.False(vm.IsPasteCodeOpen);
        Assert.Equal(string.Empty, vm.ShareCodeText);
        Assert.False(vm.HasError);
        Assert.True(vm.HasSummary);
        Assert.Equal("Lv 95 Invoker", vm.BuildLine);
        Assert.Equal("pobb.in/Invoker95 \u00B7 just now", vm.SourceLine);
        Assert.Single(handler.Requests);
        Assert.Equal("https://pobb.in/Invoker95/raw", handler.Requests[0].RequestUri!.AbsoluteUri);

        // Rejected non-pobb.in URL: keeps drawer open, preserves previous summary, makes zero HTTP requests.
        vm.TogglePasteCodeCommand.Execute(null);
        vm.ShareCodeText = "https://evil.example/build";

        await vm.SubmitShareCodeCommand.ExecuteAsync();

        Assert.True(vm.IsPasteCodeOpen);
        Assert.True(vm.HasError);
        Assert.Contains("https://pobb.in/<id>", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal("Lv 95 Invoker", vm.BuildLine);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Pob2BuildCardControl_renders_detect_button_and_status_message_cleanly()
    {
        using var temp = new TempDirectory();
        string profiles = CreateSubdir(temp, "profiles");
        using var service = new Pob2BuildService(profiles, new AtomicFileStore(), null, new FixedClock(BaseTime));
        var vm = new Pob2BuildViewModel(
            service,
            "poe2",
            clock: new FixedClock(BaseTime),
            buildDiscovery: new FakeBuildDiscovery());

        await vm.DetectLatestBuildCommand.ExecuteAsync();
        Assert.Equal("No local Path of Building 2 builds folder found yet.", vm.StatusText);

        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var host = new Grid();
                var card = new Pob2BuildCardControl
                {
                    DataContext = vm,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                host.Children.Add(card);
                try
                {
                    foreach ((int width, int height) in new[] { (1280, 800), (503, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(host, width, height);
                        Assert.True(png.Length > 8);
                    }
                }
                finally
                {
                    card.DataContext = null;
                }
            });
        });
    }

    private static string CreateSubdir(TempDirectory temp, string name)
    {
        string path = temp.Combine(name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string MakeBuildXml(int level, string ascendancy) => $$"""
<PathOfBuilding2>
  <Build level="{{level}}" className="Ranger" ascendClassName="{{ascendancy}}" mainSocketGroup="1" targetVersion="0_2">
    <PlayerStat stat="Life" value="2100"/>
    <PlayerStat stat="FireResist" value="75"/>
    <PlayerStat stat="ColdResist" value="75"/>
    <PlayerStat stat="LightningResist" value="75"/>
    <PlayerStat stat="ChaosResist" value="40"/>
    <PlayerStat stat="CombinedDPS" value="180000"/>
  </Build>
</PathOfBuilding2>
""";

    private static string MakeShareCode(string xml)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(xml);
            zlib.Write(bytes, 0, bytes.Length);
        }

        return Convert.ToBase64String(output.ToArray())
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private sealed class FakeBuildDiscovery : IPob2BuildDiscovery
    {
        public string? ExistingBuildsDirectory { get; set; }

        public Pob2DiscoveredBuild? LatestBuild { get; set; }

        public IReadOnlyList<string> GetCandidateBuildsDirectories() =>
            string.IsNullOrWhiteSpace(ExistingBuildsDirectory) ? [] : [ExistingBuildsDirectory];

        public string? FindExistingBuildsDirectory() => ExistingBuildsDirectory;

        public Pob2DiscoveredBuild? FindLatestBuildXml() => LatestBuild;

        public IReadOnlyList<Pob2DiscoveredBuild> ListRecentBuildXmls(int maxCount = 10) =>
            LatestBuild is null || maxCount <= 0 ? [] : [LatestBuild];
    }

    private sealed class TrackingPob2BuildService : IPob2BuildService
    {
        private readonly IPob2BuildService _inner;
        private readonly List<(string Profile, string? Path)> _watched;
        private readonly Func<Task>? _onImportXmlAsync;

        public TrackingPob2BuildService(
            IPob2BuildService inner,
            List<(string Profile, string? Path)> watched,
            Func<Task>? onImportXmlAsync = null)
        {
            _inner = inner;
            _watched = watched;
            _onImportXmlAsync = onImportXmlAsync;
        }

        public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged
        {
            add => _inner.SnapshotChanged += value;
            remove => _inner.SnapshotChanged -= value;
        }

        public Pob2BuildSnapshot? GetSnapshot(string profileKey) => _inner.GetSnapshot(profileKey);

        public Pob2BuildSummary? GetSummary(string profileKey) => _inner.GetSummary(profileKey);

        public async Task<Pob2SyncResult> ImportXmlFileAsync(string profileKey, string filePath, CancellationToken ct = default)
        {
            if (_onImportXmlAsync is not null)
            {
                await _onImportXmlAsync().ConfigureAwait(false);
            }

            return await _inner.ImportXmlFileAsync(profileKey, filePath, ct).ConfigureAwait(false);
        }

        public Task<Pob2SyncResult> ImportShareCodeAsync(string profileKey, string shareCode, CancellationToken ct = default) =>
            _inner.ImportShareCodeAsync(profileKey, shareCode, ct);

        public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(string profileKey, CancellationToken ct = default) =>
            _inner.SyncFromConfiguredPathAsync(profileKey, ct);

        public Task ClearAsync(string profileKey, CancellationToken ct = default) =>
            _inner.ClearAsync(profileKey, ct);

        public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null) =>
            _inner.RenderPromptBlock(profileKey, nowUtc);

        public void WatchConfiguredPath(string profileKey, string? filePath)
        {
            _watched.Add((profileKey, filePath));
            _inner.WatchConfiguredPath(profileKey, filePath);
        }

        public void Dispose() => _inner.Dispose();
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public double MonotonicSeconds => 0;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public DateTimeOffset UtcNow { get; }
    }
}
