using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Backseat.Core.Rpc;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Llm;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MyBuildProvenanceTests
{
    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public double MonotonicSeconds => 1.0;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public DateTimeOffset UtcNow { get; set; }
    }

    private static (AppConfig Cfg, string Profiles) MakeCfg(TempDirectory temp)
    {
        string profiles = temp.CreateDirectory("profiles");
        string guide = temp.WriteFile(
            "profiles/poe2.md",
            "# Build Guide\nTarget build: Spark with Arcane Tempo and Fork.\n");
        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = guide,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var general = new GameProfile("general", "General Gaming")
        {
            CharacterFile = Path.Combine(profiles, "general_character.json"),
            HandoffFile = Path.Combine(profiles, "general_handoff.md"),
            MemorySchema = "generic",
        };
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
                ["general"] = general,
            },
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.ConfirmMassChanges = true;
        return (cfg, profiles);
    }

    private static void SeedLegacyCharacter(TempDirectory temp, string profiles)
    {
        string path = Path.Combine(profiles, "poe2_character.json");
        File.WriteAllText(path, LegacyCharacterJson().ToJsonString());
    }

    private static JsonObject LegacyCharacterJson() =>
        (JsonObject)JsonNode.Parse(
            """
            {
              "schema": "backseat.character/v1",
              "game": "poe2",
              "profile": "poe2",
              "rev": 1,
              "updated_at": "2026-12-20T09:00:00Z",
              "character": {
                "name": "Witchy",
                "class": "Witch",
                "ascendancy": "Stormweaver",
                "level": 42,
                "league": "Standard"
              },
              "skills": [
                {
                  "name": "Spark",
                  "kind": "active",
                  "level": 14,
                  "supports": ["Fork", "Arcane Tempo"],
                  "weapon_set": 1,
                  "source": "screenshot",
                  "updated_at": "2026-12-20T09:00:00Z"
                },
                {
                  "name": "Lightning Warp",
                  "kind": "active",
                  "level": 10,
                  "supports": ["Arcane Tempo"],
                  "weapon_set": null,
                  "source": "screenshot",
                  "updated_at": "2026-12-20T09:00:00Z"
                }
              ],
              "passives": {
                "keystones": [],
                "notables": [],
                "ascendancy": [],
                "points_total": 12,
                "source": "screenshot",
                "updated_at": "2026-12-20T09:00:00Z"
              },
              "goals": [],
              "notes": []
            }
            """)!;

    private static JsonObject Op(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static JsonObject ReadCharacterFile(string profiles) =>
        (JsonObject)JsonNode.Parse(
            File.ReadAllText(Path.Combine(profiles, "poe2_character.json")))!;

    private static JsonObject FindSkill(JsonObject character, string name)
    {
        foreach (JsonNode? node in character["skills"]!.AsArray())
        {
            if (node is JsonObject skill
                && string.Equals(
                    skill["name"]!.GetValue<string>(),
                    name,
                    StringComparison.OrdinalIgnoreCase))
            {
                return skill;
            }
        }

        throw new InvalidOperationException($"Skill not found: {name}");
    }

    private static string[] Supports(JsonObject skill) =>
        skill["supports"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();

    private static Pob2BuildSnapshot Snapshot(
        DateTimeOffset syncedAt,
        int level,
        params (string Name, string[] Supports)[] skills)
    {
        var groups = new List<Pob2SkillGroup>();
        int index = 1;
        foreach ((string name, string[] supports) in skills)
        {
            groups.Add(new Pob2SkillGroup
            {
                Index = index,
                Slot = "Weapon 1",
                Label = name,
                Enabled = true,
                IncludeInFullDps = true,
                ActiveGems =
                [
                    new Pob2GemInfo { Name = name, Level = level, Quality = 20, Enabled = true },
                ],
                SupportGems = supports
                    .Select(support => new Pob2GemInfo
                    {
                        Name = support,
                        IsSupport = true,
                        Enabled = true,
                    })
                    .ToList(),
            });
            index++;
        }

        return new Pob2BuildSnapshot
        {
            ProfileKey = "poe2",
            SourceKind = "xml_file",
            SourceLabel = "build.xml",
            SyncedAtUtc = syncedAt,
            Build = new Pob2BuildInfo
            {
                Level = level,
                ClassName = "Witch",
                AscendClassName = "Stormweaver",
                MainSocketGroup = 1,
            },
            Skills = new Pob2SkillsSection
            {
                ActiveSkillSetId = 1,
                Groups = groups,
            },
            Tree = new Pob2TreeSection
            {
                ActiveSpecIndex = 1,
                ActiveSpecTitle = "Default",
                AllocatedNodeCount = 12,
            },
        };
    }

    [Fact]
    public void Scoped_remove_arcane_tempo_from_spark_leaves_lightning_warp_and_undo_restores_exact_state()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset now = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        JsonObject baseline = ReadCharacterFile(profiles);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => now);

        SkillSupportMutationResult result = service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability",
            confidence: FactConfidence.Confirmed,
            source: "chat",
            reasonOrigin: IntentOrigin.ExplicitPlayer);

        Assert.True(result.Succeeded);
        Assert.False(result.Ambiguous);
        Assert.False(result.NoOp);
        Assert.Equal("Spark", result.SkillName);
        Assert.Equal("Removed Arcane Tempo from Spark (Lightning Warp unchanged)", result.Summary);
        Assert.NotNull(result.Apply);
        Assert.Equal(ChangeKind.Skills, result.Apply!.Changes[0].Kind);
        Assert.Equal(result.Summary, result.Apply.Changes[0].Label);
        Assert.True(result.Apply.Changes[0].Undoable);

        MemoryView view = service.View("poe2");
        SkillView spark = view.Skills.Single(skill => skill.Name == "Spark");
        SkillView warp = view.Skills.Single(skill => skill.Name == "Lightning Warp");
        Assert.Equal(["Fork"], spark.Supports);
        Assert.Equal(FactConfidence.Confirmed, spark.Confidence);
        Assert.Equal("chat", spark.Source);
        Assert.Equal("dropped for survivability", spark.DeviationReason);
        Assert.Equal(IntentOrigin.ExplicitPlayer, spark.IntentOrigin);
        Assert.Equal(now, spark.UpdatedAtUtc);
        Assert.Equal(["Arcane Tempo"], warp.Supports);
        Assert.Equal(FactConfidence.Observed, warp.Confidence);
        BuildDeviationView deviation = Assert.Single(view.Deviations);
        Assert.Equal("Spark", deviation.Target);
        Assert.Equal("dropped for survivability", deviation.Reason);
        Assert.Equal(IntentOrigin.ExplicitPlayer, deviation.IntentOrigin);

        JsonObject stored = ReadCharacterFile(profiles);
        JsonObject storedSpark = FindSkill(stored, "Spark");
        JsonObject storedWarp = FindSkill(stored, "Lightning Warp");
        JsonObject baselineWarp = FindSkill(baseline, "Lightning Warp");
        Assert.Equal(["Fork"], Supports(storedSpark));
        Assert.Equal("confirmed", storedSpark["confidence"]!.GetValue<string>());
        Assert.Equal("explicit_player", storedSpark["intent_origin"]!.GetValue<string>());
        Assert.Equal("dropped for survivability", storedSpark["deviation_reason"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(baselineWarp, storedWarp));
        Assert.False(storedWarp.ContainsKey("confidence"));

        MemoryHistoryEntry latest = service.History("poe2", 5)[0];
        Assert.Equal(result.Apply.Rev, latest.Rev);
        Assert.Equal(result.Summary, latest.Summary);
        Assert.Equal("dropped for survivability", latest.Reason);
        Assert.Contains(ChangeKind.Skills, latest.Kinds);
        Assert.True(latest.Undoable);

        ApplyResult undone = service.Undo("poe2", result.Apply.Rev);
        Assert.Equal(result.Apply.Rev + 1, undone.Rev);
        MemoryView restored = service.View("poe2");
        SkillView restoredSpark = restored.Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(["Fork", "Arcane Tempo"], restoredSpark.Supports);
        Assert.Equal(FactConfidence.Observed, restoredSpark.Confidence);
        Assert.Equal("", restoredSpark.DeviationReason);
        Assert.Equal(["Arcane Tempo"], restored.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
        JsonObject restoredRaw = ReadCharacterFile(profiles);
        Assert.True(JsonNode.DeepEquals(baseline["skills"], restoredRaw["skills"]));
    }

    [Fact]
    public void Scoped_swap_preserves_support_order_and_add_dedupes()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset now = new(2026, 12, 20, 11, 30, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => now);

        service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Add,
            "Inspiration");
        SkillSupportMutationResult swapped = service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Swap,
            "Arcane Tempo",
            replacementGem: "Lightning Penetration",
            reason: "swapped for boss damage",
            confidence: FactConfidence.Confirmed,
            source: "chat");

        Assert.Equal("Swapped Arcane Tempo to Lightning Penetration on Spark", swapped.Summary);
        MemoryView view = service.View("poe2");
        Assert.Equal(
            ["Fork", "Lightning Penetration", "Inspiration"],
            view.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal(
            ["Arcane Tempo"],
            view.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
        Assert.Equal("swapped for boss damage", view.Skills.Single(skill => skill.Name == "Spark").DeviationReason);

        SkillSupportMutationResult duplicate = service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Add,
            "Fork");
        Assert.True(duplicate.NoOp);
        Assert.Equal("No changes", duplicate.Summary);
        Assert.Equal(
            ["Fork", "Lightning Penetration", "Inspiration"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);

        SkillSupportMutationResult addedToWarp = service.MutateSkillSupport(
            "poe2",
            "Lightning Warp",
            SkillSupportMutationKind.Add,
            "Considered Casting");
        Assert.Equal("Added Considered Casting to Lightning Warp", addedToWarp.Summary);
        Assert.Equal(
            ["Arcane Tempo", "Considered Casting"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
        Assert.Equal(
            ["Fork", "Lightning Penetration", "Inspiration"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }

    [Fact]
    public void Ambiguity_guard_returns_matching_skill_names_without_mutating()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        using var service = new MemoryService(cfg, acquireLock: false);
        int revBefore = service.View("poe2").Rev;
        int historyBefore = service.History("poe2", 50).Count;

        Assert.Equal(
            ["Spark", "Lightning Warp"],
            service.FindSkillsWithSupport("poe2", "Arcane Tempo"));

        SkillSupportMutationResult ambiguous = service.MutateSkillSupport(
            "poe2",
            null,
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability");

        Assert.False(ambiguous.Succeeded);
        Assert.True(ambiguous.Ambiguous);
        Assert.Null(ambiguous.Apply);
        Assert.Equal(["Spark", "Lightning Warp"], ambiguous.AmbiguousSkillMatches);
        Assert.Contains("Spark", ambiguous.Question, StringComparison.Ordinal);
        Assert.Contains("Lightning Warp", ambiguous.Question, StringComparison.Ordinal);
        Assert.Equal(revBefore, service.View("poe2").Rev);
        Assert.Equal(historyBefore, service.History("poe2", 50).Count);
        MemoryView view = service.View("poe2");
        Assert.Equal(["Fork", "Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal(["Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);

        MemoryOpError opError = Assert.Throws<MemoryOpError>(() =>
            service.Apply(
                "poe2",
                new OpsRequest
                {
                    Ops =
                    [
                        Op("""{"op":"skills.support_mutate","action":"remove","support":"Arcane Tempo"}"""),
                    ],
                },
                MemoryOrigin.Ui));
        Assert.Equal(MemoryErrorCodes.ValidationError, opError.Code);
        Assert.Contains("Spark", opError.Message, StringComparison.Ordinal);
        Assert.Contains("Lightning Warp", opError.Message, StringComparison.Ordinal);
        Assert.NotNull(opError.Details);
        Assert.Equal(
            ["Spark", "Lightning Warp"],
            Assert.IsAssignableFrom<IReadOnlyList<string>>(opError.Details!["ambiguous_skill_matches"]));
        Assert.Equal(
            ["Fork", "Arcane Tempo"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }

    [Fact]
    public void Inferred_reason_stays_inferred_and_is_never_presented_as_player_stated()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset now = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => now);

        SkillSupportMutationResult removed = service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "probably dropped because of mana pressure",
            confidence: FactConfidence.Unsure,
            source: "chat",
            reasonOrigin: IntentOrigin.Inferred);

        Assert.Equal(IntentOrigin.Inferred, removed.IntentOrigin);
        SkillView spark = service.View("poe2").Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(IntentOrigin.Inferred, spark.IntentOrigin);
        Assert.Equal(FactConfidence.Unsure, spark.Confidence);
        string prompt = string.Join("\n", service.RenderPromptParts("poe2"));
        Assert.Contains("Spark: probably dropped because of mana pressure (inferred)", prompt, StringComparison.Ordinal);
        Assert.Contains(
            "Spark: probably dropped because of mana pressure (inferred) [Unsure]",
            prompt,
            StringComparison.Ordinal);
        Assert.DoesNotContain("probably dropped because of mana pressure (player stated)", prompt, StringComparison.Ordinal);
        Assert.Contains("Spark L14 (Fork) [Unsure]", prompt, StringComparison.Ordinal);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op("""{"op":"skills.upsert","skills":[{"name":"Spark","level":15}]}"""),
                ],
            },
            MemoryOrigin.Agent);
        Assert.Equal(
            IntentOrigin.Inferred,
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").IntentOrigin);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"skills.upsert","skills":[
                          {"name":"Lightning Warp","level":11,"source":"screenshot","deviation_reason":"guessed budget swap"}
                        ]}
                        """),
                ],
            },
            MemoryOrigin.Agent);
        JsonObject stored = FindSkill(ReadCharacterFile(profiles), "Lightning Warp");
        Assert.Equal("inferred", stored["intent_origin"]!.GetValue<string>());
        Assert.Equal("observed", stored["confidence"]!.GetValue<string>());
    }

    [Fact]
    public void Legacy_character_json_loads_with_defaults_and_preserves_unknown_provenance_on_unrelated_ops()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        var legacy = new JsonObject
        {
            ["schema"] = "backseat.character/v1",
            ["game"] = "poe2",
            ["profile"] = "poe2",
            ["rev"] = 1,
            ["updated_at"] = "2026-12-20T09:00:00Z",
            ["character"] = new JsonObject
            {
                ["name"] = "Witchy",
                ["class"] = "Witch",
                ["level"] = 42,
            },
            ["skills"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "Spark",
                    ["kind"] = "active",
                    ["level"] = 14,
                    ["supports"] = new JsonArray("Arcane Tempo"),
                    ["source"] = "screenshot",
                    ["updated_at"] = "2026-12-20T09:00:00Z",
                },
                new JsonObject
                {
                    ["name"] = "Lightning Warp",
                    ["kind"] = "active",
                    ["level"] = 10,
                    ["supports"] = new JsonArray("Arcane Tempo"),
                }),
            ["passives"] = new JsonObject
            {
                ["keystones"] = new JsonArray("Whispers of Doom"),
                ["notables"] = new JsonArray(),
                ["ascendancy"] = new JsonArray(),
                ["points_total"] = 12,
            },
            ["goals"] = new JsonArray(),
            ["notes"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "n-legacy",
                    ["text"] = "Prefers cold damage",
                    ["created_at"] = "2026-12-20T09:00:00Z",
                }),
        };
        JsonArray beforeSkills = (JsonArray)legacy["skills"]!.DeepClone();
        File.WriteAllText(
            Path.Combine(profiles, "poe2_character.json"),
            legacy.ToJsonString());
        using var service = new MemoryService(cfg, acquireLock: false);

        MemoryView view = service.View("poe2");
        SkillView spark = view.Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(FactConfidence.Observed, spark.Confidence);
        Assert.Equal(IntentOrigin.Unspecified, spark.IntentOrigin);
        Assert.Equal("", spark.DeviationReason);
        Assert.Equal("", spark.Note);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), spark.UpdatedAtUtc);
        SkillView warp = view.Skills.Single(skill => skill.Name == "Lightning Warp");
        Assert.Null(warp.UpdatedAtUtc);
        Assert.Equal("note", view.Notes[0].Kind);
        Assert.Equal(FactConfidence.Observed, view.Notes[0].Confidence);
        Assert.Empty(view.Deviations);

        string rendered = MemoryRender.RenderCharacterMemory(
            (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(profiles, "poe2_character.json")))!);
        Assert.StartsWith("[CHARACTER MEMORY rev 1", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("My Build", rendered, StringComparison.Ordinal);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops = [Op("""{"op":"notes.add","text":"Added after upgrade"}""")],
            },
            MemoryOrigin.Ui);
        JsonObject after = ReadCharacterFile(profiles);
        Assert.True(JsonNode.DeepEquals(beforeSkills, after["skills"]));
        Assert.Equal("Prefers cold damage", after["notes"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("Added after upgrade", after["notes"]![1]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void PoB2_sync_never_resurrects_a_removed_support_and_newer_snapshot_surfaces_conflicts_while_updating_observed_skills()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset mutationTime = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => mutationTime);

        SkillSupportMutationResult removed = service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability",
            confidence: FactConfidence.Confirmed,
            source: "chat",
            reasonOrigin: IntentOrigin.ExplicitPlayer);
        Assert.True(removed.Succeeded);
        Assert.Equal(["Fork"], service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);

        DateTimeOffset snapshotTime = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        Pob2BuildSnapshot oldSnapshot = Snapshot(
            snapshotTime,
            42,
            ("Spark", ["Fork", "Arcane Tempo"]),
            ("Lightning Warp", ["Arcane Tempo", "Considered Casting"]));
        Pob2SnapshotSyncResult olderSync = service.SyncPob2Snapshot("poe2", oldSnapshot, snapshotTime);

        MemoryView afterOlder = service.View("poe2");
        SkillView sparkAfterOlder = afterOlder.Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(["Fork"], sparkAfterOlder.Supports);
        Assert.Equal(FactConfidence.Confirmed, sparkAfterOlder.Confidence);
        Assert.Equal("dropped for survivability", sparkAfterOlder.DeviationReason);
        Assert.DoesNotContain(olderSync.Conflicts, conflict => conflict.Target == "Spark");
        Assert.Contains("Spark", olderSync.PreservedConfirmed);
        Assert.Contains("Lightning Warp", olderSync.UpdatedSkills);
        SkillView warpAfterOlder = afterOlder.Skills.Single(skill => skill.Name == "Lightning Warp");
        Assert.Equal(["Arcane Tempo", "Considered Casting"], warpAfterOlder.Supports);
        Assert.Equal(FactConfidence.Observed, warpAfterOlder.Confidence);
        Assert.Equal("pob2", warpAfterOlder.Source);
        Assert.Equal(snapshotTime, warpAfterOlder.UpdatedAtUtc);

        Pob2SnapshotSyncResult sameTimestampSync = service.SyncPob2Snapshot("poe2", oldSnapshot, mutationTime);
        Assert.Empty(sameTimestampSync.Conflicts);
        Assert.Equal(
            ["Fork"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);

        DateTimeOffset newerTime = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        Pob2BuildSnapshot newerSnapshot = Snapshot(
            newerTime,
            43,
            ("Spark", ["Fork", "Arcane Tempo"]),
            ("Lightning Warp", ["Arcane Tempo", "Inspiration"]));
        Pob2SnapshotSyncResult newerSync = service.SyncPob2Snapshot("poe2", newerSnapshot, newerTime);

        Assert.True(newerSync.Changed);
        Assert.Contains("Spark", newerSync.PreservedConfirmed);
        Assert.Contains("Lightning Warp", newerSync.UpdatedSkills);
        BuildSyncConflict conflict = Assert.Single(newerSync.Conflicts);
        Assert.Equal("skill_supports", conflict.Kind);
        Assert.Equal("Spark", conflict.Target);
        Assert.Equal("supports", conflict.Field);
        Assert.Equal("Fork", conflict.ConfirmedValue);
        Assert.Equal("Fork, Arcane Tempo", conflict.ObservedValue);
        Assert.Equal(newerTime, conflict.SnapshotTimestampUtc);
        Assert.Contains("Spark", conflict.Message, StringComparison.Ordinal);
        Assert.NotNull(newerSync.Apply);
        Assert.Equal(ChangeKind.Skills, newerSync.Apply!.Changes[0].Kind);

        MemoryView afterNewer = service.View("poe2");
        SkillView sparkAfterNewer = afterNewer.Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(["Fork"], sparkAfterNewer.Supports);
        Assert.Equal(FactConfidence.Confirmed, sparkAfterNewer.Confidence);
        Assert.Equal("dropped for survivability", sparkAfterNewer.DeviationReason);
        SkillView warpAfterNewer = afterNewer.Skills.Single(skill => skill.Name == "Lightning Warp");
        Assert.Equal(["Arcane Tempo", "Inspiration"], warpAfterNewer.Supports);
        Assert.Equal(FactConfidence.Observed, warpAfterNewer.Confidence);
        Assert.Equal(newerTime, warpAfterNewer.UpdatedAtUtc);

        ApplyResult undone = service.Undo("poe2", newerSync.Apply.Rev);
        Assert.Equal(newerSync.Apply.Rev + 1, undone.Rev);
        Assert.Equal(
            ["Arcane Tempo", "Considered Casting"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
        Assert.Equal(
            ["Fork"],
            service.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }

    [Fact]
    public async Task Pob2_build_service_invokes_optional_reconciler_and_reports_conflicts()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset baseTime = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => baseTime.AddHours(1));
        service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability",
            source: "chat",
            reasonOrigin: IntentOrigin.ExplicitPlayer);

        string xmlPath = temp.WriteFile(
            "build.xml",
            """
            <PathOfBuilding2>
              <Build level="42" className="Witch" ascendClassName="Stormweaver" mainSocketGroup="1" targetVersion="0_2">
                <PlayerStat stat="Life" value="1950"/>
              </Build>
              <Skills activeSkillSet="1">
                <SkillSet id="1" title="Mapping">
                  <Skill slot="Weapon 1" label="Spark">
                    <Gem nameSpec="Spark" level="20" quality="20"/>
                    <Gem nameSpec="Fork" support="true" level="20"/>
                    <Gem nameSpec="Arcane Tempo" support="true" level="20"/>
                  </Skill>
                  <Skill slot="Weapon 1" label="Lightning Warp">
                    <Gem nameSpec="Lightning Warp" level="20" quality="20"/>
                    <Gem nameSpec="Arcane Tempo" support="true" level="20"/>
                  </Skill>
                </SkillSet>
              </Skills>
              <Tree activeSpec="1">
                <Spec title="Default" treeVersion="0_2" classId="2" ascendClassId="1" nodes="1,2,3"><Sockets/></Spec>
              </Tree>
            </PathOfBuilding2>
            """);
        using var pob2 = new Pob2BuildService(
            profiles,
            new AtomicFileStore(),
            clock: new FixedClock(baseTime),
            snapshotReconciler: (profileKey, snapshot) =>
                service.SyncPob2Snapshot(profileKey, snapshot, snapshot.SyncedAtUtc));

        Pob2SyncResult imported = await pob2.ImportXmlFileAsync("poe2", xmlPath);

        Assert.True(imported.Succeeded);
        Assert.NotNull(imported.Snapshot);
        Assert.NotNull(imported.Reconciliation);
        Assert.Empty(imported.Reconciliation!.Conflicts);
        Assert.Contains("Spark", imported.Reconciliation.PreservedConfirmed);
        MemoryView view = service.View("poe2");
        Assert.Equal(["Fork"], view.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal(FactConfidence.Confirmed, view.Skills.Single(skill => skill.Name == "Spark").Confidence);
        Assert.Equal(["Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
    }

    [Fact]
    public void Staleness_detection_marks_ten_plus_level_gap_as_unsure_and_format_includes_marker()
    {
        BuildSnapshotStaleness stale = BuildSnapshotReconciler.EvaluateSnapshotStaleness(30, 44);
        Assert.True(stale.IsStale);
        Assert.Equal(14, stale.LevelGap);
        Assert.Equal(FactConfidence.Unsure, stale.SuggestedConfidence);
        Assert.Equal("Stale - PoB2 Lv 30 vs Live Lv 44", stale.Marker);

        BuildSnapshotStaleness boundary = BuildSnapshotReconciler.EvaluateSnapshotStaleness(30, 40);
        Assert.True(boundary.IsStale);
        Assert.Equal(10, boundary.LevelGap);
        Assert.Equal("Stale - PoB2 Lv 30 vs Live Lv 40", boundary.Marker);

        BuildSnapshotStaleness close = BuildSnapshotReconciler.EvaluateSnapshotStaleness(30, 39);
        Assert.False(close.IsStale);
        Assert.Equal(9, close.LevelGap);
        Assert.Equal("", close.Marker);
        Assert.Equal(FactConfidence.Observed, close.SuggestedConfidence);

        BuildSnapshotStaleness unknown = BuildSnapshotReconciler.EvaluateSnapshotStaleness(30, null);
        Assert.False(unknown.IsStale);
        Assert.Equal("", unknown.Marker);

        DateTimeOffset syncedAt = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        Pob2BuildSnapshot snapshot = Snapshot(syncedAt, 30, ("Spark", ["Fork"]));
        string prompt = Pob2PromptFormatter.Format(snapshot, syncedAt.AddMinutes(10), stale);
        Assert.Contains("[Stale - PoB2 Lv 30 vs Live Lv 44]", prompt, StringComparison.Ordinal);
        Assert.Contains("Unsure", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", prompt, StringComparison.Ordinal);

        string fresh = Pob2PromptFormatter.Format(snapshot, syncedAt.AddMinutes(10), close);
        Assert.DoesNotContain("[Stale -", fresh, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copilot_orchestrator_grounding_injects_stale_marker_from_client_log_level()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile(
            "Client.txt",
            "2026/01/01 12:00:00 [INFO Client 1234] : Witchy (Witch) is now level 44\n");
        var tracker = new ClientLogTracker(logPath);
        var llm = new FakeLlm();
        DateTimeOffset syncedAt = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var h = new OrchestratorHarness(
            llm: llm,
            clientLog: tracker,
            clock: new FixedClock(syncedAt.AddMinutes(30)));
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(Snapshot(syncedAt, 30, ("Spark", ["Arcane Tempo"])));

            Assert.True(await h.Orch.SubmitTextTurnAsync("what supports are on Spark?", false));
            await h.Orch.WaitForTurnIdleAsync();

            string extra = Assert.Single(llm.Requests).ExtraContext;
            Assert.Contains("[POB2 BUILD SNAPSHOT]", extra, StringComparison.Ordinal);
            Assert.Contains("[Stale - PoB2 Lv 30 vs Live Lv 44]", extra, StringComparison.Ordinal);
            Assert.Contains("Unsure", extra, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", extra, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public void Prompt_grounding_separates_build_guide_from_my_build_with_markers_and_deviations()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        DateTimeOffset now = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => now);
        service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability",
            source: "chat",
            reasonOrigin: IntentOrigin.ExplicitPlayer);
        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"notes.add","kind":"preference","text":"Prefer lightning damage over crit",
                         "source":"chat","confidence":"confirmed"}
                        """),
                ],
            },
            MemoryOrigin.Ui);

        string block = string.Join("\n\n", service.RenderPromptParts("poe2"));
        Assert.Contains("My Build (actual current setup; Build Guide is target reference only):", block, StringComparison.Ordinal);
        Assert.Contains("Spark L14 (Fork) [Confirmed]", block, StringComparison.Ordinal);
        Assert.Contains("Lightning Warp L10 (Arcane Tempo)", block, StringComparison.Ordinal);
        Assert.DoesNotContain("Lightning Warp L10 (Arcane Tempo) [Confirmed]", block, StringComparison.Ordinal);
        Assert.Contains(
            "Deviations: Spark: dropped for survivability (player stated) [Confirmed]",
            block,
            StringComparison.Ordinal);
        Assert.Contains("Preferences: Prefer lightning damage over crit [Confirmed]", block, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", block, StringComparison.Ordinal);

        var setup = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused");
        IReadOnlyList<string> parts = setup.SystemPromptParts(new GameProfile("poe2", "Path of Exile 2")
        {
            MemorySchema = "poe2",
        });
        string contract = parts[^1];
        Assert.Contains("Build Guide (the profile prompt) is the target reference only", contract, StringComparison.Ordinal);
        Assert.Contains("Respect intentional deviations recorded in My Build", contract, StringComparison.Ordinal);
        Assert.Contains("ask ONE short clarifying question instead of guessing", contract, StringComparison.Ordinal);
        Assert.Contains("backseat_mutate_skill_support", contract, StringComparison.Ordinal);
        Assert.Contains("mutate_skill_support", contract, StringComparison.Ordinal);
        Assert.Contains("skills.support_mutate", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", contract, StringComparison.Ordinal);
    }

    [Fact]
    public void Generic_character_and_loadout_edits_carry_provenance_defaults()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, _) = MakeCfg(temp);
        DateTimeOffset now = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => now);

        service.Apply(
            "general",
            new OpsRequest
            {
                Ops =
                [
                    Op("""{"op":"character.set","name":"Kael","summary":"Level 30 stealth archer"}"""),
                    Op("""{"op":"loadout.upsert","entries":[{"label":"Bow","value":"Daedric Bow"}]}"""),
                ],
            },
            MemoryOrigin.Ui);

        MemoryView view = service.View("general");
        Assert.Equal(FactConfidence.Confirmed, view.Character.Confidence);
        Assert.Equal("ui", view.Character.Source);
        Assert.Equal(now, view.Character.UpdatedAtUtc);
        LoadoutEntryView entry = Assert.Single(view.Loadout);
        Assert.Equal("Bow", entry.Label);
        Assert.Equal("Daedric Bow", entry.Value);
        Assert.Equal(FactConfidence.Confirmed, entry.Confidence);
        Assert.Equal("ui", entry.Source);
        Assert.Equal(now, entry.UpdatedAtUtc);
        JsonObject serialized = MemoryJson.ViewJson(view);
        Assert.Equal("confirmed", serialized["character"]!["confidence"]!.GetValue<string>());
        Assert.Equal(
            "confirmed",
            serialized["loadout"]!.AsArray()[0]!["confidence"]!.GetValue<string>());
    }

    [Fact]
    public async Task Build_guide_store_never_mutates_my_build_skills_or_passives()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedLegacyCharacter(temp, profiles);
        string characterPath = Path.Combine(profiles, "poe2_character.json");
        byte[] before = File.ReadAllBytes(characterPath);
        var store = new GuideStore(temp.Root, cfg.Profiles);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "Guide Target",
                Content = "# Target Build\nUse Spark with Arcane Tempo and Fork. Drop nothing from My Build automatically.",
                Activate = true,
            });

        Assert.NotNull(created.Guide);
        Assert.True(created.PromptChanged);
        Assert.Equal(before, File.ReadAllBytes(characterPath));
        GuideMutation updated = await store.UpdateAsync(
            "poe2",
            created.Guide!.Id,
            new GuideWritePayload
            {
                Content = "# Target Build updated\nKeep Spark on Arcane Tempo.",
            });
        Assert.True(updated.PromptChanged);
        Assert.Equal(before, File.ReadAllBytes(characterPath));
        using var service = new MemoryService(cfg, acquireLock: false);
        MemoryView view = service.View("poe2");
        Assert.Equal(["Fork", "Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal(["Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);
        Assert.DoesNotContain("\u2014", File.ReadAllText(characterPath, Encoding.UTF8), StringComparison.Ordinal);
    }
}
