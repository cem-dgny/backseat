using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GearTabPaperDollStaTests
{
    [Fact]
    public void PaperDoll_maps_all_poe2_slots_overflow_and_helmet_alias()
    {
        using var harness = new PaperDollHarness();
        GearViewModel vm = harness.Vm;
        IReadOnlyList<GearSlotInfo> slots = CreateRealisticPoe2GearSet(includeExtraSlot: true);
        vm.UpdateSlots(slots);

        Assert.Equal("Weapon", vm.WeaponSlot.Slot);
        Assert.Equal("Offhand", vm.OffhandSlot.Slot);
        Assert.Equal("Helm", vm.HelmSlot.Slot);
        Assert.Equal("Body Armour", vm.BodyArmourSlot.Slot);
        Assert.Equal("Amulet", vm.AmuletSlot.Slot);
        Assert.Equal("Ring 1", vm.Ring1Slot.Slot);
        Assert.Equal("Ring 2", vm.Ring2Slot.Slot);
        Assert.Equal("Gloves", vm.GlovesSlot.Slot);
        Assert.Equal("Belt", vm.BeltSlot.Slot);
        Assert.Equal("Boots", vm.BootsSlot.Slot);
        Assert.Equal("Life Flask", vm.LifeFlaskSlot.Slot);
        Assert.Equal("Mana Flask", vm.ManaFlaskSlot.Slot);
        Assert.Equal("Charm 1", vm.Charm1Slot.Slot);
        Assert.Equal("Charm 2", vm.Charm2Slot.Slot);
        Assert.Equal("Charm 3", vm.Charm3Slot.Slot);

        Assert.True(vm.HasOverflowSlots);
        Assert.Equal(["Weapon Swap", "Offhand Swap", "Jewel 1"], vm.OverflowSlots.Select(s => s.Slot).ToArray());

        // Helmet alias maps into HelmSlot rather than OverflowSlots.
        vm.UpdateSlots([
            new GearSlotInfo
            {
                Slot = "Helmet",
                Group = "equipment",
                Occupied = true,
                Name = "Crown of Eyes",
                Rarity = "Unique",
            },
        ]);
        Assert.Equal("Crown of Eyes", vm.HelmSlot.DisplayName);
        Assert.False(vm.HasOverflowSlots);
    }

    [Fact]
    public void Rarity_visual_kind_icon_keys_set_badges_and_stat_summaries_classify_cleanly()
    {
        using var harness = new PaperDollHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(CreateRealisticPoe2GearSet(includeExtraSlot: false));

        Assert.Equal("Rare", vm.WeaponSlot.VisualKind);
        Assert.Equal("IconSlotWeapon", vm.WeaponSlot.IconKey);
        Assert.Equal("I", vm.WeaponSlot.SetBadge);

        Assert.Equal("IconSlotOffhand", vm.OffhandSlot.IconKey);
        Assert.Equal("I", vm.OffhandSlot.SetBadge);

        Assert.Equal("Unique", vm.HelmSlot.VisualKind);
        Assert.Equal("IconSlotHelmet", vm.HelmSlot.IconKey);

        Assert.Equal("Unique", vm.AmuletSlot.VisualKind);
        Assert.Equal("IconSlotAmulet", vm.AmuletSlot.IconKey);

        Assert.Equal("Magic", vm.Ring1Slot.VisualKind);
        Assert.Equal("IconSlotRing", vm.Ring1Slot.IconKey);

        Assert.Equal("Rare", vm.BodyArmourSlot.VisualKind);
        Assert.Equal("IconSlotBody", vm.BodyArmourSlot.IconKey);

        Assert.Equal("IconSlotGloves", vm.GlovesSlot.IconKey);
        Assert.Equal("IconSlotBelt", vm.BeltSlot.IconKey);
        Assert.Equal("IconSlotBoots", vm.BootsSlot.IconKey);

        Assert.Equal("LifeFlask", vm.LifeFlaskSlot.VisualKind);
        Assert.Equal("IconSlotFlask", vm.LifeFlaskSlot.IconKey);

        Assert.Equal("ManaFlask", vm.ManaFlaskSlot.VisualKind);
        Assert.Equal("IconSlotFlask", vm.ManaFlaskSlot.IconKey);

        Assert.Equal("Magic", vm.Charm1Slot.VisualKind);
        Assert.Equal("IconSlotCharm", vm.Charm1Slot.IconKey);
        Assert.Equal("Thawing", vm.Charm1Slot.ShortName);

        Assert.Equal("Empty", vm.Charm2Slot.VisualKind);
        Assert.Equal("Empty", vm.Charm2Slot.ShortName);

        Assert.Equal("II", vm.OverflowSlots.Single(s => s.Slot == "Weapon Swap").SetBadge);
        Assert.Equal("II", vm.OverflowSlots.Single(s => s.Slot == "Offhand Swap").SetBadge);

        Assert.True(vm.BodyArmourSlot.HasStatSummary);
        Assert.True(vm.BodyArmourSlot.HasImplicitLine);
        Assert.NotEmpty(vm.BodyArmourSlot.ModLines);
    }

    [Fact]
    public void Hover_peek_and_click_pin_behave_independently_and_restore_cleanly()
    {
        using var harness = new PaperDollHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(CreateRealisticPoe2GearSet(includeExtraSlot: false));

        Assert.True(vm.SelectSlot("Body Armour", scrollIntoView: false));
        Assert.Same(vm.BodyArmourSlot, vm.PinnedSlot);
        Assert.Same(vm.BodyArmourSlot, vm.InspectedSlot);
        Assert.False(vm.IsPeeking);
        Assert.Equal("Pinned", vm.InspectorBadgeText);
        Assert.True(vm.BodyArmourSlot.IsPinned);
        Assert.True(vm.ShowInspectorActions);
        Assert.False(vm.ShowInspectorPeekHint);

        // Hover another occupied tile -> peeks without changing pin.
        vm.SetHoveredSlot(vm.HelmSlot);
        Assert.Same(vm.BodyArmourSlot, vm.PinnedSlot);
        Assert.Same(vm.HelmSlot, vm.HoveredSlot);
        Assert.Same(vm.HelmSlot, vm.InspectedSlot);
        Assert.True(vm.IsPeeking);
        Assert.Equal("Peeking", vm.InspectorBadgeText);
        Assert.Equal("Three Dragons", vm.InspectorDisplayName);
        Assert.False(vm.ShowInspectorActions);
        Assert.True(vm.ShowInspectorPeekHint);

        // Hover an empty tile -> shows calm empty-slot guidance.
        vm.SetHoveredSlot(vm.Charm2Slot);
        Assert.True(vm.ShowInspectorEmpty);
        Assert.Equal("Peeking", vm.InspectorBadgeText);
        Assert.Equal("Nothing saved for Charm 2 yet", vm.InspectorOnboardingHeading);
        Assert.Contains("Ctrl+C", vm.InspectorOnboardingLead);
        Assert.Contains("PoB2", vm.InspectorOnboardingLead);

        // Leave hover -> restores pinned tile cleanly.
        vm.SetHoveredSlot(null);
        Assert.Same(vm.BodyArmourSlot, vm.InspectedSlot);
        Assert.False(vm.IsPeeking);
        Assert.Equal("Pinned", vm.InspectorBadgeText);
        Assert.Equal("Storm Shroud", vm.InspectorDisplayName);
        Assert.True(vm.ShowInspectorActions);

        // Click via SelectSlotCommand pins new slot.
        vm.SelectSlotCommand.Execute(vm.WeaponSlot);
        Assert.Same(vm.WeaponSlot, vm.PinnedSlot);
        Assert.True(vm.WeaponSlot.IsPinned);
        Assert.False(vm.BodyArmourSlot.IsPinned);
    }

    [Fact]
    public void PaperDoll_renders_wide_and_compact_in_both_themes_with_zero_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            var listener = new BindingTraceListener();
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;

            try
            {
                using var harness = new PaperDollHarness();
                GearViewModel vm = harness.Vm;
                vm.UpdateSlots(CreateRealisticPoe2GearSet(includeExtraSlot: false));
                Assert.True(vm.SelectSlot("Body Armour", scrollIntoView: false));

                var control = new GearTabControl { DataContext = vm };

                foreach (string themeKey in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                {
                    ThemePaletteService.ApplyTheme(themeKey);

                    // Wide desktop layout: 5-column PoE2 paper-doll + right inspector.
                    byte[] widePng = VisualFixture.RenderPng(control, 1032, 680);
                    Assert.NotEmpty(widePng);
                    Assert.False(control.IsCompactLayout);
                    Assert.Equal(Visibility.Visible, Assert.IsType<StackPanel>(control.FindName("WideStage")).Visibility);
                    Assert.Equal(Visibility.Collapsed, Assert.IsType<ItemsControl>(control.FindName("CompactList")).Visibility);
                    AssertNoHorizontalOverflow(control, 1032);

                    // Verify live theme brush update reflected in rarity accent resource.
                    Color expectedUnique = ThemePaletteService.GetPaletteColors(themeKey)["RarityUniqueAccent"];
                    SolidColorBrush uniqueBrush = Assert.IsType<SolidColorBrush>(Application.Current!.FindResource("RarityUniqueAccentBrush"));
                    Assert.Equal(expectedUnique, uniqueBrush.Color);

                    // Narrow 560px half-screen layout: auto-stacked compact card list + inspector below.
                    byte[] narrowPng = VisualFixture.RenderPng(control, 560, 800);
                    Assert.NotEmpty(narrowPng);
                    Assert.True(control.IsCompactLayout);
                    Assert.Equal(Visibility.Collapsed, Assert.IsType<StackPanel>(control.FindName("WideStage")).Visibility);
                    Assert.Equal(Visibility.Visible, Assert.IsType<ItemsControl>(control.FindName("CompactList")).Visibility);
                    AssertNoHorizontalOverflow(control, 560);
                }
            }
            finally
            {
                dataBinding.Listeners.Remove(listener);
                dataBinding.Switch.Level = previousLevel;
                ThemePaletteService.ApplyTheme(previousTheme);
            }

            Assert.True(
                listener.Messages.Count == 0,
                $"Binding warnings detected:\n{string.Join("\n", listener.Messages)}");
        });
    }

    [Fact]
    public void OverflowSection_binding_survives_wide_narrow_wide_resize_toggle()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new PaperDollHarness();
            GearViewModel vm = harness.Vm;
            // Only canonical paper-doll slots -> HasOverflowSlots == false.
            vm.UpdateSlots([
                new GearSlotInfo { Slot = "Weapon", Group = "equipment", Occupied = true, Name = "Short Bow", Rarity = "Normal" },
                new GearSlotInfo { Slot = "Helm", Group = "equipment", Occupied = true, Name = "Iron Cap", Rarity = "Magic" },
            ]);
            Assert.False(vm.HasOverflowSlots);

            var control = new GearTabControl { DataContext = vm };
            var overflowSection = Assert.IsType<StackPanel>(control.FindName("OverflowSection"));
            var wideStage = Assert.IsType<StackPanel>(control.FindName("WideStage"));

            VisualFixture.RenderPng(control, 1032, 680);
            Assert.False(control.IsCompactLayout);
            Assert.Equal(Visibility.Visible, wideStage.Visibility);
            Assert.Equal(Visibility.Collapsed, overflowSection.Visibility);

            VisualFixture.RenderPng(control, 560, 800);
            Assert.True(control.IsCompactLayout);
            Assert.Equal(Visibility.Collapsed, wideStage.Visibility);

            VisualFixture.RenderPng(control, 1032, 680);
            Assert.False(control.IsCompactLayout);
            Assert.Equal(Visibility.Visible, wideStage.Visibility);
            Assert.Equal(Visibility.Collapsed, overflowSection.Visibility);

            // Verify the XAML binding itself was never destroyed by updating slots to include overflow.
            vm.UpdateSlots(CreateRealisticPoe2GearSet(includeExtraSlot: true));
            VisualFixture.RenderPng(control, 1032, 680);
            Assert.True(vm.HasOverflowSlots);
            Assert.Equal(Visibility.Visible, overflowSection.Visibility);
        });
    }

    [Fact]
    public void Alias_and_case_variant_slots_never_drop_occupied_items()
    {
        using var harness = new PaperDollHarness();
        GearViewModel vm = harness.Vm;

        IReadOnlyList<GearSlotInfo> slots =
        [
            new GearSlotInfo { Slot = "Helm", Group = "equipment", Occupied = false },
            new GearSlotInfo { Slot = "Helmet", Group = "equipment", Occupied = true, Name = "Crown of Eyes", Rarity = "Unique" },
            new GearSlotInfo { Slot = "body armour", Group = "equipment", Occupied = true, Name = "Astral Plate", Rarity = "Rare" },
            new GearSlotInfo { Slot = "Body Armour", Group = "equipment", Occupied = false },
        ];
        vm.UpdateSlots(slots);

        Assert.Equal("Crown of Eyes", vm.HelmSlot.DisplayName);
        Assert.Equal("Astral Plate", vm.BodyArmourSlot.DisplayName);
        Assert.Equal(2, vm.OverflowSlots.Count);
        Assert.Contains(vm.OverflowSlots, s => s.Slot == "Helm" && !s.Occupied);
        Assert.Contains(vm.OverflowSlots, s => s.Slot == "Body Armour" && !s.Occupied);
        Assert.Equal(
            slots.Count(s => s.Occupied),
            vm.CompactSlots.Count(s => s.Occupied));
        Assert.Equal(
            ["Astral Plate", "Crown of Eyes"],
            vm.CompactSlots.Where(s => s.Occupied).Select(s => s.DisplayName).OrderBy(n => n).ToArray());
    }

    [Fact]
    public void Cached_collections_stay_reference_stable_across_selection_and_hover_and_refresh_updates_pin()
    {
        using var harness = new PaperDollHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(CreateRealisticPoe2GearSet(includeExtraSlot: true));

        IReadOnlyList<GearSlotItemViewModel> initialOverflow = vm.OverflowSlots;
        IReadOnlyList<GearSlotItemViewModel> initialCompact = vm.CompactSlots;
        GearSlotItemViewModel initialWeapon = vm.WeaponSlot;

        Assert.True(vm.SelectSlot("Body Armour", scrollIntoView: false));
        Assert.Same(initialOverflow, vm.OverflowSlots);
        Assert.Same(initialCompact, vm.CompactSlots);
        Assert.Same(initialWeapon, vm.WeaponSlot);

        // Hover another slot, then keyboard-pin a third slot -> peek clears immediately.
        vm.SetHoveredSlot(vm.HelmSlot);
        Assert.True(vm.IsPeeking);
        Assert.Equal("Three Dragons", vm.InspectorDisplayName);

        Assert.True(vm.SelectSlot("Weapon", scrollIntoView: false));
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.HoveredSlot);
        Assert.Equal("Viper Song", vm.InspectorDisplayName);
        Assert.Same(initialOverflow, vm.OverflowSlots);
        Assert.Same(initialCompact, vm.CompactSlots);

        // Clicking an empty placeholder slot pins it cleanly for onboarding.
        vm.UpdateSlots([]);
        Assert.True(vm.WeaponSlot.IsPlaceholder);
        vm.SelectSlotCommand.Execute(vm.WeaponSlot);
        Assert.Same(vm.WeaponSlot, vm.PinnedSlot);
        Assert.True(vm.WeaponSlot.IsPinned);
        Assert.Equal("Nothing saved for Weapon yet", vm.InspectorOnboardingHeading);

        // UpdateSlots replaces pinned item in-place without stale inspector references.
        vm.UpdateSlots([
            new GearSlotInfo { Slot = "Weapon", Group = "equipment", Occupied = true, Name = "Old Bow", Rarity = "Magic" },
        ]);
        Assert.Equal("Old Bow", vm.InspectorDisplayName);
        Assert.Equal("Magic", vm.InspectorRarity);

        vm.UpdateSlots([
            new GearSlotInfo { Slot = "Weapon", Group = "equipment", Occupied = true, Name = "New Bow", Rarity = "Unique" },
        ]);
        Assert.Equal("New Bow", vm.InspectorDisplayName);
        Assert.Equal("Unique", vm.InspectorRarity);
        Assert.Same(vm.WeaponSlot, vm.InspectedSlot);
    }

    [Fact]
    public void All_slot_vector_icons_resolve_to_non_empty_geometries()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string[] iconKeys =
            [
                "IconSlotWeapon",
                "IconSlotOffhand",
                "IconSlotHelmet",
                "IconSlotBody",
                "IconSlotAmulet",
                "IconSlotRing",
                "IconSlotGloves",
                "IconSlotBoots",
                "IconSlotBelt",
                "IconSlotFlask",
                "IconSlotCharm",
            ];

            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            foreach (string key in iconKeys)
            {
                Geometry geometry = Assert.IsAssignableFrom<Geometry>(app.FindResource(key));
                Assert.False(geometry.Bounds.IsEmpty, $"{key} has empty geometry bounds.");
            }
        });
    }

    internal static IReadOnlyList<GearSlotInfo> CreateRealisticPoe2GearSet(bool includeExtraSlot)
    {
        var list = new List<GearSlotInfo>
        {
            new()
            {
                Slot = "Weapon",
                Group = "equipment",
                Occupied = true,
                Name = "Viper Song",
                BaseType = "Expert Dualstring Bow",
                ItemClass = "Bows",
                Rarity = "Rare",
                RawText = "Item Class: Bows\nRarity: Rare\nViper Song\nExpert Dualstring Bow",
                SummaryLines =
                [
                    "Bow Attacks fire an additional Arrow (implicit)",
                    "142% increased Physical Damage",
                    "Adds 26 to 49 Physical Damage",
                    "16% increased Attack Speed",
                    "+2 to Level of all Projectile Skills",
                ],
            },
            new()
            {
                Slot = "Weapon Swap",
                Group = "equipment",
                Occupied = true,
                Name = "Brimstone Weaver",
                BaseType = "Withered Wand",
                ItemClass = "Wands",
                Rarity = "Rare",
                RawText = "Item Class: Wands\nRarity: Rare\nBrimstone Weaver\nWithered Wand",
                SummaryLines = ["+2 to Level of all Chaos Spell Skills"],
            },
            new()
            {
                Slot = "Offhand",
                Group = "equipment",
                Occupied = true,
                Name = "Dusk Feather",
                BaseType = "Visceral Quiver",
                ItemClass = "Quivers",
                Rarity = "Rare",
                RawText = "Item Class: Quivers\nRarity: Rare\nDusk Feather\nVisceral Quiver",
                SummaryLines =
                [
                    "25% increased Critical Hit Chance for Attacks (implicit)",
                    "Adds 12 to 24 Lightning Damage",
                    "+88 to maximum Life",
                    "11% increased Attack Speed",
                    "+24% to Cold Resistance",
                ],
            },
            new()
            {
                Slot = "Offhand Swap",
                Group = "equipment",
                Occupied = false,
            },
            new()
            {
                Slot = "Helm",
                Group = "equipment",
                Occupied = true,
                Name = "Three Dragons",
                BaseType = "Solid Mask",
                ItemClass = "Helmets",
                Rarity = "Unique",
                RawText = "Item Class: Helmets\nRarity: Unique\nThree Dragons\nSolid Mask",
                SummaryLines =
                [
                    "Evasion Rating: 248",
                    "+29% to all Elemental Resistances",
                    "Your Fire Damage can Shock",
                    "Your Lightning Damage can Freeze",
                ],
            },
            new()
            {
                Slot = "Body Armour",
                Group = "equipment",
                Occupied = true,
                Name = "Storm Shroud",
                BaseType = "Expert Waxed Jacket",
                ItemClass = "Body Armours",
                Rarity = "Rare",
                RawText = "Item Class: Body Armours\nRarity: Rare\nStorm Shroud\nExpert Waxed Jacket",
                SummaryLines =
                [
                    "Evasion Rating: 1420",
                    "+112 to maximum Life",
                    "118% increased Evasion Rating",
                    "+38% to Chaos Resistance",
                    "+34% to Fire Resistance",
                ],
            },
            new()
            {
                Slot = "Gloves",
                Group = "equipment",
                Occupied = true,
                Name = "Gale Grip",
                BaseType = "Expert Gauze Wraps",
                ItemClass = "Gloves",
                Rarity = "Rare",
                RawText = "Item Class: Gloves\nRarity: Rare\nGale Grip\nExpert Gauze Wraps",
                SummaryLines =
                [
                    "Evasion Rating: 294",
                    "14% increased Attack Speed",
                    "+74 to maximum Life",
                    "+31% to Cold Resistance",
                ],
            },
            new()
            {
                Slot = "Boots",
                Group = "equipment",
                Occupied = true,
                Name = "Tempest Treads",
                BaseType = "Expert Lizardscale Boots",
                ItemClass = "Boots",
                Rarity = "Rare",
                RawText = "Item Class: Boots\nRarity: Rare\nTempest Treads\nExpert Lizardscale Boots",
                SummaryLines =
                [
                    "Evasion Rating: 318",
                    "30% increased Movement Speed",
                    "+91 to maximum Life",
                    "+35% to Fire Resistance",
                ],
            },
            new()
            {
                Slot = "Amulet",
                Group = "equipment",
                Occupied = true,
                Name = "Beacon of Azis",
                BaseType = "Solar Amulet",
                ItemClass = "Amulets",
                Rarity = "Unique",
                RawText = "Item Class: Amulets\nRarity: Unique\nBeacon of Azis\nSolar Amulet",
                SummaryLines =
                [
                    "+15 to Spirit (implicit)",
                    "+2 to Level of all Projectile Skills",
                    "+29% to Lightning Resistance",
                ],
            },
            new()
            {
                Slot = "Belt",
                Group = "equipment",
                Occupied = true,
                Name = "Vortex Buckle",
                BaseType = "Utility Belt",
                ItemClass = "Belts",
                Rarity = "Rare",
                RawText = "Item Class: Belts\nRarity: Rare\nVortex Buckle\nUtility Belt",
                SummaryLines =
                [
                    "20% of Flask Recovery applied Instantly (implicit)",
                    "+94 to maximum Life",
                    "+1 Charm Slot",
                    "+29% to Fire Resistance",
                ],
            },
            new()
            {
                Slot = "Ring 1",
                Group = "equipment",
                Occupied = true,
                Name = "Topaz Ring",
                BaseType = "Topaz Ring",
                ItemClass = "Rings",
                Rarity = "Magic",
                RawText = "Item Class: Rings\nRarity: Magic\nTopaz Ring",
                SummaryLines =
                [
                    "+28% to Lightning Resistance (implicit)",
                    "Adds 9 to 18 Physical Damage to Attacks",
                ],
            },
            new()
            {
                Slot = "Ring 2",
                Group = "equipment",
                Occupied = true,
                Name = "Oblivion Loop",
                BaseType = "Breach Ring",
                ItemClass = "Rings",
                Rarity = "Rare",
                RawText = "Item Class: Rings\nRarity: Rare\nOblivion Loop\nBreach Ring",
                SummaryLines =
                [
                    "Maximum Quality is 50% (implicit)",
                    "+68 to maximum Life",
                    "+41% to Cold Resistance",
                ],
            },
            new()
            {
                Slot = "Life Flask",
                Group = "flasks_charms",
                Occupied = true,
                Name = "Ultimate Life",
                BaseType = "Ultimate Life Flask",
                ItemClass = "Life Flasks",
                Rarity = "Magic",
                RawText = "Item Class: Life Flasks\nRarity: Magic\nUltimate Life",
                SummaryLines =
                [
                    "Recovers 920 Life over 3 seconds",
                    "42% increased Amount Recovered",
                ],
            },
            new()
            {
                Slot = "Mana Flask",
                Group = "flasks_charms",
                Occupied = true,
                Name = "Ultimate Mana",
                BaseType = "Ultimate Mana Flask",
                ItemClass = "Mana Flasks",
                Rarity = "Magic",
                RawText = "Item Class: Mana Flasks\nRarity: Magic\nUltimate Mana",
                SummaryLines =
                [
                    "Recovers 360 Mana over 3 seconds",
                    "Gains 0.25 Charges per Second",
                ],
            },
            new()
            {
                Slot = "Charm 1",
                Group = "flasks_charms",
                Occupied = true,
                Name = "Thawing Charm",
                BaseType = "Thawing Charm",
                ItemClass = "Charms",
                Rarity = "Magic",
                RawText = "Item Class: Charms\nRarity: Magic\nThawing Charm",
                SummaryLines =
                [
                    "Used when you become Frozen",
                    "Grants Immunity to Freeze for 3.0 seconds",
                ],
            },
            new() { Slot = "Charm 2", Group = "flasks_charms", Occupied = false },
            new() { Slot = "Charm 3", Group = "flasks_charms", Occupied = false },
        };

        if (includeExtraSlot)
        {
            list.Add(new GearSlotInfo
            {
                Slot = "Jewel 1",
                Group = "equipment",
                Occupied = true,
                Name = "Crimson Jewel",
                Rarity = "Normal",
            });
        }

        return list;
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double maxWidth)
    {
        foreach (ScrollViewer sv in FindVisualChildren<ScrollViewer>(root))
        {
            Assert.NotEqual(Visibility.Visible, sv.ComputedHorizontalScrollBarVisibility);
            Assert.True(
                sv.ExtentWidth <= sv.ViewportWidth + 1.0,
                $"ScrollViewer '{sv.Name}' overflowed horizontally ({sv.ExtentWidth:F1} > {sv.ViewportWidth:F1}).");
        }

        foreach (FrameworkElement el in FindVisualChildren<FrameworkElement>(root))
        {
            if (el is ScrollViewer || !IsEffectivelyVisible(el))
            {
                continue;
            }

            Assert.True(
                el.ActualWidth <= maxWidth + 1.0,
                $"{el.GetType().Name}#{el.Name} exceeded width {maxWidth}: {el.ActualWidth:F1}");
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private sealed class PaperDollHarness : IDisposable
    {
        public PaperDollHarness()
        {
            var dispatcher = new ImmediateUiDispatcher();
            Toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
            Vm = new GearViewModel(
                dispatcher,
                Toasts,
                new FakeOrchestrator(),
                new FakeMemoryService(),
                new FakeClipboard());
        }

        public ToastService Toasts { get; }

        public GearViewModel Vm { get; }

        public void Dispose()
        {
            Vm.Dispose();
            Toasts.Dispose();
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
