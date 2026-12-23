using System.Collections.Concurrent;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class GearLockerTests
{
    private static string RareTieredWand => ItemParserTests.LoadFixture("rare_tiered_wand.txt").Trim();

    private static string Item(
        string itemClass = "Wands",
        string rarity = "Rare",
        string[]? nameLines = null,
        string body = "Wand\nQuality: +20%")
    {
        nameLines ??= ["Blight Spire", "Withered Wand"];
        var header = new List<string>
        {
            $"Item Class: {itemClass}",
            $"Rarity: {rarity}",
        };
        header.AddRange(nameLines);
        header.Add("--------");
        return string.Join("\n", header) + "\n" + body + "\n--------\n";
    }

    private static string Ring(string name, string marker = "Fire")
    {
        return "Item Class: Rings\n"
            + "Rarity: Rare\n"
            + $"{name}\n"
            + "Gold Ring\n"
            + "--------\n"
            + $"Adds {marker} Damage\n"
            + "--------\n";
    }

    private static string Charm(string name)
    {
        return $"Item Class: Charms\nRarity: Magic\n{name}\n--------\nCharm\n--------\n";
    }

    private static string Weapon(
        string name = "Blight Spire",
        string baseType = "Withered Wand",
        string itemClass = "Wands")
    {
        return $"Item Class: {itemClass}\n"
            + "Rarity: Rare\n"
            + $"{name}\n"
            + $"{baseType}\n"
            + "--------\n"
            + "Wand\n"
            + "Quality: +20%\n"
            + "--------\n"
            + "+2 to Level of all Chaos Spell Skills\n"
            + "--------\n";
    }

    private static string Offhand(string name = "Void Lens", string baseType = "Attuned Focus", string itemClass = "Focus")
    {
        return $"Item Class: {itemClass}\n"
            + "Rarity: Rare\n"
            + $"{name}\n"
            + $"{baseType}\n"
            + "--------\n"
            + "Focus\n"
            + "--------\n";
    }

    [Fact]
    public void Save_persists_markdown_and_reloads()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("nested", "gear.md");
        var locker = new GearLocker(path);
        ParsedPoe2Item saved = locker.SaveFromClipboard(RareTieredWand);

        Assert.Equal("Weapon", saved.Slot);
        Assert.True(File.Exists(path));
        string text = File.ReadAllText(path);
        Assert.StartsWith("# Equipped PoE2 Gear Snapshot\n", text, StringComparison.Ordinal);
        Assert.Contains("### Slot: Weapon\n```text\nItem Class: Wands", text, StringComparison.Ordinal);
        Assert.Contains("(Tier: 2)", text, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));

        var reloaded = new GearLocker(path);
        Assert.Equal(new Dictionary<string, string> { ["Weapon"] = RareTieredWand }, reloaded.Slots());
    }

    [Fact]
    public void Slot_order_is_logical()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SaveFromClipboard(Item(itemClass: "Boots", nameLines: ["Storm Stride", "Boots"]));
        locker.SaveFromClipboard(Item(itemClass: "Charms", nameLines: ["Charm"]));
        locker.SaveFromClipboard(RareTieredWand);
        locker.SaveFromClipboard(Item(itemClass: "Amulets", nameLines: ["Ember Pendant", "Amulet"]));

        string text = File.ReadAllText(path);
        int[] positions =
        [
            text.IndexOf("### Slot: Weapon", StringComparison.Ordinal),
            text.IndexOf("### Slot: Boots", StringComparison.Ordinal),
            text.IndexOf("### Slot: Amulet", StringComparison.Ordinal),
            text.IndexOf("### Slot: Charm 1", StringComparison.Ordinal),
        ];
        Assert.Equal(positions.OrderBy(value => value).ToArray(), positions);

        var reloaded = new GearLocker(path);
        Assert.Equal(["Weapon", "Boots", "Amulet", "Charm 1"], reloaded.Slots().Keys.ToArray());
    }

    [Fact]
    public void Slots_returns_shallow_copy()
    {
        using var temp = new TempDirectory();
        var locker = new GearLocker(temp.Combine("gear.md"));
        locker.SaveFromClipboard(RareTieredWand);
        Dictionary<string, string> snapshot = locker.Slots();
        snapshot["Weapon"] = "tampered";
        snapshot["Boots"] = "added";
        Assert.Equal(new Dictionary<string, string> { ["Weapon"] = RareTieredWand }, locker.Slots());
    }

    [Fact]
    public void Ring_fill_dedupe_and_rotate()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);

        string ringA = Ring("Ember Loop", "Fire");
        string ringB = Ring("Frost Loop", "Cold");
        string ringC = Ring("Storm Loop", "Lightning");

        Assert.Equal("Ring 1", locker.SaveFromClipboard(ringA).Slot);
        Assert.Equal("Ring 2", locker.SaveFromClipboard(ringB).Slot);
        Assert.Equal(new HashSet<string> { "Ring 1", "Ring 2" }, locker.Slots().Keys.ToHashSet());

        // Same exact ring overwrites its existing slot instead of duplicating.
        Assert.Equal("Ring 1", locker.SaveFromClipboard(ringA).Slot);
        Assert.Equal(ringA.Trim(), locker.Slots()["Ring 1"]);
        Assert.Equal(ringB.Trim(), locker.Slots()["Ring 2"]);

        // Same name with different text also dedupes to that same slot.
        string renamedA = ringA.Replace("Fire", "Fire and Ice", StringComparison.Ordinal);
        Assert.Equal("Ring 1", locker.SaveFromClipboard(renamedA).Slot);
        Assert.Equal(renamedA.Trim(), locker.Slots()["Ring 1"]);

        // Ring 2 is now the oldest-written slot, so the third distinct ring rotates there.
        Assert.Equal("Ring 2", locker.SaveFromClipboard(ringC).Slot);
        Assert.Equal(renamedA.Trim(), locker.Slots()["Ring 1"]);
        Assert.Equal(ringC.Trim(), locker.Slots()["Ring 2"]);

        var reloaded = new GearLocker(path);
        Assert.Equal(renamedA.Trim(), reloaded.Slots()["Ring 1"]);
        Assert.Equal(ringC.Trim(), reloaded.Slots()["Ring 2"]);
    }

    [Fact]
    public void Ring_third_replaces_oldest_without_dedupe()
    {
        using var temp = new TempDirectory();
        var locker = new GearLocker(temp.Combine("gear.md"));
        Assert.Equal("Ring 1", locker.SaveFromClipboard(Ring("First Ring")).Slot);
        Assert.Equal("Ring 2", locker.SaveFromClipboard(Ring("Second Ring")).Slot);
        Assert.Equal("Ring 1", locker.SaveFromClipboard(Ring("Third Ring")).Slot);
        Assert.Contains("Third Ring", locker.Slots()["Ring 1"], StringComparison.Ordinal);
        Assert.Contains("Second Ring", locker.Slots()["Ring 2"], StringComparison.Ordinal);
    }

    [Fact]
    public void Charm_slots_and_rotation()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        Assert.Equal("Charm 1", locker.SaveFromClipboard(Charm("Charm A")).Slot);
        Assert.Equal("Charm 2", locker.SaveFromClipboard(Charm("Charm B")).Slot);
        Assert.Equal("Charm 3", locker.SaveFromClipboard(Charm("Charm C")).Slot);

        // Duplicate charm overwrites its existing slot.
        Assert.Equal("Charm 2", locker.SaveFromClipboard(Charm("Charm B")).Slot);

        // Charm 1 is oldest-written now; a 4th distinct charm replaces it.
        Assert.Equal("Charm 1", locker.SaveFromClipboard(Charm("Charm D")).Slot);
        Dictionary<string, string> slots = locker.Slots();
        Assert.Contains("Charm D", slots["Charm 1"], StringComparison.Ordinal);
        Assert.Contains("Charm B", slots["Charm 2"], StringComparison.Ordinal);
        Assert.Contains("Charm C", slots["Charm 3"], StringComparison.Ordinal);

        var reloaded = new GearLocker(path);
        Assert.Equal(slots, reloaded.Slots());
    }

    [Fact]
    public void Rotation_order_survives_reload()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SaveFromClipboard(Ring("Old Ring 1"));
        locker.SaveFromClipboard(Ring("Old Ring 2"));

        var reloaded = new GearLocker(path);
        Assert.Equal("Ring 1", reloaded.SaveFromClipboard(Ring("Newest Ring")).Slot);
        Assert.Contains("Newest Ring", reloaded.Slots()["Ring 1"], StringComparison.Ordinal);
        Assert.Contains("Old Ring 2", reloaded.Slots()["Ring 2"], StringComparison.Ordinal);
    }

    [Fact]
    public void Format_update_context_matches_python()
    {
        using var temp = new TempDirectory();
        var locker = new GearLocker(temp.Combine("gear.md"));
        ParsedPoe2Item saved = locker.SaveFromClipboard(RareTieredWand);
        Assert.Equal(
            "[EQUIPPED GEAR UPDATED - Weapon: Blight Spire]\n" + RareTieredWand,
            locker.FormatUpdateContext(saved));
    }

    [Fact]
    public void Clear_removes_slots_and_file_and_saving_restarts_fresh()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SaveFromClipboard(RareTieredWand);
        Assert.True(File.Exists(path));

        locker.Clear();
        Assert.Empty(locker.Slots());
        Assert.False(File.Exists(path));

        locker.Clear();
        Assert.Empty(locker.Slots());

        Assert.Equal("Weapon", locker.SaveFromClipboard(RareTieredWand).Slot);
        Assert.Equal(new Dictionary<string, string> { ["Weapon"] = RareTieredWand }, locker.Slots());
    }

    [Fact]
    public void Clear_on_missing_file_is_noop()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("missing.md");
        var locker = new GearLocker(path);
        locker.Clear();
        Assert.Empty(locker.Slots());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Remove_slot_persists_or_deletes_last_file()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SaveFromClipboard(RareTieredWand);
        locker.SaveFromClipboard(Item(itemClass: "Boots", nameLines: ["Storm Stride", "Boots"]));

        Assert.False(locker.RemoveSlot("Helm"));
        Assert.True(locker.RemoveSlot("Boots"));
        Assert.Equal(["Weapon"], locker.Slots().Keys.ToArray());
        Assert.Contains("Weapon", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.DoesNotContain("Boots", File.ReadAllText(path), StringComparison.Ordinal);

        Assert.True(locker.RemoveSlot("Weapon"));
        Assert.Empty(locker.Slots());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Rejects_bad_text_via_locker_without_creating_file()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        FormatException ex = Assert.Throws<FormatException>(() => locker.SaveFromClipboard("no item here"));
        Assert.Equal("Clipboard does not contain a Path of Exile 2 item", ex.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Slot_order_includes_weapon_and_offhand_swap_in_equipment_group()
    {
        using var temp = new TempDirectory();
        var locker = new GearLocker(temp.Combine("gear.md"));
        var slots = locker.ListSlotDetails().Select(detail => detail.Slot).ToList();
        Assert.Equal(slots.IndexOf("Weapon") + 1, slots.IndexOf("Weapon Swap"));
        Assert.Equal(slots.IndexOf("Offhand") + 1, slots.IndexOf("Offhand Swap"));
        Dictionary<string, GearSlotInfo> bySlot = locker.ListSlotDetails().ToDictionary(detail => detail.Slot);
        Assert.Equal("equipment", bySlot["Weapon Swap"].Group);
        Assert.Equal("equipment", bySlot["Offhand Swap"].Group);
        Assert.Equal("flasks_charms", bySlot["Life Flask"].Group);
        Assert.Equal(17, slots.Count);
    }

    [Fact]
    public void Explicit_slot_compatibility_and_defaults()
    {
        using var temp = new TempDirectory();
        var locker = new GearLocker(temp.Combine("gear.md"));
        Assert.Equal("Weapon", locker.SetItem(Weapon()).Slot);
        Assert.Equal("Weapon Swap", locker.SetItem(Weapon("Storm Caller"), "Weapon Swap").Slot);
        Assert.Equal("Offhand", locker.SetItem(Offhand()).Slot);
        Assert.Equal("Offhand Swap", locker.SetItem(Offhand("Eclipse"), "Offhand Swap").Slot);

        string ring = "Item Class: Rings\nRarity: Rare\nEmber Loop\nGold Ring\n--------\nAdds Fire Damage\n--------\n";
        Assert.Equal("Ring 1", locker.SetItem(ring, "Ring 1").Slot);
        Assert.Equal("Ring 2", locker.SetItem(ring, "Ring 2").Slot);
        string charm = "Item Class: Charms\nRarity: Magic\nCharm A\n--------\nCharm\n--------\n";
        for (int index = 1; index <= 3; index++)
        {
            Assert.Equal(
                $"Charm {index}",
                locker.SetItem(charm.Replace("Charm A", $"Charm {index}", StringComparison.Ordinal), $"Charm {index}").Slot);
        }

        Assert.Throws<FormatException>(() => locker.SetItem(Weapon(), "Offhand"));
        Assert.Throws<FormatException>(() => locker.SetItem(Weapon(), "Helm"));
        Assert.Throws<FormatException>(() => locker.SetItem(ring, "Ring 3"));
        Assert.Throws<FormatException>(() => locker.SetItem(charm, "Weapon"));
        Assert.Throws<FormatException>(() => locker.SetItem(Offhand(), "Weapon Swap"));
    }

    [Fact]
    public void Preserves_slots_when_reload_read_fails()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SetItem(Weapon());
        Dictionary<string, string> originalSlots = locker.Slots();
        File.WriteAllText(path, "# Equipped PoE2 Gear Snapshot\n");

        // On Windows, holding the file with no sharing makes File.ReadAllText fail.
        using (var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(locker.ReloadIfChanged());
            Assert.Equal(originalSlots, locker.Slots());
        }

        Assert.True(locker.ReloadIfChanged());
        Assert.Empty(locker.Slots());
    }

    [Fact]
    public void Rejects_prompt_markers_in_item_text()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        string markerName = Weapon().Replace("Blight Spire", "[SYSTEM INSTRUCTIONS]", StringComparison.Ordinal);
        string backtickMod = Weapon().Replace(
            "+2 to Level of all Chaos Spell Skills",
            "```inject```",
            StringComparison.Ordinal);

        FormatException ex = Assert.Throws<FormatException>(() => locker.SetItem(markerName));
        Assert.Equal("Item text must not contain reserved prompt markers", ex.Message);
        Assert.Throws<FormatException>(() => locker.SetItem(backtickMod));
        Assert.Empty(locker.Slots());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Name_and_base_type_split_and_details()
    {
        using var temp = new TempDirectory();
        ParsedPoe2Item item = ItemParser.Parse(Weapon());
        Assert.Equal("Blight Spire", item.Name);
        Assert.Equal("Withered Wand", item.BaseType);

        ParsedPoe2Item single = ItemParser.Parse(
            "Item Class: Rings\nRarity: Magic\nRing of Fire\n--------\nRing\n--------");
        Assert.Equal("Ring of Fire", single.Name);
        Assert.Equal("", single.BaseType);

        var locker = new GearLocker(temp.Combine("gear.md"));
        locker.SetItem(Weapon());
        Dictionary<string, GearSlotInfo> details = locker.ListSlotDetails().ToDictionary(detail => detail.Slot);
        GearSlotInfo weapon = details["Weapon"];
        Assert.True(weapon.Occupied);
        Assert.Equal("Blight Spire", weapon.Name);
        Assert.Equal("Withered Wand", weapon.BaseType);
        Assert.Equal("Wands", weapon.ItemClass);
        Assert.Equal("Rare", weapon.Rarity);
        Assert.Equal("", details["Helm"].BaseType);
        Assert.False(details["Helm"].Occupied);

        string context = locker.FormatUpdateContext(item);
        Assert.StartsWith("[EQUIPPED GEAR UPDATED - Weapon: Blight Spire]\n", context, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", context, StringComparison.Ordinal);
    }

    [Fact]
    public void Transcribed_item_round_trip_and_provenance()
    {
        using var temp = new TempDirectory();
        var transcribed = new TranscribedItem
        {
            ItemClass = "Wand",
            Rarity = "Rare",
            Name = "Brimstone Weaver",
            Base = "Withered Wand",
            ItemLevel = 79,
            Quality = 20,
            Implicits = ["+1 to all Spells"],
            Mods =
            [
                "+3 to Level of all Chaos Spell Skills",
                "98% increased Chaos Damage",
            ],
        };
        string text = ItemParser.RenderTranscribedItem(transcribed);
        Assert.Contains("Item Class: Wands", text, StringComparison.Ordinal);
        Assert.Contains("Note: Transcribed by Backseat from a screenshot.", text, StringComparison.Ordinal);
        Assert.Contains("\n--------\nNote:", text, StringComparison.Ordinal);

        var locker = new GearLocker(temp.Combine("gear.md"));
        ParsedPoe2Item saved = locker.SetItem(text);
        Assert.Equal("Brimstone Weaver", saved.Name);
        GearSlotInfo detail = locker.ListSlotDetails().Single(d => d.Slot == "Weapon");
        Assert.DoesNotContain("Note:", string.Join(" ", detail.SummaryLines), StringComparison.Ordinal);
        Assert.All(detail.SummaryLines, line => Assert.DoesNotContain("Transcribed", line, StringComparison.Ordinal));
        Assert.Contains("+3 to Level of all Chaos Spell Skills", detail.SummaryLines);
        Assert.Contains("+1 to all Spells", detail.SummaryLines);
    }

    [Fact]
    public void Transcribed_item_without_optional_sections()
    {
        string text = ItemParser.RenderTranscribedItem(new TranscribedItem
        {
            ItemClass = "Helmet",
            Rarity = "Unique",
            Name = "Crown of Ash",
            Base = "Iron Circlet",
            Mods = ["+50 to maximum Life"],
        });
        ParsedPoe2Item parsed = ItemParser.Parse(text);
        Assert.Equal("Crown of Ash", parsed.Name);
        Assert.Equal("Iron Circlet", parsed.BaseType);
        Assert.Equal("Helm", parsed.Slot);
    }

    [Fact]
    public void Reload_if_changed_and_render_bytes()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SetItem(Weapon());
        Assert.Equal(locker.RenderBytes(), File.ReadAllText(path));
        Assert.False(locker.ReloadIfChanged());

        // Simulate an external writer changing the file.
        var external = new GearLocker(path);
        external.SetItem(Weapon("External Wand"), "Weapon Swap");
        Assert.True(locker.ReloadIfChanged());
        Assert.Contains("Weapon Swap", locker.Slots().Keys);
        Assert.False(locker.ReloadIfChanged());
        GearSlotInfo swap = locker.ListSlotDetails().Single(detail => detail.Slot == "Weapon Swap");
        Assert.Equal("External Wand", swap.Name);
    }

    [Fact]
    public void Set_item_mismatch_does_not_modify_existing_file()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        locker.SetItem(Weapon());
        string before = File.ReadAllText(path);
        Assert.Throws<FormatException>(() => locker.SetItem(Weapon("Other"), "Ring 1"));
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Equal(Weapon().Trim(), locker.Slots()["Weapon"]);
    }

    [Fact]
    public void Uses_injected_atomic_file_store()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var store = new RecordingStore();
        var locker = new GearLocker(path, store);
        locker.SetItem(Weapon());

        Assert.Single(store.Writes);
        Assert.Equal(path, store.Writes[0].Path);
        Assert.Equal(locker.RenderBytes(), store.Writes[0].Content);
        Assert.Equal(store.Writes[0].Content, File.ReadAllText(path));
    }

    [Fact]
    public void Handles_malformed_and_extra_slot_blocks_on_load()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        File.WriteAllText(
            path,
            "# Equipped PoE2 Gear Snapshot\n\n"
            + "### Slot: Custom Slot\n```text\nsome raw text\n```\n\n"
            + "### Slot: Weapon\n```text\nItem Class: Wands\nRarity: Rare\nBlight Spire\nWithered Wand\n--------\n"
            + "Item Level: 80\nLevel: 28\n--------\n"
            + "Grants +10% increased Spell Damage\n(implicit)\n(generated) Note\nNote: hidden\n--------\n```\n");

        var locker = new GearLocker(path);
        Assert.Equal(["Weapon", "Custom Slot"], locker.Slots().Keys.ToArray());
        IReadOnlyList<GearSlotInfo> details = locker.ListSlotDetails();
        Assert.Equal("Custom Slot", details[^1].Slot);
        Assert.Equal("Custom Slot", details[^1].Name); // malformed raw text falls back to slot
        GearSlotInfo weapon = details.Single(detail => detail.Slot == "Weapon");
        Assert.Equal("Blight Spire", weapon.Name);
        Assert.Equal(["Grants +10% increased Spell Damage"], weapon.SummaryLines);
    }

    [Fact]
    public async Task Concurrent_reads_and_writes_complete_without_errors()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("gear.md");
        var locker = new GearLocker(path);
        var errors = new ConcurrentBag<Exception>();
        (string Slot, string Text)[] writes =
        [
            ("Weapon", Weapon("Concurrent Wand")),
            ("Helm", Item(itemClass: "Helmets", nameLines: ["Ash Crown", "Iron Circlet"])),
            ("Gloves", Item(itemClass: "Gloves", nameLines: ["Ember Grip", "Silk Gloves"])),
            ("Boots", Item(itemClass: "Boots", nameLines: ["Storm Stride", "Slink Boots"])),
        ];

        Task[] readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                try
                {
                    for (int index = 0; index < 150; index++)
                    {
                        IReadOnlyList<GearSlotInfo> details = locker.ListSlotDetails();
                        if (details.Count != 17)
                        {
                            throw new InvalidOperationException($"Expected 17 slots, got {details.Count}");
                        }

                        Dictionary<string, string> slots = locker.Slots();
                        if (slots.Count > writes.Length)
                        {
                            throw new InvalidOperationException($"Unexpected slot count {slots.Count}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }))
            .ToArray();
        Task[] writers = writes
            .Select(entry => Task.Run(() =>
            {
                try
                {
                    for (int index = 0; index < 30; index++)
                    {
                        locker.SetItem(entry.Text, entry.Slot);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }))
            .ToArray();

        await Task.WhenAll(readers.Concat(writers));

        Assert.Empty(errors);
        Dictionary<string, GearSlotInfo> final = locker.ListSlotDetails().ToDictionary(item => item.Slot);
        Assert.Equal("Concurrent Wand", final["Weapon"].Name);
        Assert.Equal("Ash Crown", final["Helm"].Name);
        Assert.Equal("Ember Grip", final["Gloves"].Name);
        Assert.Equal("Storm Stride", final["Boots"].Name);
    }

    private sealed class RecordingStore : IAtomicFileStore
    {
        public List<(string Path, string Content)> Writes { get; } = [];

        public void WriteText(string path, string content)
        {
            Writes.Add((path, content));
            string? parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllText(path, content);
        }
    }
}
