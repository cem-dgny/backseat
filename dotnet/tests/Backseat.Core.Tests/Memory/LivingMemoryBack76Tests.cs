using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class LivingMemoryBack76Tests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);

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
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
            },
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.ConfirmMassChanges = true;
        return (cfg, profiles);
    }

    private static void SeedCharacter(string profiles)
    {
        string path = Path.Combine(profiles, "poe2_character.json");
        File.WriteAllText(
            path,
            """
            {
              "schema": "backseat.character/v1",
              "game": "poe2",
              "profile": "poe2",
              "rev": 1,
              "updated_at": "2026-12-20T09:00:00Z",
              "character": { "name": "Witchy", "class": "Witch", "level": 42 },
              "skills": [
                {
                  "name": "Spark",
                  "kind": "active",
                  "level": 14,
                  "supports": ["Fork", "Arcane Tempo"],
                  "source": "screenshot"
                },
                {
                  "name": "Lightning Warp",
                  "kind": "active",
                  "level": 10,
                  "supports": ["Arcane Tempo"],
                  "source": "screenshot"
                }
              ],
              "passives": { "keystones": [], "notables": [], "ascendancy": [], "points_total": 12 },
              "goals": [],
              "notes": []
            }
            """);
    }

    private static JsonObject Op(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static JsonObject ReadCharacter(string profiles) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(profiles, "poe2_character.json")))!;

    private static JsonObject FindSkill(JsonObject character, string name) =>
        (JsonObject)character["skills"]!.AsArray()
            .Select(node => node!.AsObject())
            .Single(skill => string.Equals(
                skill["name"]!.GetValue<string>(),
                name,
                StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Subsequent_support_mutation_clears_stale_deviation_and_timestamp()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedCharacter(profiles);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => FixedNow);

        service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Arcane Tempo",
            reason: "dropped for survivability",
            confidence: FactConfidence.Confirmed,
            source: "chat",
            reasonOrigin: IntentOrigin.ExplicitPlayer);
        JsonObject reasoned = FindSkill(ReadCharacter(profiles), "Spark");
        Assert.Equal("dropped for survivability", reasoned["deviation_reason"]!.GetValue<string>());
        Assert.True(reasoned.ContainsKey("deviation_at_utc"));
        Assert.Equal("explicit_player", reasoned["intent_origin"]!.GetValue<string>());

        service.MutateSkillSupport(
            "poe2",
            "Spark",
            SkillSupportMutationKind.Remove,
            "Fork");

        JsonObject cleared = FindSkill(ReadCharacter(profiles), "Spark");
        Assert.False(cleared.ContainsKey("deviation_reason"));
        Assert.False(cleared.ContainsKey("deviation_at_utc"));
        Assert.False(cleared.ContainsKey("intent_origin"));
        SkillView spark = service.View("poe2").Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal("", spark.DeviationReason);
        Assert.Equal(IntentOrigin.Unspecified, spark.IntentOrigin);
    }

    [Fact]
    public void Subsequent_support_upsert_clears_stale_deviation_and_timestamp()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedCharacter(profiles);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => FixedNow);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"skills.upsert","skills":[{
                          "name":"Spark",
                          "supports":["Fork","Inspiration"],
                          "deviation_reason":"swapped links",
                          "intent_origin":"explicit_player",
                          "updated_at_utc":"2026-12-01T00:00:00.000Z"
                        }]}
                        """),
                ],
            },
            MemoryOrigin.Ui);
        JsonObject reasoned = FindSkill(ReadCharacter(profiles), "Spark");
        Assert.Equal("swapped links", reasoned["deviation_reason"]!.GetValue<string>());
        Assert.Equal("2026-12-01T00:00:00.000Z", reasoned["deviation_at_utc"]!.GetValue<string>());

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op("""{"op":"skills.upsert","skills":[{"name":"Spark","supports":["Fork"]}]}"""),
                ],
            },
            MemoryOrigin.Agent);

        JsonObject cleared = FindSkill(ReadCharacter(profiles), "Spark");
        Assert.False(cleared.ContainsKey("deviation_reason"));
        Assert.False(cleared.ContainsKey("deviation_at_utc"));
        Assert.False(cleared.ContainsKey("intent_origin"));
        SkillView spark = service.View("poe2").Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal("", spark.DeviationReason);
        Assert.Equal(IntentOrigin.Unspecified, spark.IntentOrigin);
    }

    [Fact]
    public void Confirmed_player_apply_sets_explicit_player_intent_for_reasons()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        SeedCharacter(profiles);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => FixedNow);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"skills.upsert","skills":[{
                          "name":"Spark","deviation_reason":"player dropped links"
                        }]}
                        """),
                    Op(
                        """
                        {"op":"passives.set","notables":["Bloodletting"],
                         "deviation_reason":"player chose the node"}
                        """),
                    Op(
                        """
                        {"op":"notes.add","kind":"deviation",
                         "text":"Player replaced the cold ring",
                         "deviation_reason":"player confirmed ring swap"}
                        """),
                ],
                Confirm = true,
            },
            MemoryOrigin.Ui);

        SkillView spark = service.View("poe2").Skills.Single(skill => skill.Name == "Spark");
        Assert.Equal(IntentOrigin.ExplicitPlayer, spark.IntentOrigin);
        Assert.Equal("explicit_player", FindSkill(ReadCharacter(profiles), "Spark")["intent_origin"]!.GetValue<string>());
        MemoryView view = service.View("poe2");
        Assert.Equal(IntentOrigin.ExplicitPlayer, view.Passives!.IntentOrigin);
        Assert.Equal(IntentOrigin.ExplicitPlayer, view.Notes[0].IntentOrigin);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"skills.upsert","skills":[{
                          "name":"Lightning Warp","deviation_reason":"guessed from chat"
                        }]}
                        """),
                ],
            },
            MemoryOrigin.Agent);
        Assert.Equal(
            IntentOrigin.Inferred,
            service.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").IntentOrigin);

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    Op(
                        """
                        {"op":"skills.support_mutate","action":"remove","skill":"Lightning Warp",
                         "support":"Arcane Tempo","reason":"player confirmed removing it"}
                        """),
                ],
                Confirm = true,
            },
            MemoryOrigin.Agent);
        Assert.Equal(
            IntentOrigin.ExplicitPlayer,
            service.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").IntentOrigin);
    }

    [Fact]
    public void Memory_add_dedupes_near_duplicate_lines_and_merges_richer_newer_line()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, _) = MakeCfg(temp);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => FixedNow);

        service.AddMemoryFact("poe2", "Ember Fusillade is the main clear skill", "2026-12-18");
        ApplyResult duplicate = service.AddMemoryFact(
            "poe2",
            "Ember Fusillade is main clear skill",
            "2026-12-18");
        Assert.True(duplicate.NoOp);
        IReadOnlyList<MemoryFactLine> facts = service.GetMemoryFacts("poe2");
        Assert.Single(facts);
        Assert.Equal("Ember Fusillade is the main clear skill", facts[0].Text);

        ApplyResult merged = service.AddMemoryFact(
            "poe2",
            "Ember Fusillade is the main clear boss skill",
            "2026-12-20");
        Assert.False(merged.NoOp);
        Assert.Contains("Merged duplicate memory -> Ember Fusillade is the main clear skill", merged.Summary, StringComparison.Ordinal);
        IReadOnlyList<MemoryFactLine> afterMerge = service.GetMemoryFacts("poe2");
        Assert.Single(afterMerge);
        Assert.Equal("Ember Fusillade is the main clear boss skill", afterMerge[0].Text);
    }

    [Fact]
    public void Memory_add_retires_superseded_act_resistance_and_ring_notes()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, _) = MakeCfg(temp);
        using var service = new MemoryService(cfg, acquireLock: false, utcNow: () => FixedNow);

        service.AddMemoryFact("poe2", "Act 2 resistance: cold 40%", "2026-12-18");
        ApplyResult actUpdate = service.AddMemoryFact(
            "poe2",
            "Act 2 resistance: cold capped at 75%",
            "2026-12-20");
        Assert.False(actUpdate.NoOp);
        Assert.Contains("Retired superseded memory -> Act 2 resistance: cold 40%", actUpdate.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(service.GetMemoryFacts("poe2"), fact => fact.Text == "Act 2 resistance: cold 40%");
        Assert.Contains(service.GetMemoryFacts("poe2"), fact => fact.Text == "Act 2 resistance: cold capped at 75%");

        service.AddMemoryFact("poe2", "Ring: +30% cold resistance", "2026-12-18");
        ApplyResult ringUpdate = service.AddMemoryFact(
            "poe2",
            "Ring: +45% cold resistance",
            "2026-12-20");
        Assert.False(ringUpdate.NoOp);
        Assert.Contains("Retired superseded memory -> Ring: +30% cold resistance", ringUpdate.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(service.GetMemoryFacts("poe2"), fact => fact.Text == "Ring: +30% cold resistance");

        service.AddMemoryFact("poe2", "Act 1 resistance: fire 20%", "2026-12-18");
        service.AddMemoryFact("poe2", "Act 3 resistance: fire 30%", "2026-12-20");
        IReadOnlyList<MemoryFactLine> facts = service.GetMemoryFacts("poe2");
        Assert.Contains(facts, fact => fact.Text == "Act 1 resistance: fire 20%");
        Assert.Contains(facts, fact => fact.Text == "Act 3 resistance: fire 30%");
    }
}
