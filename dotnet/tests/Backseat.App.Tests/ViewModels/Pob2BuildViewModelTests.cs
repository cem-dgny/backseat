using System.Text.Json.Nodes;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.ViewModels;

public sealed class Pob2BuildViewModelTests
{
    [Fact]
    public async Task ImportXml_discards_stale_result_and_conflicts_after_profile_switch()
    {
        var service = new ControlledPob2Service();
        service.Summaries["general"] = Summary("general", "general.xml", level: 30);
        var pending = new TaskCompletionSource<Pob2SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PendingImport = pending;
        var vm = new Pob2BuildViewModel(
            service,
            "poe2",
            pickXmlFile: () => @"C:\Builds\poe2.xml",
            clock: new FixedClock());

        Task import = vm.ImportXmlCommand.ExecuteAsync();
        Assert.True(vm.IsSyncing);
        vm.SetProfile("general");
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);

        pending.SetResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = Snapshot("poe2", "poe2.xml", level: 88),
            Reconciliation = new Pob2SnapshotSyncResult
            {
                Conflicts = [SkillConflict()],
                Summary = "PoB2 snapshot checked: preserved 1 Confirmed conflict(s)",
            },
        });
        await import;

        Assert.False(vm.IsSyncing);
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);
        Assert.Equal(30, vm.Summary.Level);
        Assert.False(vm.HasConflicts);
        Assert.Empty(vm.Conflicts);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
    }

    [Fact]
    public async Task SyncNow_discards_stale_result_and_errors_after_profile_switch()
    {
        var service = new ControlledPob2Service();
        service.Summaries["poe2"] = Summary("poe2", @"C:\Builds\poe2.xml", level: 88);
        service.Summaries["general"] = Summary("general", "general.xml", level: 30);
        var pending = new TaskCompletionSource<Pob2SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PendingSync = pending;
        var vm = new Pob2BuildViewModel(service, "poe2", clock: new FixedClock());
        Assert.True(vm.SyncNowCommand.CanExecute(null));

        Task sync = vm.SyncNowCommand.ExecuteAsync();
        Assert.True(vm.IsSyncing);
        vm.SetProfile("general");
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);

        pending.SetException(new InvalidOperationException("stale poe2 sync failed"));
        await sync;

        Assert.False(vm.IsSyncing);
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);
        Assert.Equal(30, vm.Summary.Level);
        Assert.False(vm.HasConflicts);
        Assert.Empty(vm.Conflicts);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
    }

    [Fact]
    public async Task SubmitShareCode_discards_stale_result_and_conflicts_after_profile_switch()
    {
        var service = new ControlledPob2Service();
        service.Summaries["general"] = Summary("general", "general.xml", level: 30);
        var pending = new TaskCompletionSource<Pob2SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PendingShare = pending;
        var vm = new Pob2BuildViewModel(service, "poe2", clock: new FixedClock());
        vm.TogglePasteCodeCommand.Execute(null);
        vm.ShareCodeText = "export-code";

        Task share = vm.SubmitShareCodeCommand.ExecuteAsync();
        Assert.True(vm.IsSyncing);
        vm.SetProfile("general");
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);
        Assert.False(vm.IsPasteCodeOpen);

        pending.SetResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = Snapshot("poe2", "poe2-share", level: 88),
            Reconciliation = new Pob2SnapshotSyncResult
            {
                Conflicts = [SkillConflict()],
                Summary = "PoB2 snapshot checked: preserved 1 Confirmed conflict(s)",
            },
        });
        await share;

        Assert.False(vm.IsSyncing);
        Assert.Equal("general", vm.ProfileKey);
        Assert.Equal("general.xml", vm.Summary!.SourceLabel);
        Assert.Equal(30, vm.Summary.Level);
        Assert.False(vm.HasConflicts);
        Assert.Empty(vm.Conflicts);
        Assert.False(vm.IsPasteCodeOpen);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
    }

    [Fact]
    public async Task Unchanged_import_preserves_existing_conflict_while_changed_import_clears_it()
    {
        var service = new ControlledPob2Service();
        var vm = new Pob2BuildViewModel(
            service,
            "poe2",
            pickXmlFile: () => @"C:\Builds\poe2.xml",
            clock: new FixedClock());
        vm.ApplyConflicts([SkillConflict()]);
        Assert.True(vm.HasConflicts);

        service.NextImportResult = new Pob2SyncResult
        {
            Succeeded = true,
            Unchanged = true,
            Snapshot = null,
            Reconciliation = null,
        };
        await vm.ImportXmlCommand.ExecuteAsync();
        Assert.True(vm.HasConflicts);
        Assert.Single(vm.Conflicts);

        service.NextImportResult = new Pob2SyncResult
        {
            Succeeded = true,
            Unchanged = false,
            Snapshot = Snapshot("poe2", "poe2.xml", level: 88),
            Reconciliation = null,
        };
        await vm.ImportXmlCommand.ExecuteAsync();
        Assert.False(vm.HasConflicts);
        Assert.Empty(vm.Conflicts);
    }

    [Fact]
    public void Passive_count_conflict_keeps_player_nodes_and_provenance_without_claiming_pob2_passives()
    {
        MemoryView memory = PassiveProvenanceMemory();
        var memoryService = new FakeMemoryService { ViewResult = memory };
        var pob2Service = new ControlledPob2Service();
        var vm = new Pob2BuildViewModel(
            pob2Service,
            "poe2",
            clock: new FixedClock(),
            memory: memoryService);
        var conflict = new BuildSyncConflict
        {
            Kind = "passive_count",
            Target = "Passives",
            Field = "count",
            ConfirmedValue = "2",
            ObservedValue = "4",
            Message = "PoB2 snapshot changed the allocated passive tree; your Confirmed passives were kept.",
            SnapshotTimestampUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
        };
        vm.ApplyConflicts([conflict]);
        BuildSyncConflictViewModel item = Assert.Single(vm.Conflicts);

        Assert.True(item.IsCountOnlyPassiveConflict);
        Assert.False(item.ShowUsePob2);
        Assert.Equal("Keep my passives & update baseline", item.KeepMyEditLabel);
        Assert.False(item.UsePob2Command.CanExecute(null));
        Assert.Contains("refresh their confirmation time", item.KeepMyEditToolTip, StringComparison.OrdinalIgnoreCase);

        item.UsePob2Command.Execute(null);
        Assert.Empty(memoryService.Applied);
        Assert.Single(vm.Conflicts);
        Assert.DoesNotContain("Applied PoB2", vm.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "PoB2 has no named passive nodes to apply for this count change.",
            vm.StatusText);

        item.KeepMyEditCommand.Execute(null);

        Assert.Empty(vm.Conflicts);
        Assert.Equal("Kept your passives and updated the baseline time.", vm.StatusText);
        Assert.DoesNotContain("Applied PoB2", vm.StatusText, StringComparison.OrdinalIgnoreCase);
        AppliedCall call = Assert.Single(memoryService.Applied);
        Assert.Equal(MemoryOrigin.Ui, call.Origin);
        JsonObject op = call.Request.Ops[0];
        Assert.Equal("passives.set", op["op"]!.GetValue<string>());
        Assert.Equal("2026-12-20T09:00:00.000Z", op["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("confirmed", op["confidence"]!.GetValue<string>());
        Assert.Equal("chat", op["source"]!.GetValue<string>());
        Assert.Equal("Skipping full tree", op["deviation_reason"]!.GetValue<string>());
        Assert.Equal("explicit_player", op["intent_origin"]!.GetValue<string>());
        Assert.Equal("Section note", op["note"]!.GetValue<string>());

        JsonObject mom = FindNode(op["keystones"], "Mind Over Matter");
        Assert.Equal("confirmed", mom["confidence"]!.GetValue<string>());
        Assert.Equal("manual", mom["source"]!.GetValue<string>());
        Assert.Equal("2026-12-02T11:30:00.000Z", mom["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Kept for defense", mom["deviation_reason"]!.GetValue<string>());
        Assert.Equal("explicit_player", mom["intent_origin"]!.GetValue<string>());
        Assert.Equal("Defensive keystone", mom["note"]!.GetValue<string>());

        JsonObject purePower = FindNode(op["keystones"], "Pure Power");
        Assert.Equal("observed", purePower["confidence"]!.GetValue<string>());
        Assert.Equal("pob2", purePower["source"]!.GetValue<string>());
        Assert.Equal("2026-12-03T12:45:00.000Z", purePower["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Damaging notable", purePower["note"]!.GetValue<string>());
        Assert.False(purePower.ContainsKey("deviation_reason"));

        JsonObject notable = FindNode(op["notables"], "Heartstopper");
        Assert.Equal("unsure", notable["confidence"]!.GetValue<string>());
        Assert.Equal("import", notable["source"]!.GetValue<string>());
        Assert.Equal("2026-12-03T12:45:00.000Z", notable["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Weapon set notable", notable["note"]!.GetValue<string>());
    }

    private static BuildSyncConflict SkillConflict()
    {
        return new BuildSyncConflict
        {
            Kind = "skill_supports",
            Target = "Spark",
            Field = "supports",
            ConfirmedValue = "Arcane Tempo",
            ObservedValue = "Arcane Tempo, Pierce",
            Message = "PoB2 snapshot has different supports for Spark; your Confirmed setup was kept.",
            SnapshotTimestampUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
        };
    }

    private static Pob2BuildSummary Summary(string profileKey, string sourceLabel, int level)
    {
        return new Pob2BuildSummary
        {
            ProfileKey = profileKey,
            SourceKind = "xml_file",
            SourcePath = sourceLabel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                && !sourceLabel.Contains("Builds", StringComparison.OrdinalIgnoreCase)
                ? ""
                : sourceLabel,
            SourceLabel = sourceLabel,
            SyncedAtUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
            Level = level,
            ClassName = "Witch",
        };
    }

    private static Pob2BuildSnapshot Snapshot(string profileKey, string sourceLabel, int level)
    {
        return new Pob2BuildSnapshot
        {
            ProfileKey = profileKey,
            SourceKind = "xml_file",
            SourcePath = sourceLabel,
            SourceLabel = sourceLabel,
            SyncedAtUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
            Build = new Pob2BuildInfo { Level = level, ClassName = "Witch" },
        };
    }

    private static MemoryView PassiveProvenanceMemory()
    {
        return new MemoryView
        {
            Profile = "poe2",
            SchemaKey = "poe2",
            Rev = 3,
            Sections = ["gear", "skills", "passives", "character", "goals", "notes"],
            Passives = new PassivesView
            {
                UpdatedAtUtc = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
                Confidence = FactConfidence.Confirmed,
                Source = "chat",
                DeviationReason = "Skipping full tree",
                IntentOrigin = IntentOrigin.ExplicitPlayer,
                Note = "Section note",
                Keystones =
                [
                    new PassiveNodeView
                    {
                        Name = "Mind Over Matter",
                        Confidence = FactConfidence.Confirmed,
                        Source = "manual",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 2, 11, 30, 0, TimeSpan.Zero),
                        DeviationReason = "Kept for defense",
                        IntentOrigin = IntentOrigin.ExplicitPlayer,
                        Note = "Defensive keystone",
                    },
                    new PassiveNodeView
                    {
                        Name = "Pure Power",
                        Confidence = FactConfidence.Observed,
                        Source = "pob2",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 45, 0, TimeSpan.Zero),
                        Note = "Damaging notable",
                    },
                ],
                Notables =
                [
                    new PassiveNodeView
                    {
                        Name = "Heartstopper",
                        WeaponSet = 1,
                        Confidence = FactConfidence.Unsure,
                        Source = "import",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 45, 0, TimeSpan.Zero),
                        Note = "Weapon set notable",
                    },
                ],
            },
        };
    }

    private static JsonObject FindNode(JsonNode? array, string name)
    {
        Assert.NotNull(array);
        return Assert.IsType<JsonObject>(
            array!.AsArray()
                .OfType<JsonObject>()
                .Single(node => string.Equals(node["name"]?.GetValue<string>(), name, StringComparison.Ordinal)));
    }

    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds => 0;

        public double UnixSeconds => 0;

        public DateTimeOffset UtcNow => new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    }

    private sealed class ControlledPob2Service : IPob2BuildService
    {
        public Dictionary<string, Pob2BuildSummary> Summaries { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Pob2BuildSnapshot? Snapshot { get; set; }

        public TaskCompletionSource<Pob2SyncResult>? PendingImport { get; set; }

        public TaskCompletionSource<Pob2SyncResult>? PendingShare { get; set; }

        public TaskCompletionSource<Pob2SyncResult>? PendingSync { get; set; }

        public Pob2SyncResult? NextImportResult { get; set; }

        public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged
        {
            add { }
            remove { }
        }

        public Pob2BuildSnapshot? GetSnapshot(string profileKey) => Snapshot;

        public Pob2BuildSummary? GetSummary(string profileKey)
        {
            return Summaries.TryGetValue(profileKey, out Pob2BuildSummary? summary) ? summary : null;
        }

        public Task<Pob2SyncResult> ImportXmlFileAsync(
            string profileKey,
            string filePath,
            CancellationToken ct = default)
        {
            if (PendingImport is not null)
            {
                return PendingImport.Task;
            }

            return Task.FromResult(NextImportResult ?? new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Import is not configured.",
            });
        }

        public Task<Pob2SyncResult> ImportShareCodeAsync(
            string profileKey,
            string shareCode,
            CancellationToken ct = default)
        {
            if (PendingShare is not null)
            {
                return PendingShare.Task;
            }

            return Task.FromResult(new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Share import is not configured.",
            });
        }

        public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(
            string profileKey,
            CancellationToken ct = default)
        {
            if (PendingSync is not null)
            {
                return PendingSync.Task;
            }

            return Task.FromResult(new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Sync is not configured.",
            });
        }

        public Task ClearAsync(string profileKey, CancellationToken ct = default)
        {
            Summaries.Remove(profileKey);
            return Task.CompletedTask;
        }

        public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null) => "";

        public void WatchConfiguredPath(string profileKey, string? filePath)
        {
        }

        public void Dispose()
        {
        }
    }
}
